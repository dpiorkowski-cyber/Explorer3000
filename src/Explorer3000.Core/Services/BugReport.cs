using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Gotowe zgłoszenie. <paramref name="Text"/>: całość do podglądu, schowka i pliku. <paramref name="Url"/>: strona nowego
/// zgłoszenia na GitHubie z wypełnionymi polami. <paramref name="Paste"/>: część, która nie zmieściła się w adresie i ma
/// trafić do schowka; null = adres ma wszystko.
/// </summary>
public sealed record BugReport(string Title, string Text, string Url, string? Paste);

/// <summary>
/// „Zgłoś błąd…” bez okna - wspólne dla Linuksa i Windows. Program niczego nie wysyła i nie ma żadnego tokenu: układa tekst
/// (opis, wersja programu i systemu, błędy z <see cref="ErrorLog"/> po <see cref="ReportPrivacy"/>), a zgłoszenie wysyła
/// użytkownik w przeglądarce, na swoim koncie GitHub, w publicznym repozytorium.
/// </summary>
public sealed partial class BugReportSession
{
    const string NewIssue = "https://github.com/" + Updates.Repo + "/issues/new";

    /// <summary>Ile błędów z dziennika dołączyć; 0 = bez dziennika.</summary>
    public static readonly int[] Counts = [1, 5, 20, 0];

    /// <summary>GitHub przyjmuje w treści zgłoszenia 65 536 znaków.</summary>
    const int MaxErrorChars = 40_000, MaxDescriptionChars = 10_000;

    /// <summary>
    /// Najdłuższy adres. Windows otwiera adresy do 2083 znaków, a GitHub do ok. 8 tysięcy - i to samo po zakodowaniu drugi
    /// raz, bo niezalogowanego odsyła na stronę logowania z całym adresem w parametrze.
    /// </summary>
    static readonly int DefaultMaxUrl = OperatingSystem.IsWindows() ? 2000 : 7500;
    const int MaxUrlTwice = 8000;

    readonly ReportPrivacy _privacy;
    readonly IReadOnlyList<ErrorLogEntry> _errors;
    readonly string _system;
    readonly int _maxUrl;

    /// <param name="install">Skąd jest program („pakiet pacman”, „instalator”): od tego zależą ścieżki i aktualizacja.</param>
    public BugReportSession(AppConfig? cfg, HostsStore? hosts, string install)
        : this(ReportPrivacy.Create(cfg, hosts), ErrorLog.Read(200), SystemLines(install), DefaultMaxUrl) { }

    internal BugReportSession(ReportPrivacy privacy, IReadOnlyList<ErrorLogEntry> errors, string system, int maxUrl)
    {
        _privacy = privacy;
        _errors = errors;
        _system = system;
        _maxUrl = maxUrl;
    }

    public int ErrorCount => _errors.Count;

    public static string Intro => L.T("Zgłoszenie trafi na stronę programu na GitHubie i będzie publiczne. Program sam niczego nie wysyła: otworzy tę stronę w przeglądarce, a Ty sprawdzisz tekst i go wyślesz. Potrzebne jest konto GitHub.");

    public static string PreviewLabel => L.T("Dokładnie to trafi do zgłoszenia. Nazwy plików, użytkownika, serwerów i adresy są zamienione na numery, a hasła usunięte:");

    public static string CountText(int count) => count switch
    {
        0 => L.T("bez dziennika"),
        1 => L.T("ostatni błąd"),
        _ => L.T($"ostatnie {count}"),
    };

    public static string FileName(DateTime now) => L.T($"zgloszenie-{now:yyyy-MM-dd}.md");

    /// <summary>Co dalej, po otwarciu przeglądarki.</summary>
    public static string OpenedText(BugReport r) => r.Paste == null
        ? L.T("Zgłoszenie jest otwarte w przeglądarce. Sprawdź je tam i wyślij.")
        : r.Paste == r.Text
        ? L.T("Zgłoszenie było za długie na adres strony i czeka w schowku. Wklej je w przeglądarce (Ctrl+V), sprawdź i wyślij.")
        : L.T("Zgłoszenie jest otwarte w przeglądarce, a dziennik czeka w schowku. Wklej go tam w zaznaczonym miejscu (Ctrl+V), sprawdź i wyślij.");

