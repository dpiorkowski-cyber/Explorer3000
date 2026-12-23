using System.IO;
using System.Runtime.InteropServices;

namespace Explorer3000.Services;

/// <summary>
/// Położenie i tożsamość elementów na dysku niezależnie od tekstu ścieżki (dowiązania, junctiony, twarde dowiązania,
/// drugie montowanie tego samego). Od tych odpowiedzi zależy, czy wolno coś skasować, więc pytamy dwiema drogami
/// (identyfikator pliku i ścieżka po rozwinięciu dowiązań) i wystarczy jedna, żeby uznać „to to samo”.
/// </summary>
static class FsEntry
{
    const int MaxLinks = 40;

    /// <summary>Jest coś pod tą ścieżką (także dowiązanie, które nikąd nie prowadzi).</summary>
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || LinkTarget(path) != null;

    public static string? LinkTarget(string path)
    {
        try { return new FileInfo(path).LinkTarget; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public const int EEXIST = 17, EXDEV = 18;
    const int EPERM = 1, EACCES = 13, EINVAL = 22, ENOSYS = 38, ENOTSUP = 95;

    /// <summary>Ten sam rodzaj wyjątku co w .NET: brak praw to <see cref="UnauthorizedAccessException"/>, reszta IOException.</summary>
    internal static Exception Refused(int error) => error is EACCES or EPERM
        ? new UnauthorizedAccessException(Marshal.GetPInvokeErrorMessage(error))
        : new IOException(Marshal.GetPInvokeErrorMessage(error));

    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    static extern int rename_([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    static extern int renameat2(int fromDir, [MarshalAs(UnmanagedType.LPUTF8Str)] string from, int toDir, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);

    /// <summary>
    /// Zmiana nazwy, która nigdy niczego nie zastąpi, także gdy cel powstaje w tej samej chwili (Linux). File.Move
    /// i Directory.Move najpierw sprawdzają cel, a potem zmieniają nazwę - dwie operacje naraz gubiły plik.
    /// Zwraca 0 (zrobione), kod błędu systemu albo -1, gdy system tego nie umie (wtedy zostaje droga .NET).
    /// </summary>
    public static int RenameNew(string from, string to)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid()) return -1;
        try
        {
            const int currentDir = -100; // AT_FDCWD
            const uint noReplace = 1;    // RENAME_NOREPLACE
            return renameat2(currentDir, from, currentDir, to, noReplace) == 0 ? 0 : Marshal.GetLastPInvokeError();
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return -1;
        }
    }

    /// <summary>
    /// Odmowa z <see cref="RenameNew"/> znaczy tylko, że system plików nie umie „nie zastępuj” (część sieciowych
    /// i FUSE) - wtedy zostaje droga .NET. Każda inna odmowa (brak praw, dysk tylko do odczytu) jest ostateczna:
    /// .NET po niej kopiowałby plik (potok zawieszał program) albo zostawiał w celu drugą nazwę pliku, którego
    /// nie mógł usunąć ze źródła.
    /// </summary>
    public static bool RenameNewUnsupported(int error) => error is -1 or EINVAL or ENOSYS or ENOTSUP;

    /// <summary>
    /// Droga .NET dla pliku bez zastępowania (gdy <see cref="RenameNew"/> nie działa). Potoku, gniazda i urządzenia
    /// nie wolno jej dać (kopiowałaby treść i czekała bez końca), a po nieudanym usunięciu źródła w celu nie może
    /// zostać jego druga nazwa.
    /// </summary>
    public static void MoveFileNew(string from, string to)
    {
        if (UnixNative.Supported && UnixNative.Stat(from, follow: false, out var st) && st.IsSpecial)
        {
            if (Exists(to)) throw new IOException(L.T($"Plik „{Path.GetFileName(to)}” już istnieje."));
            if (rename_(from, to) != 0) throw Refused(Marshal.GetLastPInvokeError());
            return;
        }
        bool existed = Exists(to);
        try { File.Move(from, to); }
        catch
        {
            if (!existed && FileIdentity.Of(from, false) is { } a && FileIdentity.Of(to, false) is { } b && a.Key == b.Key)
                File.Delete(to);
            throw;
        }
    }

    static string[] Split(string path) =>
        path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Ścieżka bez dowiązań w żadnym członie (jak <c>realpath</c>); nieistniejące człony zostają, jak są.</summary>
    public static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var cur = Path.GetPathRoot(full) ?? "";
        var todo = new LinkedList<string>(Split(full[cur.Length..]));
        int links = 0;
        while (todo.First is { } first)
        {
            var part = first.Value;
            todo.RemoveFirst();
            if (part == ".") continue;
            if (part == "..")
            {
                cur = Path.GetDirectoryName(cur) ?? cur;
                continue;
            }
            var next = Path.Combine(cur, part);
            var target = LinkTarget(next);
            // Cel, którego nie umiemy rozwinąć („Volume{…}” na Windows), zostaje zwykłym członem - rozpozna go identyfikator.
            if (target == null || ++links > MaxLinks || OperatingSystem.IsWindows() && target.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase))
            {
                cur = next;
                continue;
            }
            if (Path.IsPathRooted(target))
            {
                var root = Path.GetPathRoot(target)!;
                cur = OperatingSystem.IsWindows() && root.Length == 1 ? Path.GetPathRoot(cur)! : root;
                target = target[root.Length..];
            }
            foreach (var p in Split(target).Reverse()) todo.AddFirst(p);
        }
        return cur;
    }

