using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Raport z uruchomienia zadania w Markdownie: podsumowanie, pary folderów i dziennik z godzinami
/// (jak „Dziennik” w FreeFileSync). Ten sam tekst trafia do okna raportu i do logu zadania (<c>&lt;id&gt;.md</c>).
/// </summary>
public static class SyncReport
{
    /// <summary>Ile wpisów dziennika z jednego uruchomienia trafia do logu (okno raportu pokazuje więcej).</summary>
    public const int LogEntriesInFile = 1000;
    public const int LogEntriesOnScreen = 20000;

    /// <summary>
    /// Kod wyniku zapisywany w historii (<see cref="SyncHistoryEntry.Status"/>): „OK”, „błędy”, „przerwano” albo
    /// „wstrzymano” (zabezpieczenie: pusta strona, tożsamość celu, limit usuwania - ma pierwszeństwo przed błędami).
    /// Zawsze po polsku, niezależnie od języka interfejsu - do wyświetlenia służy <see cref="StatusLabel"/>.
    /// </summary>
    public static string StatusWord(SyncResult r) => r.Cancelled ? "przerwano" : r.SafetyBlocks > 0 ? Held : r.Ok ? "OK" : "błędy"; // i18n: bez tłumaczenia

    /// <summary>Kod wyniku „wstrzymano (zabezpieczenie)”.</summary>
    public const string Held = "wstrzymano"; // i18n: bez tłumaczenia (kod w historii)

    /// <summary>Kod wyniku (<see cref="StatusWord"/>) w języku interfejsu.</summary>
    public static string StatusLabel(string status) => status switch
    {
        "OK" => "OK",
        "przerwano" => L.T("przerwano"),
        Held => L.T("wstrzymano (zabezpieczenie)"),
        _ => L.T("błędy"),
    };

