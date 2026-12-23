using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Jedna zmiana nazwy (pełne ścieżki w tym samym folderze).</summary>
public sealed record RenameStep(string From, string To);

/// <summary>
/// Zmiana nazw jednego albo wielu elementów, z cofaniem. Wiele naraz idzie w dwóch krokach (najpierw nazwy
/// tymczasowe, potem docelowe), więc zamiana „a↔b” i zmiana samej wielkości liter też działają.
/// </summary>
public static class Renamer
{
    public sealed record Result(List<RenameStep> Done, List<string> Errors);

    public static Result Apply(IReadOnlyList<RenameStep> steps)
    {
        var done = new List<RenameStep>();
        var errors = new List<string>();
        static string Taken(RenameStep s) => L.T($"{Path.GetFileName(s.From)}: „{Path.GetFileName(s.To)}” już istnieje");

        // Cel zajęty przez element, który zostaje na miejscu - pomiń ten krok, resztę zrób. Pominięty też zostaje
        // i zajmuje nazwę, więc sprawdzamy do skutku: przy 1→2, 2→3, 3→4 i zajętym „4” nie zmienia się nic.
        var todo = steps.Where(s => s.From != s.To).ToList();
        var refused = new Dictionary<RenameStep, string>();
        foreach (var s in todo.Where(s => !FsEntry.Exists(s.From)))
            refused[s] = L.T($"{Path.GetFileName(s.From)}: już nie istnieje");
        foreach (var s in todo.Where(s => WinNames.Misread(s.From) || WinNames.Misread(s.To)))
            refused[s] = WinNames.Refusal(WinNames.Misread(s.From) ? s.From : s.To);
        var sources = todo.Where(s => !refused.ContainsKey(s)).Select(s => s.From).ToHashSet(PathUtil.Comparer);
        for (int before = -1; before != refused.Count;)
        {
            before = refused.Count;
            foreach (var s in todo.AsEnumerable().Reverse())
            {
                if (refused.ContainsKey(s) || sources.Contains(s.To) || !Occupied(s.From, s.To)) continue;
                refused[s] = Taken(s);
                sources.Remove(s.From);
            }
        }
        errors.AddRange(todo.Where(refused.ContainsKey).Select(s => refused[s]));
        todo.RemoveAll(refused.ContainsKey);

        void Back(RenameStep s, string tmp)
        {
            try { PathUtil.Move(tmp, s.From); }
            catch
            {
                // Dawną nazwę zajął już kto inny: obok niej, z numerem - nie pod nazwą tymczasową.
                var left = tmp;
                try
                {
                    var free = PathUtil.UniqueName(s.From, Directory.Exists(tmp));
                    PathUtil.Move(tmp, free);
                    left = free;
                }
                catch { }
                errors.Add(L.T($"{Path.GetFileName(s.From)}: został pod nazwą {Path.GetFileName(left)}"));
            }
        }

        var temp = new List<(RenameStep Step, string Tmp)>();
        var stayed = new HashSet<string>(PathUtil.Comparer);
        foreach (var s in todo)
        {
            // Bez kropki na początku: Samba („hide dot files”) zapisuje plikowi z nazwą od kropki atrybut „ukryty”
            // i zostaje on po zmianie na właściwą nazwę - plik znikał z listy na udziale z Minta.
            var tmp = Path.Combine(Path.GetDirectoryName(s.From)!, "e3k-rename-" + Guid.NewGuid().ToString("N")[..12] + ".tmp");
            try
            {
                PathUtil.Move(s.From, tmp);
                temp.Add((s, tmp));
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(s.From)}: {ex.Message}");
                stayed.Add(s.From);
            }
        }
        // Element, którego nie dało się ruszyć, zajmuje swoją nazwę: kto miał ją dostać, wraca, póki jego nazwa jest wolna.
        while (temp.FindLastIndex(t => stayed.Contains(t.Step.To)) is >= 0 and var i)
        {
            var (s, tmp) = temp[i];
            temp.RemoveAt(i);
            errors.Add(Taken(s));
            Back(s, tmp);
            stayed.Add(s.From);
        }
        foreach (var (s, tmp) in temp)
        {
            try
            {
                PathUtil.Move(tmp, s.To);
                done.Add(s);
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(s.From)}: {ex.Message}");
                Back(s, tmp);
            }
        }
        return new Result(done, errors);
    }

    /// <summary>Cofnięcie: te same kroki w drugą stronę.</summary>
    public static Result Undo(IReadOnlyList<RenameStep> done) =>
        Apply(done.Select(s => new RenameStep(s.To, s.From)).ToList());

    public static readonly char[] Invalid = OperatingSystem.IsWindows()
        ? Path.GetInvalidFileNameChars()
        : new[] { '/', '\0' };

    /// <summary>
    /// Pod nazwą <paramref name="to"/> jest coś innego niż sam <paramref name="from"/>. Dowiązanie donikąd też zajmuje
    /// nazwę; na dysku bez rozróżniania wielkości liter „Foto” → „foto” to ten sam wpis, więc nie kolizja.
    /// </summary>
    public static bool Occupied(string from, string to) =>
        FsEntry.Exists(to) && !PathUtil.SamePath(from, to) && !PathUtil.IsOwnCaseVariant(from, to);

    /// <summary>
    /// Nazwa wpisana w polu zmiany nazwy: bez zmian zostaje bez zmian; przypadkowe spacje na brzegach są obcinane,
    /// chyba że dotychczasowa nazwa sama je ma (F2 i Enter nie może po cichu przemianować „notatka ”).
    /// </summary>
    public static string TypedName(string current, string typed)
    {
        if (typed == current) return typed;
        if (current.Length == 0 || !char.IsWhiteSpace(current[0])) typed = typed.TrimStart();
        if (current.Length == 0 || !char.IsWhiteSpace(current[^1])) typed = typed.TrimEnd();
        return typed;
    }

    /// <summary>Komunikat o błędnej nazwie albo null, gdy nazwa jest dobra.</summary>
    public static string? Validate(string name)
    {
        if (name.Length == 0) return L.T("pusta nazwa");
        if (name.IndexOfAny(Invalid) >= 0)
            return OperatingSystem.IsWindows() ? L.T("niedozwolony znak (\\ / : * ? \" < > |)") : L.T("niedozwolony znak /");
        if (name is "." or "..") return L.T("niedozwolona nazwa");
        if (OperatingSystem.IsWindows() && (name.EndsWith('.') || name.EndsWith(' '))) return L.T("nazwa nie może kończyć się kropką ani spacją");
        return null;
    }
}

