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

/// <summary>Podgląd planu: wiersze listy, liczniki do filtra i podsumowanie „po ludzku”.</summary>
public static class SyncPreview
{
    public static readonly (SyncChange? Change, string Label)[] Filters =
    {
        (null, "Wszystko"),
        (SyncChange.Copy, "Kopiowanie"),
        (SyncChange.Update, "Aktualizacja"),
        (SyncChange.Delete, "Usuwanie"),
        (SyncChange.Folder, "Nowe foldery"),
        (SyncChange.Conflict, "Konflikty"),
        (SyncChange.Error, "Błędy odczytu"),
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
                    Action = "Błąd odczytu",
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
                    SyncChange.Copy => toRight ? "Kopiuj →" : "← Kopiuj",
                    SyncChange.Update => toRight ? "Aktualizuj →" : "← Aktualizuj",
                    SyncChange.Folder => toRight ? "Nowy folder →" : "← Nowy folder",
                    SyncChange.Delete => toRight ? "Usuń z prawej" : "Usuń z lewej",
                    _ => "Konflikt",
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
                    Target = Path.Combine(toRight || change == SyncChange.Conflict ? right : left, a.Relative),
                });
            }
        }
        return rows;
    }

    public static int Count(IEnumerable<SyncPreviewRow> rows, SyncChange? change) =>
        change == null ? rows.Count() : rows.Count(r => r.Change == change);

    /// <summary>Podsumowanie planu w zdaniach, np. „Do „D:\Kopia” trafią 3 nowe pliki (12 MB).”.</summary>
    public static List<string> Describe(SyncPlan plan)
    {
        var lines = new List<string>();
        foreach (var pp in plan.Pairs)
        {
            if (pp.Fatal != null) lines.Add("Wstrzymano: " + pp.Fatal);
        }

        var active = plan.Pairs.Where(p => p.Fatal == null).ToList();
        if (active.Count > 0 && !active.Any(p => p.Actions.Any(a => a.Kind != SyncActionKind.Conflict)) && active.All(p => p.ScanErrors.Count == 0))
        {
            lines.Add(active.Count == plan.Pairs.Count
                ? "Foldery są takie same - nie ma nic do zrobienia."
                : "Pozostałe foldery są takie same - nie ma w nich nic do zrobienia.");
            return lines;
        }

        foreach (var pp in active)
        {
            var mode = plan.Job.Mode;
            Side(lines, pp, toRight: true, src: pp.Pair.Left, dst: pp.Pair.Right, mode);
            Side(lines, pp, toRight: false, src: pp.Pair.Right, dst: pp.Pair.Left, mode);

            int conflicts = pp.Actions.Count(a => a.Kind == SyncActionKind.Conflict);
            if (conflicts > 0)
                lines.Add($"{conflicts} {Pl(conflicts, "konflikt zostanie pominięty", "konflikty zostaną pominięte", "konfliktów zostanie pominiętych")} - trzeba je rozstrzygnąć ręcznie (lista: filtr „Konflikty”).");
            if (pp.ScanErrors.Count > 0)
                lines.Add($"Nie udało się odczytać {pp.ScanErrors.Count} {Pl(pp.ScanErrors.Count, "elementu", "elementów", "elementów")} - zostaną pominięte (filtr „Błędy odczytu”).");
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
            lines.Add("Najwięcej zmian w: " + string.Join(", ", top.Select(t => $"{t.Name} ({t.Count})")) + ".");
        return lines;
    }

    static void Side(List<string> lines, SyncPairPlan pp, bool toRight, string src, string dst, SyncMode mode)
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

        var newDirs = dirs == 0 ? "" : $"{Pl(dirs, "powstanie", "powstaną", "powstanie")} {dirs} {Pl(dirs, "nowy folder", "nowe foldery", "nowych folderów")}";
        if (copies.Count > 0)
            lines.Add($"Do „{dst}” {Pl(copies.Count, "trafi", "trafią", "trafi")} {copies.Count} {Pl(copies.Count, "nowy plik", "nowe pliki", "nowych plików")} ({Fmt.Size(copies.Sum(a => a.Bytes))})"
                + (dirs > 0 ? $", {newDirs}." : "."));
        else if (dirs > 0)
            lines.Add($"W „{dst}” {newDirs}.");
        if (updates.Count > 0)
            lines.Add($"{updates.Count} {Pl(updates.Count, "plik", "pliki", "plików")} w „{dst}” {Pl(updates.Count, "zostanie zastąpiony", "zostaną zastąpione", "zostanie zastąpionych")} nowszą wersją ({Fmt.Size(updates.Sum(a => a.Bytes))}). Poprzednie wersje trafią do Kosza.");
        if (deletes.Count > 0)
        {
            int folders = deletes.Count(a => a.IsDirectory);
            var why = mode == SyncMode.TwoWay
                ? $"bo {Pl(deletes.Count, "usunięto go", "usunięto je", "usunięto je")} w „{src}”"
                : $"bo nie ma {Pl(deletes.Count, "go", "ich", "ich")} w „{src}”";
            var withFolders = folders > 0 ? $", w tym {folders} {Pl(folders, "folder", "foldery", "folderów")} z całą zawartością" : "";
            lines.Add($"Z „{dst}” {Pl(deletes.Count, "zniknie", "znikną", "zniknie")} {deletes.Count} {Pl(deletes.Count, "element", "elementy", "elementów")} ({Fmt.Size(deletes.Sum(a => a.Bytes))}{withFolders}), {why}. Trafią do Kosza.");
        }
    }

    /// <summary>Polska odmiana po liczbie: 1 plik, 2-4 pliki (ale 12-14 plików), 5+ plików.</summary>
    public static string Pl(long n, string one, string few, string many)
    {
        if (n == 1) return one;
        long last = n % 10, lastTwo = n % 100;
        return last is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? few : many;
    }
}
