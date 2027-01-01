using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Rozmowa z „gio mount”: program pyta użytkownika i nie odpowiada sam (decyzja 12). gio zastępuje skrypt.</summary>
public sealed class GioMountTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-gio-").FullName;
    static readonly X509Certificate2 Cert = SelfSigned();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    static string Sha1(X509Certificate2 cert) => string.Join(' ', cert.GetCertHash(HashAlgorithmName.SHA1).Select(b => b.ToString("X2")));
    static string Sha256(X509Certificate2 cert) => string.Join(':', cert.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2")));

    /// <summary>Wyjście jak z prawdziwego gio (gvfs 1.57), treść demona po polsku.</summary>
    static string Message(string fingerprint, string identity = "localhost") =>
        "Weryfikacja tożsamości się nie powiodła\n\n\tCentrum CA podpisywania nie jest znane.\n\nCertificate information:\n" +
        $"\tIdentity: {identity}\n\tVerified by: localhost\n\tExpires: 21.01.2027\n\tFingerprint (SHA1): {fingerprint}\n\nNa pewno kontynuować?";

    static string AskCertificate(string fingerprint) => $$"""
        printf '%s\n' '{{Message(fingerprint)}}' '[1] Tak' '[2] Nie'
        printf 'Choice: '
        read -r a; echo "choice=$a" >> "$log"
        [ "$a" = 1 ] || { echo 'gio: Nieakceptowalny certyfikat TLS' >&2; exit 2; }

        """;

    const string AskPassword = """
        printf 'Wymagane jest uwierzytelnienie\nProszę wprowadzić hasło:\nPassword: '
        read -r p; echo "password=$p" >> "$log"

        """;

    string Log => Path.Combine(_dir, "log");
    string[] LogLines => File.Exists(Log) ? File.ReadAllLines(Log) : [];

    /// <summary>Skrypt udający gio. Plik zapisuje powłoka, żeby równoległy test nie trafił na „Text file busy”.</summary>
    string FakeGio(string body)
    {
        var path = Path.Combine(_dir, "gio");
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true };
        foreach (var a in new[] { "-c", "cat > \"$1\" && chmod 755 \"$1\"", "sh", path }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Write($"#!/bin/sh\nlog='{Log}'\necho \"$* LC_ALL=$LC_ALL LANGUAGE=$LANGUAGE\" >> \"$log\"\n{body}");
        p.StandardInput.Close();
        p.WaitForExit();
        return path;
    }

    Task<GioResult> Run(string body, Func<GioQuestion, Task<int>> ask, string? secret = "tajne", X509Certificate2? pinned = null, int seconds = 30) =>
        GioMount.RunAsync(GioMount.Command("davs://jan@localhost:8443/", FakeGio(body)), secret, pinned, ask, TimeSpan.FromSeconds(seconds));

    static Func<GioQuestion, Task<int>> Answer(int index, List<GioQuestion>? seen = null) => q =>
    {
        seen?.Add(q);
        return Task.FromResult(index);
    };

    [Fact]
    public async Task Question_goes_to_the_user_and_the_answer_to_gio()
    {
        if (OperatingSystem.IsWindows()) return;
        var seen = new List<GioQuestion>();
        var result = await Run(AskCertificate(Sha1(Cert)) + AskPassword, Answer(0, seen), pinned: Cert);

        Assert.Equal(new GioResult(true, false, ""), result);
        Assert.Equal(["mount davs://jan@localhost:8443/ LC_ALL=C.UTF-8 LANGUAGE=C", "choice=1", "password=tajne"], LogLines);
        var q = Assert.Single(seen);
        Assert.Equal(Message(Sha1(Cert)), q.Message);
        Assert.Equal(["Tak", "Nie"], q.Choices);
        Assert.Equal(GioCertificate.Same, q.Certificate);
        Assert.Equal(Sha1(Cert), q.Saved);
    }

    [Fact]
    public async Task Refusal_is_not_an_error()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run(AskCertificate(Sha1(Cert)) + AskPassword, Answer(1), pinned: Cert);

        Assert.False(result.Ok);
        Assert.True(result.Cancelled);
        Assert.Equal("choice=2", LogLines[^1]); // hasło nie poszło
    }

    [Fact]
    public async Task Closed_window_sends_nothing()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run(AskCertificate(Sha1(Cert)) + AskPassword, Answer(-1));

        Assert.True(result.Cancelled);
        Assert.Single(LogLines); // tylko uruchomienie: żadnej odpowiedzi, także pustej
    }

    /// <summary>gvfs bierze koniec danych przy pytaniu o certyfikat za zgodę: gio nie może go dostać.</summary>
    [Fact]
    public async Task Closed_input_is_not_an_answer()
    {
        if (OperatingSystem.IsWindows()) return;
        using var p = Process.Start(GioMount.Command("davs://localhost/", FakeGio(AskCertificate(Sha1(Cert)))))!;
        try
        {
            var text = "";
            var chunk = new char[1024];
            while (!text.EndsWith("Choice: "))
            {
                int n = await p.StandardOutput.ReadAsync(chunk, 0, chunk.Length).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.NotEqual(0, n);
                text += new string(chunk, 0, n);
            }
            p.StandardInput.Close(); // jak zamknięty albo zabity program

            Assert.False(p.WaitForExit(1500));
            Assert.Single(LogLines);
        }
        finally
        {
            p.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public async Task Trusted_certificate_asks_nothing()
    {
        if (OperatingSystem.IsWindows()) return;
        int asked = 0;
        var result = await Run(AskPassword, _ => Task.FromResult(asked++));

        Assert.True(result.Ok);
        Assert.Equal(0, asked);
        Assert.Equal("password=tajne", LogLines[^1]);
    }

    [Fact]
    public async Task Wrong_password_is_sent_once()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run(AskPassword + AskPassword, Answer(0));

        Assert.False(result.Ok);
        Assert.False(result.Cancelled);
        Assert.Equal("Serwer nie przyjął hasła.", result.Error);
        Assert.Single(LogLines, l => l.StartsWith("password="));
    }

    [Theory]
    [InlineData("printf 'User [jan]: '", "tajne", "gio pyta o nazwę użytkownika. Uzupełnij ją w ustawieniach hosta.")]
    [InlineData("printf 'User: '", "tajne", "gio pyta o nazwę użytkownika. Uzupełnij ją w ustawieniach hosta.")]
    [InlineData("printf 'Password: '", null, "gio pyta o hasło, a ten host łączy się bez hasła.")]
    public async Task Questions_without_an_answer_stop_gio(string prompt, string? secret, string error)
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run(prompt + "\nread -r x; echo \"got=$x\" >> \"$log\"\n", Answer(0), secret);

        Assert.Equal(new GioResult(false, false, error), result);
        Assert.Single(LogLines);
    }

    [Fact]
    public async Task Time_for_the_answer_does_not_count()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run(AskCertificate(Sha1(Cert)), async _ =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            return 0;
        }, seconds: 2);

        Assert.True(result.Ok, result.Error);
    }

    [Fact]
    public async Task Silent_gio_is_killed()
    {
        if (OperatingSystem.IsWindows()) return;
        var watch = Stopwatch.StartNew();
        var result = await Run("echo \"pid=$$\" >> \"$log\"\nexec sleep 60\n", Answer(0), seconds: 1);

        Assert.Equal("gio nie odpowiedział w ciągu minuty.", result.Error);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
        var pid = LogLines[^1][4..];
        Assert.False(Directory.Exists("/proc/" + pid) && File.ReadAllText($"/proc/{pid}/cmdline").Contains("sleep"));
    }

    [Fact]
    public async Task Error_from_gio_is_passed_on()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await Run("echo 'gio: Połączenie odrzucone' >&2; exit 2\n", Answer(0));

        Assert.Equal(new GioResult(false, false, "gio: Połączenie odrzucone"), result);
    }

    [Fact]
    public async Task Missing_gio_has_a_hint()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await GioMount.RunAsync(GioMount.Command("davs://localhost/", Path.Combine(_dir, "nie-ma")), null, null,
            Answer(0), TimeSpan.FromSeconds(10));

        Assert.StartsWith("Nie można uruchomić gio (pakiet gvfs).", result.Error);
    }

    [Fact]
    public void Question_is_complete_only_at_the_prompt()
    {
        var full = Message("AA") + "\n[1] Tak\n[2] Nie\nChoice: ";
        var parsed = GioMount.ParseQuestion(full);
        Assert.NotNull(parsed);
        Assert.Equal(Message("AA"), parsed.Value.Message);
        Assert.Equal(["Tak", "Nie"], parsed.Value.Choices);
        for (int length = 0; length < full.Length - 1; length++)
            Assert.Null(GioMount.ParseQuestion(full[..length]));
        // wiersz wyglądający na odpowiedź w treści nie dokłada przycisków
        var odd = GioMount.ParseQuestion("Uwaga:\n[1] w treści\n[1] Tak\n[2] Nie\nChoice: ");
        Assert.Equal(["Tak", "Nie"], odd!.Value.Choices);
        Assert.Equal("Uwaga:\n[1] w treści", odd.Value.Message);
    }

    [Fact]
    public void Fingerprint_is_compared_with_the_saved_certificate()
    {
        using var other = SelfSigned();
        Assert.Equal(GioCertificate.Same, GioMount.Compare(Message(Sha1(Cert)), Cert));
        Assert.Equal(GioCertificate.Same, GioMount.Compare(Message(Sha256(Cert)), Cert));
        Assert.Equal(GioCertificate.Same, GioMount.Compare(Message(Sha1(Cert).Replace(' ', ':').ToLowerInvariant()), Cert));
        Assert.Equal(GioCertificate.Different, GioMount.Compare(Message(Sha1(other)), Cert));
        Assert.Equal(GioCertificate.NoFingerprint, GioMount.Compare("Kontynuować?\nExpires: 21.01.2027 12:00:00", Cert));
        Assert.Equal(GioCertificate.NotPinned, GioMount.Compare(Message(Sha1(Cert)), null));
        // nazwa z certyfikatu serwera udaje wiersz z zapamiętanym odciskiem
        Assert.Equal(Sha1(Cert), GioMount.FingerprintIn(Message(Sha1(Cert))));
        Assert.Null(GioMount.FingerprintIn("Kontynuować?\nExpires: 21.01.2027 12:00:00"));
        var spoofed = Message(Sha1(other), "x\n\tFingerprint (SHA1): " + Sha1(Cert));
        Assert.Equal([Sha1(Cert), Sha1(other)], GioMount.FingerprintIn(spoofed)!.Split('\n').Order(StringComparer.Ordinal).OrderBy(f => f != Sha1(Cert))); // podrobiony wiersz widać obok prawdziwego
        Assert.Equal(GioCertificate.Different, GioMount.Compare(spoofed, Cert));
    }
}
