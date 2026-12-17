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
        var sources = steps.Select(s => s.From).ToHashSet(PathUtil.Comparer);

        // Cel zajęty przez element spoza zmienianych - pomiń ten krok, resztę zrób.
        var todo = new List<RenameStep>();
        foreach (var s in steps)
        {
            if (s.From == s.To) continue;
            if (PathUtil.Exists(s.To) && !sources.Contains(s.To) && !PathUtil.SamePath(s.From, s.To))
                errors.Add(L.T($"{Path.GetFileName(s.From)}: „{Path.GetFileName(s.To)}” już istnieje"));
            else if (!PathUtil.Exists(s.From))
                errors.Add(L.T($"{Path.GetFileName(s.From)}: już nie istnieje"));
            else
                todo.Add(s);
        }

        var temp = new List<(RenameStep Step, string Tmp)>();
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
            }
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
                try { PathUtil.Move(tmp, s.From); } catch { errors.Add(L.T($"{Path.GetFileName(s.From)}: został pod nazwą {Path.GetFileName(tmp)}")); }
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
}

public static class BatchRename
{
    /// <summary>Nowe nazwy dla elementów w podanej kolejności (numeracja idzie po tej kolejności).</summary>
    public static List<BatchRenameRow> Compute(IReadOnlyList<(string Path, bool IsDirectory, DateTime Modified)> items, BatchRenameOptions o)
    {
        Regex? rx = null;
        string? rxError = null;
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
            var name = (string.IsNullOrEmpty(o.Template) ? "{name}" : o.Template)
                .Replace("{name}", stem)
                .Replace("{n}", number)
                .Replace("{date}", modified.ToString("yyyy-MM-dd"));

            if (o.Find.Length > 0)
            {
                try
                {
                    name = rx != null
                        ? rx.Replace(name, o.Replace)
                        : ReplaceText(name, o.Find, o.Replace, o.MatchCase);
                }
                catch (RegexMatchTimeoutException) { rows.Add(new(path, file, L.T("wyrażenie liczy się za długo"))); continue; }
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

            var full = name.Trim() + ext;
            rows.Add(new(path, full, Renamer.Validate(full)));
        }

        // Dwa elementy z tą samą nową nazwą - oba błędne. Cel zajęty przez element spoza listy - błąd.
        var sources = items.Select(i => i.Path).ToHashSet(PathUtil.Comparer);
        var groups = rows.Where(r => r.Error == null)
            .GroupBy(r => Path.Combine(Path.GetDirectoryName(r.From)!, r.NewName), PathUtil.Comparer)
            .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.Error != null) continue;
            var target = Path.Combine(Path.GetDirectoryName(r.From)!, r.NewName);
            if (groups.Contains(r)) rows[i] = r with { Error = L.T("powtórzona nazwa") };
            else if (!sources.Contains(target) && PathUtil.Exists(target)) rows[i] = r with { Error = L.T("taki element już istnieje") };
        }
        return rows;
    }

    static string ReplaceText(string s, string find, string repl, bool matchCase) =>
        s.Replace(find, repl, matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    public static List<RenameStep> Steps(IEnumerable<BatchRenameRow> rows) =>
        rows.Where(r => r.Changed)
            .Select(r => new RenameStep(r.From, Path.Combine(Path.GetDirectoryName(r.From)!, r.NewName)))
            .ToList();
}
