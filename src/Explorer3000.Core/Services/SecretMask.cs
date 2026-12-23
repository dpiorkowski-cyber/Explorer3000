using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>
/// Hasła i tokeny w tekście zamienione na gwiazdki. Przechodzi przez to każdy wpis dziennika błędów, zanim trafi na dysk,
/// i każde zgłoszenie błędu. Dwa sposoby naraz: hasła, których program użył w tej sesji (<see cref="Remember"/>), znikają
/// wszędzie, gdzie wystąpią, a pozostałe rozpoznaje po otoczeniu (<c>hasło=…</c>, <c>ssh://jan:…@nas</c>) i kształcie.
/// </summary>
public static partial class SecretMask
{
    public const string Hidden = "***";

    /// <summary>Krótsze zdarzają się w zwykłych słowach: gwiazdki zniszczyłyby tekst i pokazały, co ukrywają.</summary>
    const int MinLength = 4;

    static readonly HashSet<string> Known = new(StringComparer.Ordinal);

    /// <summary>
    /// Zapamiętuje hasło (tylko w pamięci), żeby nie trafiło do dziennika, i oddaje je bez zmian. Magazyny haseł wołają to
    /// przy odczycie i zapisie, okna przy wpisaniu. Hasła głównego tu nie ma: nie dostaje go żadna biblioteka ani program.
    /// </summary>
    public static string Remember(string secret)
    {
        if (secret is { Length: >= MinLength })
            lock (Known) Known.Add(secret);
        return secret;
    }

    /// <summary>Zablokowana baza hostów nie zostawia jawnych haseł w pamięci, więc ta lista też nie.</summary>
    public static void Forget()
    {
        lock (Known) Known.Clear();
    }

    public static string Apply(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string[] known;
        lock (Known) known = Known.Count == 0 ? [] : Known.OrderByDescending(s => s.Length).ToArray(); // dłuższe najpierw: jedno może być częścią drugiego
        foreach (var s in known) text = text.Replace(s, Hidden, StringComparison.Ordinal);

        text = PrivateKey().Replace(text, Hidden);
        text = UrlPassword().Replace(text, "$1" + Hidden + "@");
        text = Header().Replace(text, "$1" + Hidden);
        text = Scheme().Replace(text, "$1 " + Hidden);
        text = Option().Replace(text, "$1" + Hidden);
        text = KeyValue().Replace(text, "$1" + Hidden);
        text = Shape().Replace(text, Hidden);
        return ShareAddress().Replace(text, Hidden);
    }

    const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----.*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|\z)", Flags | RegexOptions.Singleline)]
    private static partial Regex PrivateKey();

    /// <summary>„sftp://jan:hasło@nas” (hasło może mieć w sobie / i @, więc do ostatniej małpy w słowie).</summary>
    [GeneratedRegex(@"([a-z][a-z0-9+.\-]*://[^\s:/@]*:)\S*@", Flags)]
    private static partial Regex UrlPassword();

    [GeneratedRegex(@"\b((?:Proxy-)?Authorization\s*[:=]\s*|(?:Set-)?Cookie\s*[:=]\s*|X-[a-z\-]*(?:Key|Token)\s*[:=]\s*)[^\r\n]+", Flags)]
    private static partial Regex Header();

    /// <summary>„Bearer abc123”, „Basic amFuOg==”; samo „Basic authentication” zostaje.</summary>
    [GeneratedRegex(@"\b(Bearer|Basic|Digest)\s+(?=\S*[\d=])[a-z0-9+/=._~\-]{6,}", Flags)]
    private static partial Regex Scheme();

    /// <summary>Opcje programów: „--password X”, „/p:X” (FreeRDP), „sshpass -p X”.</summary>
    [GeneratedRegex(@"((?<!\S)--?(?:password|passwd|passphrase|pass|pwd|token|secret|api-?key|auth-?key)[\w\-]*[\s=]+|(?<!\S)/(?:p|gp|pass|password):|\bsshpass\s+-p\s*)(?:""[^""\r\n]*""|'[^'\r\n]*'|\S+)", Flags)]
    private static partial Regex Option();

    /// <summary>„password=X”, „"token": "X"”, „hasło: X”.</summary>
    [GeneratedRegex(@"((?:password|passwd|passphrase|passwort|pwd|hasł[oaeu]|haslo|secret|sekret|token|api[_\-]?key|access[_\-]?key|private[_\-]?key|auth[_\-]?key|credentials?|session[_\-]?id|signature)[\w\-]*[""']?\s*[=:]\s*)(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\s""',;&]+)", Flags)] // i18n: bez tłumaczenia
    private static partial Regex KeyValue();

    /// <summary>Tokeny i klucze, które widać po początku: GitHub, GitLab, Slack, AWS, Google, Tailscale, age, JWT.</summary>
    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{16,}|github_pat_\w{16,}|glpat-[\w\-]{16,}|xox[abeprs]-[\w\-]{10,}|sk-[\w\-]{16,}|AKIA[0-9A-Z]{12,}|ya29\.[\w\-]{10,}|AIza[\w\-]{20,}|tskey-[\w\-]{8,}|AGE-SECRET-KEY-1[0-9A-Z]{20,}|eyJ[\w\-]{8,}\.[\w\-]{8,}(?:\.[\w\-]*)?)", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    /// <summary>Jednorazowy link udostępnienia (https://adres/l/SEKRET): kto go ma, ten pobierze pliki.</summary>
    [GeneratedRegex(@"(?<=/l/)[\w\-]{12,}", Flags)]
    private static partial Regex ShareAddress();
}
