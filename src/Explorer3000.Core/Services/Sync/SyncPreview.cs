using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Rodzaj zmiany w podglądzie - do filtra („co zostanie usunięte, co skopiowane”).</summary>
public enum SyncChange { Copy, Update, Delete, Folder, Conflict, Error }

/// <summary>Wiersz listy zmian (jak w eksploratorze): akcja, nazwa, folder, rozmiar, data.</summary>
public sealed class SyncPreviewRow
{
    public SyncChange Change { get; init; }
    public string Action { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>Folder względem pary (przy kilku parach poprzedzony nazwą folderu docelowego).</summary>
    public string Folder { get; init; } = "";
    public long Bytes { get; init; }
    public string SizeText => Change is SyncChange.Folder or SyncChange.Conflict or SyncChange.Error || Bytes == 0 && IsDirectory ? "" : Fmt.Size(Bytes);
    public DateTime? Modified { get; init; }
    public string ModifiedText => Modified is { } m ? m.ToString("yyyy-MM-dd HH:mm") : "";
    public bool IsDirectory { get; init; }
    public string? Note { get; init; }
    /// <summary>Pełna ścieżka miejsca, które się zmieni (do podpowiedzi).</summary>
    public string Target { get; init; } = "";
    public string Tooltip => Note == null ? Target : Target + "\n" + Note;
    /// <summary>Kolejność rodzajów przy sortowaniu po akcji: najpierw to, co wymaga uwagi.</summary>
    public int Order => Change switch
    {
        SyncChange.Error => 0,
        SyncChange.Conflict => 1,
        SyncChange.Delete => 2,
        SyncChange.Update => 3,
        SyncChange.Copy => 4,
        _ => 5,
    };
}

/// <summary>Zdanie podsumowania planu; <see cref="Alert"/>: wymaga uwagi (okna pokazują je w kolorze ostrzeżenia).</summary>
public sealed record SyncSummaryLine(string Text, bool Alert = false);

/// <summary>Podgląd planu: wiersze listy, liczniki do filtra i podsumowanie „po ludzku”.</summary>
public static class SyncPreview
{
    public static readonly (SyncChange? Change, string Label)[] Filters =
    {
        (null, L.T("Wszystko")),
        (SyncChange.Copy, L.T("Kopiowanie")),
        (SyncChange.Update, L.T("Aktualizacja")),
        (SyncChange.Delete, L.T("Usuwanie")),
        (SyncChange.Folder, L.T("Nowe foldery")),
        (SyncChange.Conflict, L.T("Konflikty")),
        (SyncChange.Error, L.T("Błędy odczytu")),
    };

    public static List<SyncPreviewRow> Rows(SyncPlan plan)
    {
        var rows = new List<SyncPreviewRow>();
        bool many = plan.Pairs.Count > 1;
        foreach (var pp in plan.Pairs)
        {
            string left = pp.Pair.Left, right = pp.Pair.Right;
            string prefix = many ? SyncRunner.FolderName(right) : "";
            foreach (var e in pp.ScanErrors)
            {
                int colon = e.LastIndexOf(": ", StringComparison.Ordinal);
                rows.Add(new SyncPreviewRow
                {
                    Change = SyncChange.Error,
                    Action = L.T("Błąd odczytu"),
                    Name = colon > 0 ? e[..colon] : e,
                    Folder = prefix,
                    Note = colon > 0 ? e[(colon + 2)..] : null,
                    Target = colon > 0 ? e[..colon] : e,
                });
            }
            foreach (var a in pp.Actions)
            {
                bool toRight = a.Kind is SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight or SyncActionKind.DeleteRight;
                var change = a.Kind switch
                {
                    SyncActionKind.Conflict => SyncChange.Conflict,
                    SyncActionKind.CreateDirLeft or SyncActionKind.CreateDirRight => SyncChange.Folder,
                    _ when a.IsDelete => SyncChange.Delete,
                    _ when a.Overwrite => SyncChange.Update,
                    _ => SyncChange.Copy,
                };
                var action = change switch
                {
                    SyncChange.Copy => toRight ? L.T("Kopiuj →") : L.T("← Kopiuj"),
                    SyncChange.Update => toRight ? L.T("Aktualizuj →") : L.T("← Aktualizuj"),
                    SyncChange.Folder => toRight ? L.T("Nowy folder →") : L.T("← Nowy folder"),
                    SyncChange.Delete => toRight ? L.T("Usuń z prawej") : L.T("Usuń z lewej"),
                    _ => L.T("Konflikt"),
                };
                var parent = Path.GetDirectoryName(a.Relative) ?? "";
                var folder = many ? (parent.Length > 0 ? Path.Combine(prefix, parent) : prefix) : parent;
                rows.Add(new SyncPreviewRow
                {
                    Change = change,
                    Action = action,
                    Name = Path.GetFileName(a.Relative),
                    Folder = folder,
                    Bytes = a.Bytes,
                    IsDirectory = a.IsDirectory,
                    Modified = a.Modified?.ToLocalTime(),
                    Note = a.Note,
                    Target = SyncEngine.PathIn(toRight || change == SyncChange.Conflict ? right : left, a.Relative),
                });
            }
        }
        return rows;
    }

