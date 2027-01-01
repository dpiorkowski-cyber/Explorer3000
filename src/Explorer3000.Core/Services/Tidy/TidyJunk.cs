namespace Explorer3000.Services;

/// <summary>
/// Śmieci: to, co zostaje po systemie, programach i budowaniu, a czego nikt nie będzie szukał. Rozpoznane foldery daje
/// <see cref="DiskPatterns"/>, tu dochodzi system Windows albo Linux leżący na starym dysku lub w kopii.
/// Danych użytkownika (Users, home, ProgramData) nie rusza.
/// </summary>
static class TidyJunk
{
    static readonly HashSet<string> WindowsFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs", "MSOCache", "Config.Msi", // i18n: bez tłumaczenia
        "$WinREAgent", "$Windows.~BT", "$Windows.~WS", "$SysReset", "$GetCurrent", "Boot", "EFI", "OneDriveTemp",
    };

    static readonly HashSet<string> LinuxFolders = new(StringComparer.Ordinal)
    {
        "usr", "bin", "sbin", "lib", "lib32", "lib64", "boot", "proc", "sys", "dev", "run", "tmp", "snap", "lost+found",
    };

    static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        "Thumbs.db", "ehthumbs.db", "ehthumbs_vista.db", "desktop.ini", ".DS_Store", ".localized",
    };

    /// <summary>Pliki Windows leżące luzem na dysku systemowym. Pierwsze trzy to jego pamięć zapisana na dysk, zwykle po kilka GB.</summary>
    static readonly HashSet<string> WindowsFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys", "hiberfil.sys", "swapfile.sys", "bootmgr", "BOOTNXT", "DumpStack.log", "DumpStack.log.tmp",
    };

    public static bool IsJunk(DiskFile f) =>
        Files.Contains(f.Name) || WindowsFiles.Contains(f.Name)
        || f.Name.StartsWith("~$", StringComparison.Ordinal) || f.Name.StartsWith(".~lock.", StringComparison.Ordinal) // otwarty kiedyś dokument
        || f.Name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(FileCopy.PartSuffix, StringComparison.Ordinal);

    /// <summary>Foldery ze śmieciami i opis, co to jest.</summary>
    public static Dictionary<DiskNode, string> Find(DiskUsageScanner scanner, CancellationToken ct)
    {
        var found = new Dictionary<DiskNode, string>();
        foreach (var place in DiskPatterns.Find(scanner.Root, DiskReportContext.Current(scanner, scanner.Root), ct))
            if (place is { File: null, FilesOnly: false } && Describe(place) is { } note) found[place.Folder] = note;

        foreach (var node in DiskUsageScanner.Walk(scanner.Root))
        {
            ct.ThrowIfCancellationRequested();
            if (Has(node, "Windows") is { } windows && Has(windows, "System32") != null)
            {
                if (IsRunning(windows, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) continue;
                foreach (var c in node.Children.Where(c => WindowsFolders.Contains(c.Name)))
                    found[c] = c.Name.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase) ? WindowsPrograms : WindowsSystem; // i18n: bez tłumaczenia
            }
            else if (Has(node, "etc") != null && Has(node, "usr") is { } usr && Has(usr, "lib") != null)
            {
                if (IsRunning(usr, "/usr")) continue;
                foreach (var c in node.Children.Where(c => LinuxFolders.Contains(c.Name))) found[c] = LinuxSystem;
                if (Has(node, "var") is { } var)
                    foreach (var c in var.Children.Where(c => c.Name is "cache" or "log" or "tmp" or "run")) found[c] = LinuxSystem;
            }
        }
        return found;
    }

    /// <summary>Opis pliku, który leży poza rozpoznanym folderem; null, gdy to drobiazg (miniatury, niedokończone pobranie).</summary>
    public static string? NoteOf(DiskFile f) => WindowsFiles.Contains(f.Name) ? WindowsSystem : null;

    static string WindowsSystem => L.T("system Windows");
    static string WindowsPrograms => L.T("programy z Windows");
    static string LinuxSystem => L.T("system Linux");

    /// <summary>Opis całego systemu albo jego programów, a nie pamięci podręcznej, którą program odtworzy.</summary>
    public static bool IsSystem(string? note) => note != null && (note == WindowsSystem || note == WindowsPrograms || note == LinuxSystem);

    /// <summary>System, na którym program właśnie działa, to nie śmieć, także otwarty inną ścieżką (drugie montowanie).</summary>
    static bool IsRunning(DiskNode folder, string own) => own.Length > 0 && Directory.Exists(own)
        && (PathUtil.SamePath(folder.FullPath, own) || FileIdentity.Of(folder.FullPath, follow: false) is { } a && FileIdentity.Of(own, follow: false) is { } b && a.Key == b.Key);

    static string? Describe(DiskPlace p) => p.Pattern switch
    {
        DiskPattern.NodeModules => L.T("pakiety do programowania (node_modules)"),
        DiskPattern.PackageCache or DiskPattern.Build => p.Tag,
        DiskPattern.BrowserCache or DiskPattern.AppCache or DiskPattern.Temp or DiskPattern.Trash => p.Detail,
        _ => null, // kopie, maszyny i Pobrane przegląda człowiek
    };

    static DiskNode? Has(DiskNode node, string name) => node.Children.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
