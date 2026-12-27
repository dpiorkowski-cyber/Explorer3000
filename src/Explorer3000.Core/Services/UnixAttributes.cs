using System.Runtime.InteropServices;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Dodatkowy atrybut pliku albo folderu, np. etykieta z Dolphina (<c>user.xdg.tags</c>) albo adres pobrania.</summary>
public sealed record UnixAttribute(string Name, byte[] Value);

/// <summary>
/// Dodatkowe atrybuty (xattr) kopiowane razem z plikiem: <c>user.*</c> oraz uprawnienia ACL. Atrybutów systemowych
/// (<c>security.*</c>, <c>trusted.*</c>) nie przenosimy: kopia programu nie może sama dostać jego przywilejów.
/// </summary>
static class UnixAttributes
{
    const string Acl = "system.posix_acl_access", FolderAcl = "system.posix_acl_default";

    [DllImport("libc", EntryPoint = "listxattr", SetLastError = true)]
    static extern nint listxattr_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[]? list, nint size);

    [DllImport("libc", EntryPoint = "getxattr", SetLastError = true)]
    static extern nint getxattr_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, byte[]? value, nint size);

    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true)]
    static extern int setxattr_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, byte[] value, nint size, int flags);

    [DllImport("libc", EntryPoint = "removexattr", SetLastError = true)]
    static extern int removexattr_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    static bool IsAcl(string name) => name is Acl or FolderAcl;

    /// <summary>Atrybuty do przeniesienia; pusta lista także wtedy, gdy system plików ich nie ma.</summary>
    public static IReadOnlyList<UnixAttribute> Read(string path)
    {
        if (!UnixCopy.Supported) return Array.Empty<UnixAttribute>();
        try
        {
            // Zwykle nie ma żadnego: jedno pytanie i koniec.
            var names = Fetch((buffer, size) => listxattr_(path, buffer, size));
            if (names == null || names.Length == 0) return Array.Empty<UnixAttribute>();
            var result = new List<UnixAttribute>();
            foreach (var name in Encoding.UTF8.GetString(names).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!name.StartsWith("user.", StringComparison.Ordinal) && !IsAcl(name)) continue;
                if (Fetch((buffer, size) => getxattr_(path, name, buffer, size)) is { } value) result.Add(new UnixAttribute(name, value));
            }
            return result;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return Array.Empty<UnixAttribute>(); }
    }

    /// <summary>Najpierw pyta o rozmiar, potem o treść; powtarza, gdy między pytaniami atrybut urósł. Null = błąd.</summary>
    static byte[]? Fetch(Func<byte[]?, nint, nint> call)
    {
        const int ERANGE = 34;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var size = call(null, 0);
            if (size < 0) return null;
            if (size == 0) return Array.Empty<byte>();
            var buffer = new byte[size];
            var got = call(buffer, size);
            if (got >= 0) return got == size ? buffer : buffer[..(int)got];
            if (Marshal.GetLastPInvokeError() != ERANGE) return null;
        }
        return null;
    }

    /// <summary>Usuwa atrybut; gdy go nie było, to też sukces.</summary>
    public static bool Remove(string path, string name)
    {
        const int ENODATA = 61;
        return removexattr_(path, name) == 0 || Marshal.GetLastPInvokeError() == ENODATA;
    }

    /// <summary>
    /// Zapisuje atrybuty <c>user.*</c>. Przed nadaniem uprawnień: plik „tylko do odczytu” już by ich nie przyjął.
    /// False, gdy któregoś nie da się zapisać (np. pendrive z FAT).
    /// </summary>
    public static bool WriteUser(string path, IReadOnlyList<UnixAttribute> attributes) =>
        Write(path, attributes.Where(a => !IsAcl(a.Name)));

    /// <summary>
    /// Zapisuje uprawnienia ACL. Po nadaniu zwykłych, bo obejmują też je. Gdy dysk ich nie przyjmuje, grupa traci to, co
    /// w zwykłych uprawnieniach było tylko górną granicą dla ACL: kopia nie może być dostępna szerzej niż oryginał.
    /// </summary>
    public static bool WriteAcl(string path, IReadOnlyList<UnixAttribute> attributes)
    {
        if (Write(path, attributes.Where(a => IsAcl(a.Name)))) return true;
        if (!OperatingSystem.IsWindows() && attributes.FirstOrDefault(a => a.Name == Acl) is { } acl && GroupOf(acl.Value) is { } group)
        {
            const UnixFileMode all = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;
            try
            {
                var mode = File.GetUnixFileMode(path);
                File.SetUnixFileMode(path, mode & ~all | mode & all & group);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    static bool Write(string path, IEnumerable<UnixAttribute> attributes)
    {
        bool all = true;
        foreach (var a in attributes)
            all &= setxattr_(path, a.Name, a.Value, a.Value.Length, 0) == 0;
        return all;
    }

    /// <summary>
    /// Prawa grupy właściciela z zapisu ACL: nagłówek (4 bajty), potem wpisy po 8 bajtów: rodzaj, prawa, numer.
    /// </summary>
    internal static UnixFileMode? GroupOf(byte[] acl)
    {
        const int groupOwner = 0x04;
        for (int i = 4; i + 8 <= acl.Length; i += 8)
            if (BitConverter.ToUInt16(acl, i) == groupOwner)
                return (UnixFileMode)((BitConverter.ToUInt16(acl, i + 2) & 7) << 3);
        return null;
    }
}
