namespace Explorer3000.Services;

/// <summary>Stan analizy zajętości słowami, wspólny dla okien Linuksa i Windows.</summary>
public static class DiskUsageText
{
    public static string Running(DiskUsageProgress p) =>
        L.T($"Skanuję… {p.Files:N0} {L.Pl(p.Files, "plik", "pliki", "plików")} · {p.Folders:N0} {L.Pl(p.Folders, "folder", "foldery", "folderów")} · {Fmt.Size(p.Bytes)} · {p.Elapsed:m\\:ss}");

    /// <summary>Wynik nie obejmuje wszystkiego: przerwano albo do części folderów nie ma dostępu.</summary>
    public static bool IsPartial(DiskUsageScanner scanner) => scanner.Progress.Cancelled || scanner.Root.DeniedInside > 0;

    public static string Result(DiskUsageScanner scanner)
    {
        var p = scanner.Progress;
        var root = scanner.Root;
        if (root.AccessDenied) return L.T("Nie masz dostępu do tego folderu, więc nie da się sprawdzić, co w nim jest.");
        if (!p.Cancelled && root is { Files: 0, Folders: 0, DeniedInside: 0 }) return L.T("Ten folder jest pusty.");
        var parts = new List<string>
        {
            p.Cancelled ? L.T("Zatrzymano, więc wynik jest niepełny:") : L.T($"Gotowe w {p.Elapsed.TotalSeconds:0.0} s:"),
            L.T($"{Fmt.Size(root.Size)} w {root.Files:N0} {L.Pl(root.Files, "pliku", "plikach", "plikach")} i {root.Folders:N0} {L.Pl(root.Folders, "folderze", "folderach", "folderach")}, na dysku zajmuje {(scanner.AllocatedIsEstimate ? "≈ " : "") + Fmt.Size(root.Allocated)}."),
        };
        if (root.DeniedInside > 0) parts.Add(L.T($"Bez {root.DeniedInside:N0} {L.Pl(root.DeniedInside, "folderu", "folderów", "folderów")}, do których nie masz dostępu."));
        if (p.Skipped > 0)
            parts.Add(OperatingSystem.IsWindows() ? L.T($"Pominięte dowiązania, inne dyski i foldery chmury: {p.Skipped:N0}.") : L.T($"Pominięte dowiązania i inne dyski: {p.Skipped:N0}."));
        return string.Join(" ", parts);
    }

    // ---------------------------------------------------------------- dlaczego czegoś teraz nie można

    /// <summary>Usunąć można plik albo w pełni policzony folder pod tym, od którego zaczęto; null, gdy można.</summary>
    public static string? WhyNotDelete(DiskRow row, DiskUsageScanner scanner)
    {
        if (row.IsFile) return null;
        if (row.IsGroup) return L.T("to kilka plików naraz: rozwiń je i usuń pojedynczo");
        if (row.Node.Parent == null || ReferenceEquals(row.Node, scanner.Root)) return L.T("od tego folderu zaczęła się analiza");
        if (row.Node.IsComplete) return null;
        return scanner.IsRunning ? L.T("poczekaj, aż skończy się skanowanie") : L.T("folder policzony tylko w części: zeskanuj go ponownie");
    }
}
