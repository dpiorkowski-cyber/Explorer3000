using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Porównanie certyfikatu, o który pyta gio, z tym, któremu zaufano w programie.</summary>
public enum GioCertificate
{
    /// <summary>Program nie ma zapamiętanego certyfikatu tego serwera (przeszedł jako zaufany przez system).</summary>
    NotPinned,
    /// <summary>gio nie podał odcisku.</summary>
    NoFingerprint,
    Same,
    Different,
}

/// <summary>Pytanie „gio mount”.</summary>
/// <param name="Message">Treść od gio, bez zmian.</param>
/// <param name="Choices">Odpowiedzi od gio, w jego kolejności.</param>
/// <param name="Saved">Odcisk SHA1 certyfikatu zapamiętanego w programie (zapis jak w gio) albo null.</param>
public sealed record GioQuestion(string Message, IReadOnlyList<string> Choices, GioCertificate Certificate, string? Saved)
{
    /// <summary>Odcisk z treści pytania, do porównania z tym na serwerze; null = gio go nie podał.</summary>
    public string? Fingerprint => GioMount.FingerprintIn(Message);
}

/// <param name="Cancelled">Użytkownik się nie zgodził albo zamknął pytanie - to nie błąd.</param>
public sealed record GioResult(bool Ok, bool Cancelled, string Error);

/// <summary>
/// Rozmowa z „gio mount” (podłączanie dysku na Linuksie): pytania o certyfikat trafiają do użytkownika, hasło idzie
/// na prośbę gio. gvfs traktuje koniec danych przy pytaniu o certyfikat jak „tak”, dlatego wejście gio nigdy nie jest
/// zamykane: gio trzyma też własny koniec potoku do zapisu (nie dostanie końca danych nawet, gdy program zniknie),
/// a przerwanie to zabicie procesu.
/// </summary>
public static partial class GioMount
{
    // „exec 3>” na własne wejście: dopóki gio żyje, potok ma piszącego. „timeout” sprząta po programie zamkniętym
    // w trakcie pytania.
    internal const string Script = "exec 3>/proc/self/fd/0 && exec timeout 900 \"$1\" mount \"$2\"";

    public static Task<GioResult> RunAsync(string uri, string? secret, X509Certificate2? pinned, Func<GioQuestion, Task<int>> ask) =>
        RunAsync(Command(uri), secret, pinned, ask, TimeSpan.FromSeconds(60));