    public static int Count(IEnumerable<SyncPreviewRow> rows, SyncChange? change) =>
        change == null ? rows.Count() : rows.Count(r => r.Change == change);

    /// <summary>Podsumowanie planu w zdaniach, np. „Do „D:\Kopia” trafią 3 nowe pliki (12 MB).”.</summary>
    /// <remarks>Zdania wymagające uwagi (wstrzymane pary, konflikty, błędy odczytu) mają <see cref="SyncSummaryLine.Alert"/> -
    /// okna wyróżniają je kolorem bez zaglądania w tekst (który zależy od języka).</remarks>
    public static List<SyncSummaryLine> Describe(SyncPlan plan)
    {
        var lines = new List<SyncSummaryLine>();
        foreach (var pp in plan.Pairs)
        {
            if (pp.Fatal != null) lines.Add(new(L.T($"Wstrzymano: {pp.Fatal}"), Alert: true));
        }

        var active = plan.Pairs.Where(p => p.Fatal == null).ToList();
        if (active.Count > 0 && !active.Any(p => p.Actions.Any(a => a.Kind != SyncActionKind.Conflict)) && active.All(p => p.ScanErrors.Count == 0))
        {
            lines.Add(new(active.Count == plan.Pairs.Count
                ? L.T("Foldery są takie same - nie ma nic do zrobienia.")
                : L.T("Pozostałe foldery są takie same - nie ma w nich nic do zrobienia.")));
            return lines;
        }

        foreach (var pp in active)
        {
            var mode = plan.Job.Mode;
            if (pp.CreatesRootOn != null && pp.Actions.Count > 0)
                lines.Add(new(L.T($"Folder „{pp.Pair.Right}” nie istnieje - zostanie utworzony na dysku zamontowanym w „{pp.CreatesRootOn}”. Jeśli kopia miała trafić na inny dysk (np. niepodłączony), przerwij, podłącz dysk i uruchom jeszcze raz."), Alert: true));
            if (pp.FsNote != null && pp.Actions.Count > 0)
                lines.Add(new($"{pp.Pair.Right}: {pp.FsNote}"));
            Side(lines, pp, toRight: true, src: pp.Pair.Left, dst: pp.Pair.Right, mode, plan.Job.Versioning);
            Side(lines, pp, toRight: false, src: pp.Pair.Right, dst: pp.Pair.Left, mode, plan.Job.Versioning);

            int conflicts = pp.Actions.Count(a => a.Kind == SyncActionKind.Conflict);
            if (conflicts > 0)
                lines.Add(new(L.T($"{conflicts} {Pl(conflicts, "konflikt zostanie pominięty", "konflikty zostaną pominięte", "konfliktów zostanie pominiętych")} - trzeba je rozstrzygnąć ręcznie (lista: filtr „Konflikty”)."), Alert: true));
            if (pp.ScanErrors.Count > 0)
                lines.Add(new(L.T($"Nie udało się odczytać {pp.ScanErrors.Count} {Pl(pp.ScanErrors.Count, "elementu", "elementów", "elementów")} - zostaną pominięte (filtr „Błędy odczytu”)."), Alert: true));
        }

        // Gdzie jest najwięcej zmian (pierwszy poziom podfolderów).
        var top = active.SelectMany(p => p.Actions)
            .Where(a => a.Kind != SyncActionKind.Conflict)
            .Select(a => a.Relative.Split(Path.DirectorySeparatorChar)[0] is var first && first != a.Relative ? first : null)
            .Where(f => f != null)
            .GroupBy(f => f!, PathUtil.Comparer)
            .Select(g => (Name: g.Key, Count: g.Count()))
            .OrderByDescending(g => g.Count)
            .Take(3)
            .ToList();
        int total = active.Sum(p => p.Actions.Count(a => a.Kind != SyncActionKind.Conflict));
        if (top.Count > 0 && total >= 10)
            lines.Add(new(L.T($"Najwięcej zmian w: {string.Join(", ", top.Select(t => $"{t.Name} ({t.Count})"))}.")));
        return lines;
    }

