namespace Explorer3000.Services;

/// <summary>Zmiana uprawnień jednego elementu; odwrócona cofa naprawę.</summary>
public sealed record ModeChange(string Path, UnixFileMode Old, UnixFileMode New, bool IsDirectory)
{
    public ModeChange Reversed => this with { Old = New, New = Old };
}

/// <param name="Changes">Co naprawa zmieni.</param>
/// <param name="Programs">Ile programów i skryptów zachowa prawo wykonywania.</param>
/// <param name="Errors">Czego nie dało się sprawdzić.</param>
public sealed record RepairPlan(List<ModeChange> Changes, int Programs, List<string> Errors)
{
    /// <summary>Pierwszy sprawdzany element.</summary>
    public string Root { get; init; } = "/";
}

/// <summary>
/// „Napraw uprawnienia…” (Linux): pliki skopiowane dawniej z NTFS, FAT albo exFAT mają uprawnienia z montowania
/// (<see cref="CopyMode"/>). Naprawa zabiera prawo wykonywania temu, co nie jest programem ani skryptem, a zapis dla
/// wszystkich (rwxrwxrwx, tak montuje ntfs-3g bez opcji) zamienia na zwykłe uprawnienia. Innych nie rusza.
/// </summary>
public static class PermissionRepair
{
    const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
    const UnixFileMode Everything = (UnixFileMode)0x1FF; // 0777

    // Bez #! też bywają uruchamiane: skrypt przez powłokę, a skrót .desktop bez tego prawa pulpit uważa za niezaufany.
    static readonly string[] RunnableExtensions = [".sh", ".desktop"];

    /// <summary>
    /// Sprawdza elementy razem z zawartością folderów. Nie wchodzi w dowiązania ani w podłączone w środku dyski.
    /// </summary>
    /// <param name="opened">Ścieżka to otwarty folder, a nie zaznaczony element: gdy prowadzi przez dowiązanie, liczy się jego cel.</param>
    public static RepairPlan Plan(IEnumerable<string> paths, bool opened, CancellationToken ct, Action<int>? onChecked = null)
    {
        var plan = new RepairPlan([], 0, []);
        if (OperatingSystem.IsWindows()) return plan;
        int programs = 0, seen = 0;
        var umask = CopyMode.Umask;
        var mounts = MountedDisks.Roots();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        var folders = new Stack<(DirectoryInfo Dir, string Real)>();

        void Check(FileSystemInfo info, string real, bool top)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (info.LinkTarget != null) return;
                bool dir = info is DirectoryInfo;
                if (dir && !top && mounts.Contains(real)) return;
                if (++seen % 500 == 0) onChecked?.Invoke(seen);
                var mode = info.UnixFileMode;
                bool runnable = !dir && (mode & Execute) != 0 && Runnable(info.FullName);
                if (runnable) programs++;
                var fixedMode = Repaired(mode, dir, runnable, umask);
                if (fixedMode != mode) plan.Changes.Add(new ModeChange(info.FullName, mode, fixedMode, dir));
                if (dir) folders.Push(((DirectoryInfo)info, real));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                plan.Errors.Add($"{info.Name}: {ex.Message}");
            }
        }

        foreach (var path in paths)
        {
            var real = FsEntry.RealPath(path);
            var start = opened ? real : path;
            if (plan.Root == "/") plan = plan with { Root = start };
            Check(TreeCopy.Info(start), real, top: true);
        }
        while (folders.TryPop(out var folder))
        {
            try
            {
                foreach (var child in folder.Dir.EnumerateFileSystemInfos("*", options)) Check(child, Path.Combine(folder.Real, child.Name), top: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                plan.Errors.Add($"{folder.Dir.Name}: {ex.Message}");
            }
        }
        return plan with { Programs = programs };
    }

    /// <summary>
    /// Nadaje uprawnienia z planu. Element, który od tamtej pory zniknął, zmienił uprawnienia albo stał się
    /// dowiązaniem, zostaje bez zmian. Cofnięcie to te same zmiany odwrócone (<see cref="ModeChange.Reversed"/>).
    /// </summary>
    public static (List<ModeChange> Done, List<string> Errors) Apply(IReadOnlyList<ModeChange> changes, CancellationToken ct, Action<int>? onDone = null)
    {
        var done = new List<ModeChange>();
        var errors = new List<string>();
        if (OperatingSystem.IsWindows()) return (done, errors);
        for (int i = 0; i < changes.Count && !ct.IsCancellationRequested; i++)
        {
            var c = changes[i];
            if (i % 500 == 0) onDone?.Invoke(i);
            try
            {
                var info = TreeCopy.Info(c.Path);
                if (info.LinkTarget != null || !info.Exists || info is DirectoryInfo != c.IsDirectory || info.UnixFileMode != c.Old) continue;
                File.SetUnixFileMode(c.Path, c.New);
                done.Add(c);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(c.Path)}: {ex.Message}");
            }
        }
        return (done, errors);
    }

    internal static UnixFileMode Repaired(UnixFileMode mode, bool isDirectory, bool runnable, UnixFileMode umask)
    {
        var repaired = mode == Everything ? mode & ~umask : mode;
        return isDirectory || runnable ? repaired : repaired & ~Execute;
    }

    static bool Runnable(string path) =>
        Executables.Detect(path) != ExecKind.None || RunnableExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Ścieżka leży na dysku, który nie przechowuje uprawnień - nie ma tam czego naprawiać.</summary>
    public static bool Impossible(string path) => FileSystems.LacksPermissions(FsEntry.RealPath(path), FileSystems.Mounts());

    /// <summary>Jak w <c>ls</c>: rwxr-xr-x.</summary>
    public static string Text(UnixFileMode mode) =>
        string.Create(9, mode, static (text, m) =>
        {
            for (int i = 0; i < 9; i++) text[i] = ((int)m & 0x100 >> i) != 0 ? "rwx"[i % 3] : '-';
        });
}