public enum RenameCase { Keep, Lower, Upper, Title }

/// <summary>Ustawienia zmiany nazw wielu plików (okno „Zmień nazwy”).</summary>
public sealed class BatchRenameOptions
{
    /// <summary>Wzór nazwy (bez rozszerzenia): {name} - dotychczasowa nazwa, {n} - numer, {date} - data modyfikacji (rrrr-MM-dd).</summary>
    public string Template { get; set; } = "{name}";
    public string Find { get; set; } = "";
    public string Replace { get; set; } = "";
    public bool Regex { get; set; }
    public bool MatchCase { get; set; }
    public int Start { get; set; } = 1;
    public int Digits { get; set; } = 1;
    public RenameCase Case { get; set; }
    /// <summary>Nowe rozszerzenie (bez kropki); null - bez zmian, "" - usuń.</summary>
    public string? Extension { get; set; }
}

public sealed record BatchRenameRow(string From, string NewName, string? Error)
{
    public string OldName => Path.GetFileName(From);
    public bool Changed => Error == null && NewName != OldName;

    /// <summary>
    /// Plik spoza listy, który ma już nową nazwę (np. „pc.txt”, gdy „pc (1).txt” ma się nim stać) - wtedy można
    /// „zastąpić starszy plik”: starszy z dwóch idzie do kosza, nowszy zostaje pod tą nazwą. Tylko plik na plik.
    /// </summary>
    public string? Occupant { get; init; }

    /// <summary>Plik zajmujący nazwę jest starszy (zostanie zastąpiony); false - starszy jest zmieniany plik.</summary>
    public bool OccupantIsOlder { get; init; }

    public bool CanReplaceOlder => Occupant != null;
}

/// <summary>Zmiana nazwy z zastąpieniem starszego pliku: najpierw <see cref="ToTrash"/> do kosza, potem <see cref="Steps"/>.</summary>
public sealed record ReplacePlan(List<RenameStep> Steps, List<string> ToTrash);

