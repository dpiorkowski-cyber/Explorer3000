using System.Text;
using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

/// <summary>Sam, bo dziennik błędów i lista zapamiętanych haseł są wspólne dla całego procesu.</summary>
[CollectionDefinition("ErrorLog", DisableParallelization = true)]
public class ErrorLogCollection { }

/// <summary>Dziennik błędów, usuwanie haseł i prywatnych nazw oraz układanie zgłoszenia („Zgłoś błąd…”).</summary>
[Collection("ErrorLog")]
public sealed class BugReportTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-bledy-").FullName;
    readonly string? _before = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);

    public BugReportTests()
    {
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _dir);
        SecretMask.Forget();
    }

    public void Dispose()
    {
        SecretMask.Forget();
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _before);
        Directory.Delete(_dir, recursive: true);
    }

    static string LogFile => File.Exists(ErrorLog.FilePath) ? File.ReadAllText(ErrorLog.FilePath) : "";

    static Exception Thrown(Exception ex)
    {
        try { throw ex; }
        catch (Exception caught) { return caught; }
    }

    static ReportPrivacy Privacy() => new("/home/jan", "jan", "serwer-nas", ["nas-biuro", "nas", "10.0.0.5", "Drukarka Oli"], ["ola"], ["Kopia zapasowa", "Faktury Kowalski"]);

    static BugReportSession Session(int maxUrl, params ErrorLogEntry[] errors) => new(Privacy(), errors, "- Explorer3000 2.0.0", maxUrl);

    static ErrorLogEntry Entry(string text, int minute = 0) => new(new DateTime(2026, 12, 23, 12, minute, 0), "2.0.0", "", text);

    // =====================================================================
    // Hasła
    // =====================================================================

    [Theory]
    [InlineData("sftp://jan:tajne/h@s!o@nas/dane", "sftp://jan:***@nas/dane")]
    [InlineData("Authorization: Bearer abc.def123", "Authorization: ***")]
    [InlineData("użyto Bearer abc123def", "użyto Bearer ***")]
    [InlineData("Basic authentication failed", "Basic authentication failed")]
    [InlineData("xfreerdp /u:jan /p:Tajne1! /v:nas", "xfreerdp /u:jan /p:*** /v:nas")]
    [InlineData("rclone --password \"dwa słowa\" lsd", "rclone --password *** lsd")]
    [InlineData("{\"token\": \"xyz\", \"a\": 1}", "{\"token\": ***, \"a\": 1}")]
    [InlineData("hasło=Tajne1 dla jan", "hasło=*** dla jan")]
    [InlineData("password: Tajne1", "password: ***")]
    [InlineData("klucz ghp_0123456789abcdefABCD w pliku", "klucz *** w pliku")]
    [InlineData("https://192.168.1.10:8443/l/abcdefghijklmnop", "https://192.168.1.10:8443/l/***")]
    [InlineData("Złe hasło albo login", "Złe hasło albo login")]
    [InlineData("Authentication failed: wrong password", "Authentication failed: wrong password")]
    public void Secrets_are_masked_by_their_surroundings(string text, string expected) => Assert.Equal(expected, SecretMask.Apply(text));

    [Fact]
    public void Private_key_is_masked_as_a_whole()
    {
        var text = SecretMask.Apply("Zły klucz:\n-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNz\naC1rZXk=\n-----END OPENSSH PRIVATE KEY-----\nkoniec");
        Assert.Equal("Zły klucz:\n***\nkoniec", text);
    }

    [Fact]
    public void Used_password_never_reaches_the_file()
    {
        SecretMask.Remember("Zielony Kot 7");
        SecretMask.Remember("Zielony Kot 7 i pies");
        var inner = Thrown(new IOException("serwer: PASS Zielony Kot 7"));
        Assert.NotNull(ErrorLog.Write(Thrown(new InvalidOperationException("curl: Zielony Kot 7 i pies", inner)), "połączenie"));
        Assert.DoesNotContain("Zielony", LogFile);
        Assert.DoesNotContain("pies", LogFile);
        Assert.Contains("curl: ***", LogFile);
        Assert.Contains("PASS ***", LogFile);
        SecretMask.Forget();
        Assert.Equal("Zielony Kot 7", SecretMask.Apply("Zielony Kot 7")); // zablokowana baza: haseł nie ma już w pamięci
    }

    // =====================================================================
    // Dziennik
    // =====================================================================

    [Fact]
    public void Entry_has_type_code_message_stack_and_inner_error()
    {
        ErrorLog.Write(Thrown(new InvalidOperationException("zewnętrzny", Thrown(new UnauthorizedAccessException("wewnętrzny")))), "test");
        var e = Assert.Single(ErrorLog.Read(10));
        Assert.Equal("test", e.Where);
        Assert.StartsWith("System.InvalidOperationException: zewnętrzny\n   at Explorer3000.Core.Tests.BugReportTests.Thrown(", e.Text);
        Assert.Contains("\n ---> System.UnauthorizedAccessException [0x80070005]: wewnętrzny\n   at ", e.Text);
        Assert.Equal(Updates.CurrentLabel, e.Version);
        Assert.InRange(e.Time, DateTime.Now.AddMinutes(-1), DateTime.Now.AddSeconds(1));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ErrorLog.FilePath));
    }

    [Fact]
    public void Same_error_in_a_loop_is_written_once_and_newest_is_first()
    {
        for (int i = 0; i < 50; i++) ErrorLog.Write(new IOException("w kółko"));
        ErrorLog.Write(new IOException("drugi"));
        Assert.Equal(["drugi", "w kółko"], ErrorLog.Read(10).Select(e => e.Text.Split(": ")[1]));
        Assert.Single(ErrorLog.Read(1));
    }

    [Fact]
    public void File_stays_small()
    {
        for (int i = 0; i < 160; i++) ErrorLog.Write(new IOException($"{i} " + new string('x', 30_000)));
        long log = new FileInfo(ErrorLog.FilePath).Length, old = new FileInfo(ErrorLog.FilePath + ".old").Length;
        Assert.InRange(log, 1, 1_100_000);
        Assert.InRange(old, 1, 1_100_000);
        Assert.Contains(": 159 ", ErrorLog.Read(200)[0].Text[..60]);
        Assert.True(ErrorLog.Read(200).Count > log / 21_000); // razem ze starszym plikiem
    }

    [Fact]
    public void Error_shown_in_a_window_is_written_with_its_stack()
    {
        ErrorLog.Watch();
        var ex = Thrown(new IOException("Dysk się skończył 4711"));
        ErrorLog.WriteShown("Folder docelowy nie istnieje"); // zwykła informacja
        Assert.Equal("", LogFile);
        ErrorLog.WriteShown($"Nie udało się skopiować:\n{ex.Message}");
        ErrorLog.WriteShown($"Nie udało się skopiować:\n{ex.Message}");
        var e = Assert.Single(ErrorLog.Read(10));
        Assert.Contains("BugReportTests.Thrown", e.Text);
        GC.KeepAlive(ex);
    }

    [Fact]
    public void Unexpected_error_shown_in_a_window_is_written_once()
    {
        ErrorLog.Watch();
        var ex = Thrown(new InvalidOperationException("Nagły błąd 4712"));
        ErrorLog.Write(ex);
        ErrorLog.Write(new IOException("inny")); // żeby nie zadziałało samo pomijanie powtórek
        ErrorLog.WriteShown($"Nieoczekiwany błąd:\n\n{ex.Message}");
        Assert.Equal(2, ErrorLog.Read(10).Count);
        GC.KeepAlive(ex);
    }

    [Fact]
    public void Log_of_older_versions_is_readable()
    {
        File.WriteAllText(ErrorLog.FilePath, "===== 2026-12-01 10:00:00 (wersja 1.4.0, Unix) =====\nSystem.IO.IOException: stary\n   at A.B()\n\n===== 2026-12-02 10:00:00 (version 1.5.0-experimental.12, Win32NT), okno =====\r\nSystem.Exception: nowszy\r\n\r\n");
        var read = ErrorLog.Read(10);
        Assert.Equal(["System.Exception: nowszy", "System.IO.IOException: stary\n   at A.B()"], read.Select(e => e.Text));
        Assert.Equal(["1.5.0-experimental.12", "1.4.0"], read.Select(e => e.Version));
        Assert.Equal("okno", read[0].Where);
    }

    // =====================================================================
    // Prywatność zgłoszenia
    // =====================================================================

    [Theory]
    [InlineData("Could not find file '/home/jan/Dokumenty tajne/umowa żółta.pdf'.", "Could not find file '~/folder-001/plik-002.pdf'.")]
    [InlineData("Access to the path '/mnt/dysk/Rodzina' is denied.", "Access to the path '/mnt/folder-001/nazwa-002' is denied.")]
    [InlineData("/home/jan/Moje faktury/luty 2026.pdf: Odmowa dostępu", "~/folder-001/plik-002.pdf: Odmowa dostępu")]
    [InlineData(@"Access to the path 'C:\Users\Jan\Desktop\CV.docx' is denied.", @"Access to the path 'C:\Users\folder-001\Desktop\plik-002.docx' is denied.")]
    [InlineData(@"\\nas\rodzina\plan.zip", @"\\[serwer-1]\folder-001\plik-002.zip")]
    [InlineData("No route to host (192.168.1.10:445)", "No route to host ([serwer-1]:445)")]
    [InlineData("Permission denied for jan@nas-biuro", "Permission denied for [użytkownik]@[serwer-1]")]
    [InlineData("connect to smb://ola@nas/filmy failed", "connect to smb://[serwer-1]/filmy failed")]
    [InlineData("Response status code does not indicate success: 404 (Not Found).", "Response status code does not indicate success: 404 (Not Found).")]
    [InlineData("Value cannot be null. (Parameter 'source')", "Value cannot be null. (Parameter 'source')")]
    [InlineData("connect to localhost:22 port 22: Connection refused", "connect to localhost:22 port 22: Connection refused")]
    [InlineData("Unexpected reply from Wiśniewska", "Unexpected reply from […]")]
    [InlineData("Brak pliku Zdrada.txt na dysku", "Brak pliku plik-001.txt na dysku")]
    public void Log_message_keeps_its_meaning_without_private_names(string message, string expected) =>
        Assert.Equal(expected, Privacy().Log(message));

    /// <summary>Komunikaty, w których prywatne są imiona, hosty, nazwy plików i adresy: nic z tej listy nie może zostać.</summary>
    [Fact]
    public void Nothing_private_is_left()
    {
        string[] secret = ["jan", "ola", "kowalski", "faktur", "nas-biuro", "rodzin", "wakacje", "10.0.0.5", "192.168.1", "fe80", "aa:bb", "example.net", "drukarka", "kaszub", "umowa"];
        string[] messages =
        [
            "System.IO.IOException [0x80131620]: The process cannot access the file '/home/jan/Wakacje/Kaszuby 2025/umowa z Kowalskim.odt' because it is being used by another process.",
            "cp: nie można wykonać stat dla 'Wakacje/umowa': Nie ma takiego pliku",
            "rclone: Failed to copy: Faktury/Kowalski/a.pdf: object not found",
            "ssh: connect to host nas-biuro.example.net port 22: Connection timed out",
            "ssh: Could not resolve hostname kowalski-nas: Name or service not known",
            "Host key verification failed for [10.0.0.5]:2222 (fe80::1ff:fe23:4567:890a%eth0) aa:bb:cc:dd:ee:ff",
            "Błąd z „Faktury Kowalski”: udział //nas-biuro/rodzina odrzucił użytkownika ola",
            "mount error: sftp://jan:***@NAS-BIURO/Rodzina%20Kowalski/a?x=ola#umowa",
            @"\\?\C:\Users\Jan Kowalski\OneDrive\Rodzina\umowa.docx",
            "/home/jan", "~/Wakacje", "ola@example.net napisała do jan.kowalski@example.net",
            "gio: file:///home/jan/Wakacje/zdj%C4%99cie.jpg: No such file",
            "Drukarka Oli: brak papieru; Jan's file `umowa` «rodzinny» \"Kowalski, Jan\"",
        ];
        var privacy = Privacy();
        foreach (var m in messages)
        {
            var log = privacy.Log(m);
            Assert.True(!secret.Any(s => log.Contains(s, StringComparison.OrdinalIgnoreCase)), log);
        }
    }

    [Fact]
    public void Stack_frames_stay_but_source_paths_go()
    {
        const string stack = "System.IO.IOException [0x80131620]: Dysk pełny\n"
            + "   at Explorer3000.Services.FileOps.<>c__DisplayClass5_0.<Copy>b__0(String path, CancellationToken token) in /home/jan/dev/Explorer3000/src/FileOps.cs:line 41\n"
            + "   at Explorer3000.Services.Transfer`1.<RunAsync>d__7.MoveNext()\n"
            + "--- End of stack trace from previous location ---\n"
            + " ---> System.Net.Sockets.SocketException [ConnectionRefused]: Connection refused";
        var log = Privacy().Log(stack);
        Assert.Equal(stack.Replace("/home/jan/dev/Explorer3000/src/", ""), log);
    }

    [Fact]
    public void Same_name_gets_the_same_number()
    {
        var p = Privacy();
        Assert.Equal("'~/folder-001/plik-002.pdf' -> '~/folder-001/plik-003.pdf'", p.Log("'/home/jan/Umowy/a.pdf' -> '/home/jan/Umowy/b.pdf'"));
        Assert.Equal("[serwer-2] [serwer-1] [serwer-2]", p.Log("nas nas-biuro NAS"));
        p.Reset();
        Assert.Equal("'/folder-001/plik-002.pdf'", p.Log("'/Inne/c.pdf'"));
    }

    [Fact]
    public void Description_keeps_ordinary_words()
    {
        Assert.Equal("Po kliknięciu „Usuń” na ~/folder-001/plik-002.txt program zniknął. Serwer [serwer-1] działa, pisać na [e-mail], hasło: ***",
            Privacy().Description("Po kliknięciu „Usuń” na /home/jan/Listy/ola.txt program zniknął. Serwer nas działa, pisać na jan@example.net, hasło: Tajne1"));
    }

    // =====================================================================
    // Zgłoszenie
    // =====================================================================

    static (string Title, string Body) Query(string url)
    {
        Assert.StartsWith("https://github.com/" + Updates.Repo + "/issues/new?title=", url);
        var parts = url[(url.IndexOf('?') + 1)..].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal(["title", "body"], parts.Keys);
        return (parts["title"], parts["body"]);
    }

    [Fact]
    public void Short_report_fits_in_the_address()
    {
        var r = Session(7500, Entry("System.IO.IOException [0x80131620]: Dysk pełny\n   at Explorer3000.Services.FileOps.Copy()")).Render("Kopiowanie & zapis 100% #1\nDruga linia", 5);
        Assert.Null(r.Paste);
        var (title, body) = Query(r.Url);
        Assert.Equal("Kopiowanie & zapis 100% #1", title);
        Assert.Equal(r.Text, body);
        Assert.Contains("Druga linia", body);
        Assert.Contains("```text\n2026-12-23 12:00:00 (2.0.0)\nSystem.IO.IOException [0x80131620]: Dysk pełny\n   at Explorer3000.Services.FileOps.Copy()\n```", body);
    }

    [Theory]
    [InlineData(2000)] // Windows
    [InlineData(7500)] // Linux
    public void Long_log_goes_to_the_clipboard(int maxUrl)
    {
        var frames = string.Concat(Enumerable.Range(0, 200).Select(i => $"\n   at Explorer3000.Services.FileOps.Copy{i}(String path)"));
        var r = Session(maxUrl, Entry("System.IO.IOException: Dysk pełny" + frames)).Render("Krótki opis, żółta łódź", 1);
        Assert.InRange(r.Url.Length, 1, maxUrl);
        Assert.InRange(Uri.EscapeDataString(r.Url).Length, 1, 8000);
        Assert.NotNull(r.Paste);
        Assert.Contains("Copy199", r.Paste);
        Assert.Contains("Copy199", r.Text);
        var body = Query(r.Url).Body;
        Assert.Contains("Krótki opis, żółta łódź", body);
        Assert.DoesNotContain("Copy1", body);
        Assert.Contains("Ctrl+V", body);
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(7500)]
    public void Long_description_goes_to_the_clipboard_as_a_whole(int maxUrl)
    {
        var r = Session(maxUrl, Entry("System.Exception: x")).Render(string.Concat(Enumerable.Repeat("żółta łódź ", 800)), 1);
        Assert.InRange(r.Url.Length, 1, maxUrl);
        Assert.InRange(Uri.EscapeDataString(r.Url).Length, 1, 8000);
        Assert.Equal(r.Text, r.Paste);
        Assert.InRange(r.Title.Length, 1, 81);
    }

    [Fact]
    public void Report_never_exceeds_what_github_accepts()
    {
        var errors = Enumerable.Range(0, 20).Select(i => Entry($"System.Exception: {i}\n" + string.Concat(Enumerable.Repeat("   at Explorer3000.A.B()\n", 800)), i)).ToArray();
        var r = Session(7500, errors).Render(new string('ż', 50_000), 20);
        Assert.InRange(r.Text.Length, 1, 65_000);
        Assert.EndsWith("```\n", r.Text);
    }

    [Fact]
    public void Repeated_errors_are_joined_and_backticks_do_not_break_the_block()
    {
        var r = Session(7500, Entry("System.Exception: ``` x", 2), Entry("System.Exception: ``` x", 1), Entry("System.FormatException: y")).Render("", 5);
        Assert.Contains("````text\n2026-12-23 12:02:00 (2.0.0), razem 2x\n", r.Text);
        Assert.EndsWith("\n````\n", r.Text);
        Assert.Equal("Exception", r.Title);
    }

    [Fact]
    public void Title_without_description_names_the_error_and_place()
    {
        var r = Session(7500, Entry("System.NullReferenceException: x\n   at System.String.Trim()\n   at Explorer3000.Linux.Ui.FilePane.<OpenAsync>d__12.MoveNext()")).Render("  ", 1);
        Assert.Equal("NullReferenceException: FilePane.OpenAsync", r.Title);
        Assert.Equal("Zgłoszenie z programu", Session(7500).Render("", 5).Title);
    }

    [Fact]
    public void Without_log_nothing_from_it_is_included()
    {
        var r = Session(7500, Entry("System.Exception: tajne")).Render("opis", 0);
        Assert.DoesNotContain("Exception", r.Text);
        Assert.DoesNotContain("```", r.Text);
    }

    [Fact]
    public void Real_session_describes_the_program_and_system()
    {
        ErrorLog.Write(Thrown(new IOException("Dysk pełny")));
        var s = new BugReportSession(null, null, "pakiet pacman");
        Assert.Equal(1, s.ErrorCount);
        var text = s.Render("opis", 1).Text;
        Assert.Contains($"Explorer3000 {Updates.CurrentLabel}, pakiet pacman", text);
        Assert.Contains(".NET 10", text);
        Assert.Contains("Dysk pełny", text);
        Assert.DoesNotContain(Environment.UserName + "/", text);
    }
}