    /// <summary>Folder nadrzędny bez dowiązań + nazwa (sam element zostaje, jaki jest).</summary>
    static string Resolved(string path)
    {
        var dir = Path.GetDirectoryName(path);
        return dir == null ? path : Path.Combine(RealPath(dir), Path.GetFileName(path));
    }

    /// <summary>
    /// Elementy zapisane przez trwającą operację. Kolejny jej element nie może takiego zastąpić ani się z nim zlać,
    /// choć w tekście ścieżki to inne miejsce: dwie drogi do jednego folderu (dowiązanie) albo nazwy różniące się
    /// wielkością liter na dysku, który jej nie rozróżnia (exFAT, NTFS, udział SMB).
    /// </summary>
    public sealed class Written
    {
        readonly HashSet<(ulong, ulong, ulong)> _ids = new();
        readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string path)
        {
            _paths.Add(path);
            if (FileIdentity.Of(path, false) is { } id) _ids.Add(id.Key);
        }

        /// <summary>Czy pod tą ścieżką leży coś, co ta operacja sama zapisała.</summary>
        public bool Occupies(string path)
        {
            if (_paths.Count == 0 || !FsEntry.Exists(path)) return false;
            if (FileIdentity.Of(path, false) is { } id && _ids.Contains(id.Key)) return true;
            // System bez stałych identyfikatorów: ta sama nazwa w innej pisowni, a w folderze takiej pisowni nie ma.
            return _paths.TryGetValue(path, out var other) && !string.Equals(other, path, StringComparison.Ordinal) && !HasExactName(path);
        }

        static bool HasExactName(string path)
        {
            try
            {
                var name = Path.GetFileName(path);
                return Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!).Any(p => string.Equals(Path.GetFileName(p), name, StringComparison.Ordinal));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
    }

    /// <summary>Ten sam element pod dwiema ścieżkami. Dowiązanie i jego cel to różne elementy.</summary>
    public static bool Same(string a, string b)
    {
        if (PathUtil.SamePath(a, b)) return true;
        if (FileIdentity.Of(a, false) is { } x && FileIdentity.Of(b, false) is { } y && x.Key == y.Key) return true;
        return PathUtil.SamePath(Resolved(a), Resolved(b));
    }

    /// <summary>Ten sam folder (dowiązanie do folderu liczy się jak ten folder).</summary>
    public static bool SameDirectory(string a, string b)
    {
        if (PathUtil.SamePath(a, b)) return true;
        if (FileIdentity.Of(a, true) is { } x && FileIdentity.Of(b, true) is { } y && x.Key == y.Key) return true;
        return PathUtil.SamePath(RealPath(a), RealPath(b));
    }

    /// <summary><paramref name="child"/> to folder <paramref name="parent"/> albo leży w nim - w tekście ścieżki albo na dysku.</summary>
    public static bool IsSameOrInside(string child, string parent)
    {
        if (PathUtil.IsSameOrInside(child, parent)) return true;
        for (string? p = RealPath(child); p != null; p = Path.GetDirectoryName(p))
            if (SameDirectory(p, parent)) return true;
        return false;
    }

    /// <summary>
    /// Czy dowiązanie <paramref name="link"/> prowadzi (wprost albo przez kolejne dowiązania) do
    /// <paramref name="entry"/> - zastąpienie tego elementu takim dowiązaniem skasowałoby jedyną treść.
    /// </summary>
    public static bool LinkLeadsTo(string link, string entry)
    {
        var cur = link;
        for (int i = 0; i < MaxLinks; i++)
        {
            if (LinkTarget(cur) is not { } target) return false;
            cur = Path.IsPathRooted(target) ? target : Path.Combine(RealPath(Path.GetDirectoryName(cur)!), target);
            if (Same(cur, entry)) return true;
        }
        return true; // pętla: na wszelki wypadek tak
    }

    /// <summary>
    /// Czy dwa foldery to w rzeczywistości jeden, także gdy system tego nie powie (udział sieciowy wskazujący na
    /// własny dysk, ten sam serwer zamontowany dwa razy): plik-próbka utworzony w jednym jest widoczny w drugim.
    /// </summary>
    public static bool SameFolderByProbe(string source, string dest)
    {
        var name = ".e3k-probe-" + Guid.NewGuid().ToString("N")[..12];
        var probe = Path.Combine(dest, name);
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write)) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // w celu nie da się pisać - niczego tam też nie zastąpimy
        }
        bool seen = File.Exists(Path.Combine(source, name));
        // Nieudane sprzątanie próbki nie może zmienić odpowiedzi.
        try { File.Delete(probe); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return seen;
    }
}
