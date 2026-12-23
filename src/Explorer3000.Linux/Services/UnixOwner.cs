using System.Runtime.InteropServices;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Właściciel i grupa pliku (kolumna „Właściciel”): <c>statx</c> z glibc (układ struktury stały na wszystkich
/// architekturach) i nazwy z <c>getpwuid</c> / <c>getgrgid</c> z pamięcią podręczną. Bez nazwy - numer.
/// </summary>
public static class UnixOwner
{
    const int AtFdCwd = -100;
    const int AtSymlinkNoFollow = 0x100;
    const uint StatxUid = 0x8, StatxGid = 0x10;

    [DllImport("libc", SetLastError = true)]
    static extern int statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, byte[] buf);

    [DllImport("libc")]
    static extern IntPtr getpwuid(uint uid);

    [DllImport("libc")]
    static extern IntPtr getgrgid(uint gid);

    static readonly Dictionary<uint, string> Users = new(), Groups = new();
    static readonly object Gate = new();

    /// <summary>„użytkownik:grupa” albo „” (brak dostępu, inny system).</summary>
    public static string Of(string path)
    {
        if (!OperatingSystem.IsLinux()) return "";
        try
        {
            var buf = new byte[256];
            if (statx(AtFdCwd, path, AtSymlinkNoFollow, StatxUid | StatxGid, buf) != 0) return "";
            uint uid = BitConverter.ToUInt32(buf, 20), gid = BitConverter.ToUInt32(buf, 24);
            return $"{Name(uid, Users, getpwuid)}:{Name(gid, Groups, getgrgid)}";
        }
        catch
        {
            return "";
        }
    }

    // Pierwsze pole struktur passwd i group to wskaźnik na nazwę.
    static string Name(uint id, Dictionary<uint, string> cache, Func<uint, IntPtr> lookup)
    {
        lock (Gate)
        {
            if (cache.TryGetValue(id, out var name)) return name;
            var p = lookup(id);
            name = p == IntPtr.Zero ? id.ToString() : Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(p)) ?? id.ToString();
            cache[id] = name;
            return name;
        }
    }
}