    static void Side(List<SyncSummaryLine> lines, SyncPairPlan pp, bool toRight, string src, string dst, SyncMode mode, bool versions)
    {
        bool Dir(SyncAction a) => toRight
            ? a.Kind is SyncActionKind.CopyToRight or SyncActionKind.CreateDirRight or SyncActionKind.DeleteRight
            : a.Kind is SyncActionKind.CopyToLeft or SyncActionKind.CreateDirLeft or SyncActionKind.DeleteLeft;
        var mine = pp.Actions.Where(Dir).ToList();
        if (mine.Count == 0) return;

        var copies = mine.Where(a => a.IsCopy && !a.Overwrite).ToList();
        var updates = mine.Where(a => a.IsCopy && a.Overwrite).ToList();
        var dirs = mine.Count(a => a.Kind is SyncActionKind.CreateDirLeft or SyncActionKind.CreateDirRight);
        var deletes = mine.Where(a => a.IsDelete).ToList();

        string newDirs = $"{dirs} {Pl(dirs, "nowy folder", "nowe foldery", "nowych folderów")}";
        string copied = $"{copies.Count} {Pl(copies.Count, "nowy plik", "nowe pliki", "nowych plików")}", size = Fmt.Size(copies.Sum(a => a.Bytes));
        if (copies.Count > 0 && dirs > 0)
            lines.Add(new(L.T($"Do „{dst}” {Pl(copies.Count, "trafi", "trafią", "trafi")} {copied} ({size}), {Pl(dirs, "powstanie", "powstaną", "powstanie")} {newDirs}.")));
        else if (copies.Count > 0)
            lines.Add(new(L.T($"Do „{dst}” {Pl(copies.Count, "trafi", "trafią", "trafi")} {copied} ({size}).")));
        else if (dirs > 0)
            lines.Add(new(L.T($"W „{dst}” {Pl(dirs, "powstanie", "powstaną", "powstanie")} {newDirs}.")));
        if (updates.Count > 0)
            lines.Add(new(L.T($"{updates.Count} {Pl(updates.Count, "plik", "pliki", "plików")} w „{dst}” {Pl(updates.Count, "zostanie zastąpiony", "zostaną zastąpione", "zostanie zastąpionych")} nowszą wersją ({Fmt.Size(updates.Sum(a => a.Bytes))}).") + " " + (versions ? L.T("Poprzednie wersje trafią do folderu wersji.") : L.T("Poprzednie wersje trafią do Kosza."))));
        if (deletes.Count > 0)
        {
            int folders = deletes.Count(a => a.IsDirectory);
            var why = mode == SyncMode.TwoWay
                ? L.T($"bo {Pl(deletes.Count, "usunięto go", "usunięto je", "usunięto je")} w „{src}”")
                : L.T($"bo nie ma {Pl(deletes.Count, "go", "ich", "ich")} w „{src}”");
            var withFolders = folders > 0 ? L.T($", w tym {folders} {Pl(folders, "folder", "foldery", "folderów")} z całą zawartością") : "";
            lines.Add(new(L.T($"Z „{dst}” {Pl(deletes.Count, "zniknie", "znikną", "zniknie")} {deletes.Count} {Pl(deletes.Count, "element", "elementy", "elementów")} ({Fmt.Size(deletes.Sum(a => a.Bytes))}{withFolders}), {why}.") + " " + (versions ? L.T("Trafią do folderu wersji.") : L.T("Trafią do Kosza."))));
        }
    }

    /// <summary>Polska odmiana po liczbie: 1 plik, 2-4 pliki (ale 12-14 plików), 5+ plików.</summary>
    public static string Pl(long n, string one, string few, string many) => L.Pl(n, one, few, many);
}