public static class BatchRename
{
    /// <summary>Nowe nazwy dla elementów w podanej kolejności (numeracja idzie po tej kolejności).</summary>
    /// <param name="replaceOlder">Wiersze z wybranym „zastąp starszy plik”: zwalniają swoje nazwy dla następnych.</param>
    public static List<BatchRenameRow> Compute(IReadOnlyList<(string Path, bool IsDirectory, DateTime Modified)> items, BatchRenameOptions o,
        ISet<string>? replaceOlder = null)
    {
        Regex? rx = null;
        string? rxError = null;
        var rxTime = new System.Diagnostics.Stopwatch(); // wszystkie nazwy razem: podgląd liczy się po każdym znaku
        if (o.Find.Length > 0 && o.Regex)
        {
            try { rx = new Regex(o.Find, o.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); }
            catch (ArgumentException ex) { rxError = L.T($"błędne wyrażenie: {ex.Message}"); }
        }

        var rows = new List<BatchRenameRow>();
        for (int i = 0; i < items.Count; i++)
        {
            var (path, isDir, modified) = items[i];
            var file = Path.GetFileName(path);
            var stem = isDir ? file : Path.GetFileNameWithoutExtension(file);
            var ext = isDir ? "" : Path.GetExtension(file);
            if (stem.Length == 0) { stem = file; ext = ""; } // „.bashrc”
            if (rxError != null) { rows.Add(new(path, file, rxError)); continue; }

            var number = (o.Start + i).ToString(CultureInfo.InvariantCulture).PadLeft(Math.Clamp(o.Digits, 1, 9), '0');
            // Jedno przejście: „{n}” albo „{date}” w samej dotychczasowej nazwie zostaje, jak było.
            var name = System.Text.RegularExpressions.Regex.Replace(string.IsNullOrEmpty(o.Template) ? "{name}" : o.Template,
                @"\{(name|n|date)\}", m => m.Groups[1].Value switch { "name" => stem, "n" => number, _ => modified.ToString("yyyy-MM-dd") });

            if (o.Find.Length > 0)
            {
                if (rxTime.ElapsedMilliseconds > 1000) { rows.Add(new(path, file, L.T("wyrażenie liczy się za długo"))); continue; }
                try
                {
                    if (rx != null) rxTime.Start();
                    name = rx != null
                        ? rx.Replace(name, o.Replace)
                        : ReplaceText(name, o.Find, o.Replace, o.MatchCase);
                }
                catch (RegexMatchTimeoutException) { rows.Add(new(path, file, L.T("wyrażenie liczy się za długo"))); continue; }
                finally { rxTime.Stop(); }
            }

            name = o.Case switch
            {
                RenameCase.Lower => name.ToLower(CultureInfo.CurrentCulture),
                RenameCase.Upper => name.ToUpper(CultureInfo.CurrentCulture),
                RenameCase.Title => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name.ToLower(CultureInfo.CurrentCulture)),
                _ => name,
            };
            if (!isDir && o.Extension != null)
                ext = o.Extension.Trim().TrimStart('.') is { Length: > 0 } e ? "." + e : "";
            if (o.Case == RenameCase.Lower) ext = ext.ToLowerInvariant();
            else if (o.Case == RenameCase.Upper) ext = ext.ToUpperInvariant();

            var full = Renamer.TypedName(stem, name) + ext;
            // Bez zmiany nazwy nie ma czego sprawdzać: „a ” z WSL na Windows to nie błąd, zostaje, jak jest.
            rows.Add(new(path, full, full == file ? null : Renamer.Validate(full)));
        }