    public BugReport Render(string description, int errorCount)
    {
        _privacy.Reset();
        description = description.Trim();
        if (description.Length > MaxDescriptionChars) description = description[..MaxDescriptionChars] + "…";
        description = _privacy.Description(description);
        var errors = _errors.Take(errorCount).ToList();
        var log = LogText(errors);
        var title = Title(description, errors);

        var top = $"### {L.T("Co się stało")}\n\n{(description.Length > 0 ? description : L.T("(bez opisu)"))}\n\n### {L.T("Program i system")}\n\n{_system}\n";
        var head = $"\n### {L.T("Błędy z dziennika")}\n\n";
        var text = log.Length == 0 ? top : top + head + log;

        var url = Address(title, text);
        if (Fits(url)) return new BugReport(title, text, url, null);
        if (log.Length > 0)
        {
            url = Address(title, top + head + L.T("(Skasuj ten wiersz i wklej tu dziennik ze schowka: Ctrl+V)") + "\n");
            if (Fits(url)) return new BugReport(title, text, url, log);
        }
        return new BugReport(title, text, Address(title, L.T("(Skasuj ten wiersz i wklej tu zgłoszenie ze schowka: Ctrl+V)") + "\n"), text);
    }

    static string Address(string title, string body) => $"{NewIssue}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";

    bool Fits(string url) => url.Length <= _maxUrl && Uri.EscapeDataString(url).Length <= MaxUrlTwice;

    // =====================================================================
    // Dziennik
    // =====================================================================

    string LogText(List<ErrorLogEntry> errors)
    {
        if (errors.Count == 0) return "";
        var sb = new StringBuilder();
        int skipped = 0;
        // Ten sam błąd kilka razy: raz, z liczbą i datą ostatniego.
        foreach (var same in errors.GroupBy(e => e.Text))
        {
            var e = same.First();
            var text = _privacy.Log(e.Text);
            if (sb.Length > 0 && sb.Length + text.Length > MaxErrorChars)
            {
                skipped += same.Count();
                continue;
            }
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(e.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(" (").Append(e.Version).Append(')');
            if (e.Where.Length > 0) sb.Append(", ").Append(_privacy.Log(e.Where));
            if (same.Count() is > 1 and var n) sb.Append(", ").Append(L.T($"razem {n}x"));
            sb.Append('\n').Append(text).Append('\n');
        }
        if (skipped > 0) sb.Append('\n').Append(L.T($"(pominięte, bo za długie: {skipped})")).Append('\n');
        var fence = new string('`', Math.Max(3, DiskReportNames.LongestRun(sb.ToString()) + 1));
        return $"{fence}text\n{sb}{fence}\n";
    }

    [GeneratedRegex(@"^\s+at (Explorer3000\.[^\s(]+)\(", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex OwnFrame();

    [GeneratedRegex(@"\w[^.]*\.\.?[^.]+$", RegexOptions.CultureInvariant)]
    private static partial Regex TypeAndMethod();

    [GeneratedRegex(@"<(\w+)>\w__\w+|<>c\w*\.|\.MoveNext$", RegexOptions.CultureInvariant)]
    private static partial Regex CompilerNames();

    /// <summary>Pierwsze zdanie opisu, a bez opisu rodzaj ostatniego błędu i miejsce w kodzie programu.</summary>
    static string Title(string description, List<ErrorLogEntry> errors)
    {
        var line = description.Split('\n')[0].Trim();
        if (line.Length > 0)
        {
            if (line.Length <= 80) return line;
            int cut = line.LastIndexOf(' ', 78);
            return line[..(cut > 40 ? cut : 78)].TrimEnd() + "…";
        }
        if (errors.Count == 0) return L.T("Zgłoszenie z programu");
        var text = errors[0].Text;
        var type = text.Split(':', ' ', '\n')[0];
        type = type[(type.LastIndexOf('.') + 1)..];
        var frame = OwnFrame().Match(text);
        return frame.Success ? $"{type}: {TypeAndMethod().Match(CompilerNames().Replace(frame.Groups[1].Value, "$1")).Value}" : type;
    }

    // =====================================================================
    // Program i system
    // =====================================================================

    static string SystemLines(string install)
    {
        var os = RuntimeInformation.OSDescription.Trim();
        if (OperatingSystem.IsWindows() && Environment.OSVersion.Version is { Major: 10, Build: >= 22000 } w) os = $"Windows 11 ({w.Build})"; // system przedstawia się jako 10
        else if (OperatingSystem.IsLinux()) os += $", Linux {Environment.OSVersion.Version.ToString(3)}";
        var parts = new List<string> { os };
        foreach (var name in new[] { "XDG_CURRENT_DESKTOP", "XDG_SESSION_TYPE" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 and <= 40 } v && v.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or ' ')) parts.Add(v);
        parts.Add(RuntimeInformation.ProcessArchitecture.ToString());
        parts.Add(RuntimeInformation.FrameworkDescription);
        return $"- Explorer3000 {Updates.CurrentLabel}, {install}, {L.Language}\n- {string.Join(", ", parts)}";
    }
}