    internal static ProcessStartInfo Command(string uri, string gio = "gio")
    {
        var psi = new ProcessStartInfo("/bin/sh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-c", Script, "sh", gio, uri }) psi.ArgumentList.Add(a);
        // „Choice:” i „Password:” po angielsku; treść pytań układa demon gvfs w języku systemu.
        psi.Environment["LC_ALL"] = "C.UTF-8";
        psi.Environment["LANGUAGE"] = "C";
        return psi;
    }

    /// <param name="ask">Pytanie dla użytkownika; wynik to numer odpowiedzi od 0, -1 = zamknięte okno.</param>
    /// <param name="limit">Czas dla gio; czas na odpowiedź użytkownika się nie liczy.</param>
    internal static async Task<GioResult> RunAsync(ProcessStartInfo psi, string? secret, X509Certificate2? pinned,
        Func<GioQuestion, Task<int>> ask, TimeSpan limit)
    {
        Process? process = null;
        try
        {
            process = Process.Start(psi)!;
            var error = process.StandardError.ReadToEndAsync();
            var buffer = new StringBuilder();
            var chunk = new char[4096];
            var left = limit;
            bool secretSent = false, refused = false;
            var slow = L.T("gio nie odpowiedział w ciągu minuty.");

            while (true)
            {
                var read = process.StandardOutput.ReadAsync(chunk, 0, chunk.Length);
                var start = Stopwatch.GetTimestamp();
                if (await Task.WhenAny(read, Task.Delay(left > TimeSpan.Zero ? left : TimeSpan.Zero)).ConfigureAwait(false) != read)
                    return Failed(slow);
                left -= Stopwatch.GetElapsedTime(start);
                int count = await read.ConfigureAwait(false);
                if (count == 0) break;
                buffer.Append(chunk, 0, count);
                var text = buffer.ToString();

                if (ParseQuestion(text) is { } q)
                {
                    buffer.Clear();
                    var question = new GioQuestion(q.Message, q.Choices, Compare(q.Message, pinned),
                        pinned == null ? null : Spaced(pinned.GetCertHash(HashAlgorithmName.SHA1)));
                    int answer = await ask(question).ConfigureAwait(false);
                    if (answer < 0 || answer >= q.Choices.Count) return new(false, true, "");
                    if (process.HasExited) return Failed(L.T("Minął czas na odpowiedź. Podłącz dysk jeszcze raz."));
                    refused = q.Choices.Count > 1 && answer == q.Choices.Count - 1;
                    process.StandardInput.WriteLine((answer + 1).ToString());
                }
                else if (PasswordPrompt().IsMatch(text))
                {
                    buffer.Clear();
                    if (secret == null) return Failed(L.T("gio pyta o hasło, a ten host łączy się bez hasła."));
                    if (secretSent) return Failed(L.T("Serwer nie przyjął hasła."));
                    process.StandardInput.WriteLine(secret);
                    secretSent = true;
                }
                else if (NamePrompt().IsMatch(text))
                    return Failed(L.T("gio pyta o nazwę użytkownika. Uzupełnij ją w ustawieniach hosta."));
            }

            if (!process.WaitForExit(left > TimeSpan.FromSeconds(5) ? left : TimeSpan.FromSeconds(5))) return Failed(slow);
            var stderr = await error.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            if (process.ExitCode == 0 || stderr.Contains("already mounted", StringComparison.OrdinalIgnoreCase)) return new(true, false, "");
            if (refused) return new(false, true, "");
            // 126 / 127: powłoka albo „timeout” nie znalazły gio.
            return process.ExitCode is 126 or 127
                ? Failed(L.T($"Nie można uruchomić gio (pakiet gvfs).\n{stderr.Trim()}"))
                : Failed(stderr);
        }
        catch (Exception ex)
        {
            return Failed(L.T($"Nie można uruchomić gio (pakiet gvfs).\n{ex.Message}"));
        }
        finally
        {
            // Najpierw zabicie, potem Dispose (zamyka wejście).
            if (process != null)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
                catch { }
                process.Dispose();
            }
        }

        static GioResult Failed(string error) => new(false, false, error.Trim());
    }

    /// <summary>Pytanie z wyborem odpowiedzi (treść, „[1] …”, „Choice:”) albo null, gdy to jeszcze nie ono.</summary>
    internal static (string Message, IReadOnlyList<string> Choices)? ParseQuestion(string text)
    {
        var lines = text.TrimEnd(' ').Split('\n');
        if (lines[^1] != "Choice:") return null;
        var choices = new List<string>();
        int i = lines.Length - 2;
        for (; i >= 0 && ChoiceLine().Match(lines[i]) is { Success: true } m; i--)
        {
            choices.Insert(0, m.Groups[2].Value);
            if (m.Groups[1].Value != "1") continue;
            i--;
            break;
        }
        if (choices.Count == 0) return null;
        return (string.Join('\n', lines.Take(i + 1)).Trim('\n', ' '), choices);
    }

    /// <summary>
    /// Odcisk z treści pytania (SHA1 albo SHA256) kontra zapamiętany certyfikat. Zgodność tylko wtedy, gdy zgadzają się
    /// wszystkie odciski w treści: nazwę w certyfikacie ustala serwer i może udawać w niej wiersz z odciskiem.
    /// </summary>
    internal static GioCertificate Compare(string message, X509Certificate2? pinned)
    {
        if (pinned == null) return GioCertificate.NotPinned;
        var found = HexFingerprint().Matches(message)
            .Select(m => Convert.FromHexString(m.Value.Replace(" ", "").Replace(":", ""))).ToList();
        if (found.Count == 0) return GioCertificate.NoFingerprint;
        bool same = found.All(f => f.Length is 20 or 32 &&
            f.AsSpan().SequenceEqual(pinned.GetCertHash(f.Length == 20 ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256)));
        return same ? GioCertificate.Same : GioCertificate.Different;
    }

    internal static string? FingerprintIn(string message) =>
        string.Join("\n", HexFingerprint().Matches(message).Select(m => m.Value)) is { Length: > 0 } found ? found : null;

    static string Spaced(byte[] hash) => string.Join(' ', hash.Select(b => b.ToString("X2")));

    /// <summary>Folder dysku w /run/user/…/gvfs albo null (niepodłączony, brak gvfsd-fuse).</summary>
    public static string? LocalPath(string uri, string gio = "gio")
    {
        // Urwana ścieżka mogłaby wskazać inny, istniejący folder (np. nadrzędny).
        if (Info(uri, gio) is not { Complete: true } info) return null;
        var path = info.Output.Split('\n')
            .Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("local path:", StringComparison.Ordinal))
            ?["local path:".Length..].Trim();
        return !string.IsNullOrEmpty(path) && Directory.Exists(path) ? path : null;
    }

    /// <summary>Czy adres jest już podłączony („gio info” działa tylko dla podłączonych).</summary>
    public static bool IsMounted(string uri, string gio = "gio") => Info(uri, gio)?.ExitCode == 0;

    static CapturedProcess? Info(string uri, string gio) =>
        ProcessCapture.Run(gio, ["info", uri], TimeSpan.FromSeconds(15),
            new Dictionary<string, string> { ["LC_ALL"] = "C.UTF-8", ["LANGUAGE"] = "C" });

    [GeneratedRegex(@"^\[(\d+)\] (.*)$")]
    private static partial Regex ChoiceLine();

    [GeneratedRegex(@"(^|\n)Password: ?$")]
    private static partial Regex PasswordPrompt();

    [GeneratedRegex(@"(^|\n)(User|Domain)( \[[^\]\n]*\])?: ?$")]
    private static partial Regex NamePrompt();

    [GeneratedRegex(@"(?<![0-9A-Fa-f:])(?:[0-9A-Fa-f]{2}[ :]){19,31}[0-9A-Fa-f]{2}(?![0-9A-Fa-f])")]
    private static partial Regex HexFingerprint();
}