    public static string Markdown(SyncJob job, SyncResult r, bool scheduled, int maxEntries = LogEntriesOnScreen)
    {
        var sb = new StringBuilder();
        sb.Append("## ").Append(r.Started.ToString("yyyy-MM-dd HH:mm:ss")).Append(" · ").Append(Escape(job.Name))
          .Append(": ").AppendLine(StatusLabel(StatusWord(r)));
        sb.AppendLine();
        sb.AppendLine(L.T($"Tryb: {(job.IsFolders ? SyncRunner.ModeName(job.Mode) : SyncBackups.KindName(job.Kind))} · {(scheduled ? L.T("z harmonogramu") : L.T("uruchomione ręcznie"))} · {Duration(r.Duration)}"));
        sb.AppendLine();

        sb.AppendLine(L.T("| Podsumowanie | |"));
        sb.AppendLine("|---|---:|");
        sb.AppendLine(L.T($"| Wynik | {(r.Cancelled ? L.T("przerwano") : r.SafetyBlocks > 0 ? L.T("wstrzymano (zabezpieczenie)") : r.Ok ? L.T("bez błędów") : L.T("zakończono z błędami"))} |"));
        if (r.Copied > 0) sb.AppendLine(L.T($"| Skopiowano | {r.Copied} |"));
        if (r.Overwritten > 0) sb.AppendLine(L.T($"| Zaktualizowano | {r.Overwritten} |"));
        if (r.Deleted > 0) sb.AppendLine(L.T($"| Usunięto (do kosza) | {r.Deleted} |"));
        if (r.CreatedDirs > 0) sb.AppendLine(L.T($"| Utworzono folderów | {r.CreatedDirs} |"));
        if (r.Copied + r.Overwritten + r.Deleted + r.CreatedDirs == 0 && r.Ok) sb.AppendLine(L.T("| Zmiany | brak |"));
        if (r.Bytes > 0) sb.AppendLine(L.T($"| Przesłano | {Fmt.Size(r.Bytes)} |"));
        if (r.Conflicts > 0) sb.AppendLine(L.T($"| Pominięte konflikty | {r.Conflicts} |"));
        if (r.Errors.Count > 0) sb.AppendLine(L.T($"| Błędy | {r.Errors.Count} |"));
        sb.AppendLine(L.T($"| Czas trwania | {Duration(r.Duration)} |"));
        sb.AppendLine();

        if (job.IsFolders)
        {
            sb.AppendLine(L.T("**Pary folderów**"));
            sb.AppendLine();
            foreach (var p in job.Pairs)
                sb.AppendLine($"- {Code(p.Left)} {SyncRunner.PairArrow(job.Mode)} {Code(p.Right)}");
        }
        else
        {
            sb.AppendLine($"**{SyncBackups.KindName(job.Kind)}**");
            sb.AppendLine();
            sb.AppendLine($"- {Escape(SyncBackups.Describe(job))}");
        }
        sb.AppendLine();

        // Dziennik albo (gdy wynik nie ma dziennika, np. błąd analizy) same błędy.
        var log = r.Log.Count > 0 ? r.Log : r.Errors.Select(e => new SyncLogItem(r.Started, L.T("Błąd"), "", 0, e)).ToList();
        sb.AppendLine(L.T("### Dziennik")); // ten sam tekst co JournalHeading
        sb.AppendLine();
        if (log.Count == 0)
            sb.AppendLine(r.Ok && r.Conflicts == 0 ? L.T("Nic nie zrobiono - foldery były zsynchronizowane.") : L.T("Nic nie zrobiono."));
        // Błędy najpierw, żeby nie zginęły w długiej liście.
        foreach (var e in log.Where(e => e.Error != null).Concat(log.Where(e => e.Error == null)).Take(maxEntries))
            sb.AppendLine(Entry(e));
        if (log.Count > maxEntries) sb.AppendLine(L.T($"- … i {log.Count - maxEntries} więcej"));
        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>Nagłówek dziennika (kluczem tłumaczenia jest polski tekst). Plik zapisany w jednym języku czyta się też w drugim.</summary>
    public const string JournalHeading = "### Dziennik"; // i18n: bez tłumaczenia (zapis: L.T w Markdown)
    const string LegacyHeading = "## Wcześniejszy log (sprzed wersji 1.1)"; // i18n: bez tłumaczenia (zapis: L.T w LegacySection)

    // Te same nagłówki po angielsku (jak w Localization/en/synchronizacja.json). Raporty i logi mogły powstać
    // w każdym z języków, więc rozpoznawane są oba, niezależnie od bieżącego. Nie przez L.EnglishDictionary:
    // jego odczyt w polskiej wersji włącza tłumaczenia (L._en).
    const string JournalHeadingEn = "### Event log";
    const string LegacyHeadingEn = "## Earlier log (before version 1.1)";
    static readonly string[] JournalHeadings = { JournalHeading, JournalHeadingEn };
    static readonly string[] LegacyHeadings = { LegacyHeading, LegacyHeadingEn };

    /// <summary>
    /// Raport albo log bez dzienników zdarzeń (i bez starego logu tekstowego): nagłówki uruchomień, podsumowania
    /// i pary. Okno programu pokazuje tylko to, bo dziennik bywa długi na dziesiątki tysięcy wierszy.
    /// <paramref name="removed"/> to liczba pominiętych wpisów dziennika.
    /// </summary>
    public static string WithoutJournal(string markdown, out int removed)
    {
        removed = 0;
        var sb = new StringBuilder(Math.Min(markdown.Length, 64 * 1024));
        bool skip = false;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (JournalHeadings.Contains(line) || LegacyHeadings.Any(h => line.StartsWith(h, StringComparison.Ordinal)) ||
                line == L.T("### Dziennik") || line == L.T("## Wcześniejszy log (sprzed wersji 1.1)"))
                skip = true;
            else if (skip && line.StartsWith("## ", StringComparison.Ordinal)) skip = false;
            if (skip)
            {
                if (line.StartsWith("- ", StringComparison.Ordinal)) removed++;
                continue;
            }
            sb.Append(line).Append('\n');
        }
        return sb.ToString().TrimEnd() + "\n";
    }