        // Dwa elementy z tą samą nową nazwą - oba błędne. Cel zajęty przez element, który nazwy nie zmienia (spoza
        // listy albo z listy, ale bez zmiany - np. „pc.txt” przy zaznaczonym całym folderze) - kolizja.
        var listed = rows.Where(r => r.Error == null && r.NewName != r.OldName).Select(r => r.From).ToHashSet(PathUtil.Comparer);
        var sources = new HashSet<string>(listed, PathUtil.Comparer); // te, które naprawdę zwolnią swoją nazwę
        var groups = rows.Where(r => r.Error == null && r.NewName != r.OldName)
            .GroupBy(r => Path.Combine(Path.GetDirectoryName(r.From)!, r.NewName), PathUtil.Comparer)
            .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        // Wiersz z błędem nie zwalnia swojej nazwy, więc ten, który miał ją przejąć, też nie przejdzie - do skutku.
        var targets = rows.Select(r => Path.Combine(Path.GetDirectoryName(r.From)!, r.NewName)).ToList();
        var takers = Enumerable.Range(0, rows.Count).ToLookup(i => targets[i], PathUtil.Comparer); // kto przejmuje daną nazwę
        var check = new Queue<int>(Enumerable.Range(0, rows.Count));
        while (check.TryDequeue(out int i))
        {
            var r = rows[i];
            if (r.Error != null || r.NewName == r.OldName) continue; // bez zmiany - nie koliduje sam ze sobą
            var target = targets[i];
            if (groups.Contains(r)) rows[i] = r with { Error = L.T("powtórzona nazwa") };
            else if (!sources.Contains(target) && Renamer.Occupied(r.From, target))
            {
                // Plik na plik (np. pobrany drugi raz „pc (1).txt” → „pc.txt”): do wyboru „zastąp starszy plik”.
                // Nie wtedy, gdy zajmujący sam jest na liście do zmiany - nie jest do wyrzucenia.
                if (!listed.Contains(target) && File.Exists(r.From) && File.Exists(target) && !PathUtil.SamePath(r.From, target)
                    && OccupantOlder(target, r.From) is { } older)
                    rows[i] = r with
                    {
                        Error = older ? L.T("istnieje starszy plik o tej nazwie") : L.T("istnieje nowszy plik o tej nazwie"),
                        Occupant = target,
                        OccupantIsOlder = older,
                    };
                else rows[i] = r with { Error = L.T("taki element już istnieje") };
            }
            else continue;
            if (rows[i].Occupant != null && replaceOlder?.Contains(r.From) == true) continue;
            sources.Remove(r.From);
            foreach (var taker in takers[r.From]) check.Enqueue(taker);
        }
        return rows;
    }

    /// <summary>
    /// Zmiana nazwy jednego pliku na nazwę zajętą przez inny plik: plan „zastąp starszy plik” (jak w
    /// <see cref="Plan"/>) albo null, gdy to nie jest plik na plik.
    /// </summary>
    public static (ReplacePlan Plan, bool OccupantIsOlder)? ReplaceOlder(string from, string to)
    {
        if (!File.Exists(from) || !File.Exists(to) || PathUtil.SamePath(from, to) || OccupantOlder(to, from) is not { } older) return null;
        return (older ? new ReplacePlan(new() { new RenameStep(from, to) }, new() { to }) : new ReplacePlan(new(), new() { from }), older);
    }

    /// <summary>Komunikat po „zastąp starszy plik” (Linux i Windows).</summary>
    public static string ReplaceMessage(IReadOnlyList<RenameStep> done, IReadOnlyList<string> trashed) =>
        done.Count == 1 && trashed.Count == 1 ? L.T($"Zastąpiono starszy plik „{Path.GetFileName(done[0].To)}” (starszy w koszu)")
        : done.Count == 0 && trashed.Count == 1 ? L.T($"Starszy plik „{Path.GetFileName(trashed[0])}” w koszu, nowszy zostaje")
        : L.T($"Zmieniono nazwy: {Fmt.Count(done.Count)}, starsze pliki w koszu: {Fmt.Count(trashed.Count)}");

    /// <summary>Czy <paramref name="occupant"/> jest starszy od <paramref name="source"/> (data modyfikacji); null - nie da się odczytać.</summary>
    internal static bool? OccupantOlder(string occupant, string source)
    {
        try { return FileDate.Utc(occupant) < FileDate.Utc(source); }
        catch { return null; }
    }

    /// <summary>
    /// Plan zmian z „zastąp starszy plik” dla wybranych wierszy kolizji: starszy plik zajmujący nazwę idzie do kosza,
    /// a zmieniany przejmuje nazwę; gdy to zmieniany jest starszy (albo tak samo stary) - on idzie do kosza, a
    /// pod nazwą zostaje nowszy, który już ją ma. Pozostałe wiersze jak w <see cref="Steps"/>.
    /// </summary>
    public static ReplacePlan Plan(IEnumerable<BatchRenameRow> rows, ISet<string> replaceOlder)
    {
        var steps = new List<RenameStep>();
        var trash = new List<string>();
        foreach (var r in rows)
        {
            if (r.Changed)
            {
                steps.Add(new RenameStep(r.From, Path.Combine(Path.GetDirectoryName(r.From)!, r.NewName)));
                continue;
            }
            if (r.Occupant == null || !replaceOlder.Contains(r.From)) continue;
            // Daty mogły się zmienić od podglądu - liczy się stan teraz.
            bool older = OccupantOlder(r.Occupant, r.From) ?? r.OccupantIsOlder;
            if (older)
            {
                trash.Add(r.Occupant);
                steps.Add(new RenameStep(r.From, r.Occupant));
            }
            else trash.Add(r.From);
        }
        return new ReplacePlan(steps, trash);
    }

    static string ReplaceText(string s, string find, string repl, bool matchCase) =>
        s.Replace(find, repl, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    public static List<RenameStep> Steps(IEnumerable<BatchRenameRow> rows) =>
        rows.Where(r => r.Changed)
            .Select(r => new RenameStep(r.From, Path.Combine(Path.GetDirectoryName(r.From)!, r.NewName)))
            .ToList();
}
