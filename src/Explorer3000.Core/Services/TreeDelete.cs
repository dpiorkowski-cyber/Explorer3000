namespace Explorer3000.Services;

/// <summary>W folderze (albo pod nim) jest podłączony inny dysk - nie wolno go usuwać razem z zawartością.</summary>
public sealed class MountedInsideException(string mountPoint)
    : IOException(L.T($"jest tu podłączony dysk ({PathUtil.Printable(mountPoint)}) - najpierw go odłącz"));

/// <summary>
/// Usuwanie na zawsze. <c>Directory.Delete(recursive)</c> wchodzi w podłączone dyski (sshfs w ~/Serwery, rclone
/// w ~/Chmura, pendrive, bind) i kasuje pliki po drugiej stronie, a sam punkt zostaje jako „zajęty”.
/// </summary>
public static class TreeDelete
{
    /// <summary>Plik, dowiązanie (bez wchodzenia do celu) albo folder z zawartością.</summary>
    public static void Delete(string path)
    {
        WinNames.Check(path);
        if (!Directory.Exists(path) || new DirectoryInfo(path).LinkTarget != null)
        {
            File.Delete(path);
            return;
        }
        RefuseMounted(path);
        Directory.Delete(path, recursive: true);
    }

    /// <summary>Czy w tym folderze (Linux) wolno tworzyć i usuwać pliki.</summary>
    public static bool CanChange(string folder) => access(folder, CanWrite | CanEnter) == 0;

    /// <summary>
    /// Usunięcie na zawsze potwierdzone przez użytkownika: własne foldery bez prawa zapisu (np. skopiowane z płyty)
    /// dostają je przed usuwaniem. Gdy czegoś nie da się usunąć (cudzy folder, brak prawa w folderze nadrzędnym), nie
    /// usuwa niczego - inaczej połowa zawartości znikała, a reszta zostawała.
    /// </summary>
    public static void DeleteForced(string path)
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(path) || new DirectoryInfo(path).LinkTarget != null)
        {
            Delete(path);
            return;
        }
        RefuseMounted(path);
        var parent = Path.GetDirectoryName(Path.GetFullPath(path).TrimEnd('/'));
        if (parent != null && access(parent, CanWrite | CanEnter) != 0)
            throw new UnauthorizedAccessException(L.T($"brak prawa zapisu w folderze „{PathUtil.Printable(parent)}” - nic nie usunięto"));
        var changed = new List<(string Folder, UnixFileMode Mode)>();
        if (Stuck(path, changed) is { } stuck)
        {
            for (int i = changed.Count - 1; i >= 0; i--)
                try { File.SetUnixFileMode(changed[i].Folder, changed[i].Mode); } catch { }
            throw new UnauthorizedAccessException(L.T($"nie wolno usuwać zawartości folderu „{PathUtil.Printable(stuck)}” (np. należy do innego użytkownika) - nic nie usunięto"));
        }
        Directory.Delete(path, recursive: true);
    }

    /// <summary>
    /// Pierwszy folder, którego zawartości nie da się usunąć; po drodze nadaje prawa właściciela tam, gdzie wolno.
    /// Dowiązań nie śledzi - prawa poza usuwanym drzewem zostają.
    /// </summary>
    [global::System.Runtime.Versioning.SupportedOSPlatform("linux")]
    static string? Stuck(string folder, List<(string, UnixFileMode)> changed)
    {
        if (access(folder, CanRead | CanWrite | CanEnter) != 0)
        {
            try
            {
                var mode = File.GetUnixFileMode(folder);
                File.SetUnixFileMode(folder, mode | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                changed.Add((folder, mode));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // cudzy - niżej wyjdzie, czy szkodzi
        }
        try
        {
            bool writable = access(folder, CanWrite | CanEnter) == 0;
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (!writable) return folder; // pusty folder bez prawa zapisu da się usunąć, z zawartością nie
                if (entry is DirectoryInfo sub && sub.LinkTarget == null && Stuck(sub.FullName, changed) is { } stuck) return stuck;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return folder; }
        return null;
    }

    /// <summary>Czy ten użytkownik może tworzyć i usuwać elementy w folderze.</summary>
    internal static bool CanWriteTo(string folder) => OperatingSystem.IsWindows() || access(folder, CanWrite | CanEnter) == 0;

    /// <summary>
    /// Folder na dysku tylko do odczytu (obraz dysku, płyta, migawka): nikt w nim niczego nie zapisze. Zwykły brak praw
    /// to co innego (wtedy program proponuje przejęcie dysku).
    /// </summary>
    public static bool IsReadOnlyDisk(string folder) =>
        !OperatingSystem.IsWindows() && access(folder, CanWrite) != 0 && System.Runtime.InteropServices.Marshal.GetLastPInvokeError() == EROFS;

    const int EROFS = 30;
    const int CanEnter = 1, CanWrite = 2, CanRead = 4; // X_OK, W_OK, R_OK

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "access", SetLastError = true)]
    static extern int access([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path, int mode);

    /// <summary>Wyjątek, gdy folder jest punktem montowania albo ma taki punkt gdzieś w środku (Linux).</summary>
    public static void RefuseMounted(string path)
    {
        if (!OperatingSystem.IsLinux() || FsEntry.LinkTarget(path) != null || !Directory.Exists(path)) return;
        var real = FsEntry.RealPath(path);
        var inside = real == "/" ? "/" : real + "/";
        if (MountTable.Read().FirstOrDefault(m => m.Root == real || m.Root.StartsWith(inside, StringComparison.Ordinal)) is { } mount)
            throw new MountedInsideException(mount.Root);
    }
}