    /// <summary>Zdanie pod podsumowaniem w oknie raportu: gdzie jest dziennik, którego okno nie pokazuje.</summary>
    public static string JournalNote(int removed) => removed > 0
        ? L.T($"Pełny raport z dziennikiem zdarzeń ({removed:N0} {SyncPreview.Pl(removed, "wpis", "wpisy", "wpisów")}) jest dostępny w pliku raportu: przyciski „Otwórz w Markdown” i „Pokaż plik raportu” poniżej.")
        : L.T("Pełny raport z dziennikiem zdarzeń jest dostępny w pliku raportu: przyciski „Otwórz w Markdown” i „Pokaż plik raportu” poniżej.");

    static string Entry(SyncLogItem e)
    {
        var sb = new StringBuilder("- ");
        sb.Append(e.Time.ToString("HH:mm:ss")).Append(' ');
        if (e.Error != null) sb.Append(L.T("**Błąd:** "));
        sb.Append(e.Action);
        if (e.Path.Length > 0) sb.Append(' ').Append(Code(e.Path));
        if (e.Bytes > 0) sb.Append(" (").Append(Fmt.Size(e.Bytes)).Append(')');
        if (e.Error != null) sb.Append(" - ").Append(Escape(e.Error));
        return sb.ToString();
    }

    public static string Duration(TimeSpan d) =>
        d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.TotalSeconds >= 10 ? d.ToString(@"m\:ss") + " min" : $"{d.TotalSeconds:0.#} s"; // i18n: bez tłumaczenia (jednostki jak po angielsku)

    /// <summary>Ścieżka jako kod (nie psuje jej ani <c>*</c>, ani <c>_</c>, ani <c>|</c>).</summary>
    public static string Code(string text) =>
        text.Contains('`') ? "`` " + text + " ``" : "`" + text + "`";

    /// <summary>Zwykły tekst bez znaków, które Markdown wziąłby za formatowanie.</summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\\' or '*' or '_' or '`' or '|' or '[' or ']' or '#' or '<' or '>') sb.Append('\\');
            sb.Append(c is '\r' or '\n' ? ' ' : c);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ log zadania


    /// <summary>
    /// Nowy log: nagłówek, najnowsze uruchomienie na górze, potem wcześniejsze. Przycinany od końca
    /// (całymi uruchomieniami) do <paramref name="maxChars"/>.
    /// </summary>
    public static string PrependRun(SyncJob job, string? existing, string run, int maxChars = 1_000_000)
    {
        var header = L.T($"# Log synchronizacji: {Escape(job.Name)}") + "\n\n" + L.T("Najnowsze uruchomienie na górze.") + "\n\n";
        var older = "";
        if (!string.IsNullOrEmpty(existing))
        {
            int first = existing.StartsWith("## ") ? 0 : existing.IndexOf("\n## ", StringComparison.Ordinal);
            older = first < 0 ? "" : existing[(first == 0 ? 0 : first + 1)..];
        }
        var text = header + run.TrimEnd() + "\n\n" + older;
        if (text.Length > maxChars)
        {
            int cut = text.LastIndexOf("\n## ", maxChars, StringComparison.Ordinal);
            text = cut > header.Length ? text[..(cut + 1)] : text[..maxChars];
        }
        return text.TrimEnd() + "\n";
    }

    /// <summary>Stary log tekstowy (przed 1.1) jako ostatnia sekcja nowego logu.</summary>
    public static string LegacySection(string legacy) =>
        L.T("## Wcześniejszy log (sprzed wersji 1.1)") + "\n\n```\n" + legacy.Replace("```", "'''").TrimEnd() + "\n```\n";
}
