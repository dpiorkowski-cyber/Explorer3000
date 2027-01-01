using System.Globalization;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Raport z Porządków zapisany na tym komputerze: krótki tekst (.md) i obok niego tabela CSV z każdym plikiem. W obu są
/// nazwy i ścieżki prywatnych plików, więc tekst zaczyna się od tego zdania, a program nigdzie ich nie wysyła.
/// </summary>
public static class TidyReportFile
{
    /// <param name="said">Zdania modelu według numeru propozycji.</param>
    /// <returns>Ścieżka tabeli.</returns>
    public static string Save(string path, TidyReport report, TidyDecisions decisions, IReadOnlyDictionary<int, string> said, DateTime now, CancellationToken ct = default)
    {
        bool replaces = File.Exists(path);
        var table = TableFor(path, replaces);
        WriteTable(table, report.Index, decisions, ct);
        File.WriteAllText(path, Text(report, decisions, said, Path.GetFileName(table), now), new UTF8Encoding(false));
        return table;
    }

    /// <summary>Tabela obok raportu. Cudzego pliku o tej nazwie nie zastępuje, chyba że zastępowany jest też sam raport.</summary>
    static string TableFor(string path, bool replaces)
    {
        var bare = Path.Join(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path)) + L.T("-pliki");
        var name = bare + ".csv";
        for (int i = 2; !replaces && File.Exists(name); i++) name = $"{bare} ({i}).csv";
        return name;
    }

    public static string Text(TidyReport report, TidyDecisions decisions, IReadOnlyDictionary<int, string> said, string table, DateTime now)
    {
        var index = report.Index;
        var s = new StringBuilder();
        s.AppendLine(L.T("# Porządki: co jest w tym folderze")).AppendLine();
        s.AppendLine(report.Summary).AppendLine();
        s.AppendLine(L.T("Uwaga: w tym pliku i w tabeli obok są nazwy i ścieżki Twoich prywatnych plików. Przejrzyj je, zanim komuś wyślesz.")).AppendLine();
        s.AppendLine(L.T($"- Folder: {index.Root.Node.FullPath}"));
        s.AppendLine(L.T($"- Data: {now:dd.MM.yyyy HH:mm}"));
        s.AppendLine(index.Request.Places.Count > 0 ? L.T($"- Porównano z: {string.Join(", ", index.Request.Places)}") : L.T("- Bez porównania z innymi miejscami"));
        s.AppendLine($"- {index.Use.Basis} {index.Use.Why}");
        if (index.Unreadable > 0) s.AppendLine("- " + L.T($"Nie udało się przeczytać plików: {index.Unreadable:N0}. Program traktuje je tak, jakby nie miały kopii."));
        s.AppendLine(L.T($"- Lista wszystkich plików z decyzjami: {table}"));
        for (int i = 0; i < report.Proposals.Count; i++)
        {
            var p = report.Proposals[i];
            s.AppendLine().AppendLine($"## {p.Title}").AppendLine();
            s.AppendLine($"{p.Question}").AppendLine();
            s.AppendLine($"- {L.T($"Plików: {p.Files:N0}")}");
            if (p.Details.Length > 0) s.AppendLine($"- {p.Details}");
            s.AppendLine($"- {L.T($"Na liście „{index.Title(p.Group)}”: {new TidyGroupLine(index, decisions, p.Group).DecidedText}")}");
            if (said.TryGetValue(i, out var words)) s.AppendLine($"- {L.T($"Model: {words}")}");
        }
        return s.ToString();
    }

    /// <summary>Każdy plik w jednym wierszu. Ścieżki zostają takie, jakie są na dysku, żeby dało się z nich skorzystać.</summary>
    static void WriteTable(string path, TidyIndex index, TidyDecisions decisions, CancellationToken ct)
    {
        // Znak BOM: bez niego Excel czyta polskie litery jak inny alfabet.
        using var s = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Row([L.T("Grupa"), L.T("Plik"), L.T("Rozmiar (bajty)"), L.T("Zmieniony"), L.T("Ostatnie użycie"), L.T("Decyzja"), L.T("Taka sama kopia")]);
        foreach (var group in TidyIndex.Order)
        {
            var title = index.Title(group);
            foreach (var f in TidyIndex.Files(index.Root, group))
            {
                ct.ThrowIfCancellationRequested();
                var key = Path.Join(index.Relative(f.Folder.Node), f.File.Name);
                Row([title, f.Path, f.File.Size.ToString(CultureInfo.InvariantCulture), Date(f.File.Modified), index.Use.Of(f.File) is { } used ? Date(used) : "",
                    TidyLine.Describe(decisions.Of(group, key)), index.CopiesOf(f) is [var copy, ..] ? copy : ""]);
            }
        }

        void Row(string[] cells) => s.WriteLine(string.Join(';', cells.Select(Cell)));
        static string Date(DateTime d) => d == default ? "" : d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Komórka dla arkusza: nazwa z „=” na początku nie może stać się działaniem, a średnik i nowy wiersz nową komórką.</summary>
    internal static string Cell(string text)
    {
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r') text = "'" + text;
        return text.AsSpan().ContainsAny(";\"\r\n") ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}
