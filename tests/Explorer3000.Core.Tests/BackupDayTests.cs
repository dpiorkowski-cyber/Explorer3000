using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Kopię wybiera się po dniu, a wiadomość z adresem udostępnienia ma wszystko, czego potrzebuje druga osoba.</summary>
public class BackupDayTests
{
    static readonly DateTime Now = new(2026, 12, 30, 10, 0, 0);

    [Theory]
    [InlineData("2026-12-30 07:00", "dziś, środa 30.12.2026", "3 godziny", "30.12, 07:00")]
    [InlineData("2026-12-30 09:59", "dziś, środa 30.12.2026", "1 minuta", "30.12, 09:59")]
    [InlineData("2026-12-29 23:00", "wczoraj, wtorek 29.12.2026", "11 godzin", "29.12, 23:00")]
    [InlineData("2026-12-28 23:00", "poniedziałek 28.12.2026", "2 dni", "28.12, 23:00")]
    [InlineData("2026-09-01 08:00", "wtorek 01.09.2026", "4 miesiące", "01.09, 08:00")]
    [InlineData("2023-12-01 08:00", "piątek 01.12.2023", "3 lata", "01.12.2023, 08:00")]
    public void Day_is_named_the_way_people_look_for_it(string time, string day, string ago, string brief)
    {
        var t = DateTime.Parse(time, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal((day, ago, brief), (DayText.Day(t, Now), DayText.Ago(t, Now), DayText.Short(t, Now)));
    }

    [Fact]
    public void Snapshot_size_comes_from_new_restic_and_old_one_has_none()
    {
        var all = ResticBackup.ParseSnapshots("""
            [{"id":"0000018fabcdef01","time":"2026-12-29T23:00:00+01:00","hostname":"biuro","paths":["/home/jan/Dokumenty"]},
             {"id":"00000190abcdef01","time":"2026-12-30T07:00:00+01:00","hostname":"biuro","paths":["/home/jan/Dokumenty"],"summary":{"total_bytes_processed":13314000000}}]
            """);
        Assert.Equal([13314000000L, null], all.Select(s => s.Size));
        Assert.Equal("00000190", all[0].ShortId);
        Assert.EndsWith("komputer biuro · /home/jan/Dokumenty", ResticSnapshot.About(all));
        Assert.StartsWith("Kopii: 2, najstarsza z 29.12.2026", ResticSnapshot.About(all));
        Assert.StartsWith("Dokumenty z 30.12.2026 ", Path.GetFileName(all[0].SuggestedFolder("/home/jan")));
        Assert.Null(Assert.Single(ResticBackup.ParseSnapshots("""[{"id":"00000190abcdef01","time":"2026-12-30T07:00:00+01:00","summary":null}]""")).Size);
        // Dwa komputery w jednym repozytorium: zdanie nad listą nie zgaduje, który.
        Assert.DoesNotContain("komputer", ResticSnapshot.About([all[0], all[1] with { Host = "laptop" }]));
    }

    [Theory]
    [InlineData("C:\\", "Kopia z ")]
    [InlineData("/", "Kopia z ")]
    [InlineData("C:\\dane\\Umowy\\", "Umowy z ")]
    public void Suggested_folder_has_a_usable_name(string path, string start)
    {
        var name = Path.GetFileName(new ResticSnapshot("a", Now, "", [path]).SuggestedFolder("/home/jan"));
        Assert.StartsWith(start, name);
        Assert.DoesNotContain(':', name);
    }

    [Fact]
    public void Message_for_the_other_person_has_address_and_password()
    {
        var web = new SharedFolder { Name = "Zdjęcia", Protocol = ShareProtocol.Https, User = "jan" };
        var text = ShareEdit.Message(web, ["https://192.168.1.10:8443", "https://10.0.0.5:8443"], "jan", "tajne");
        Assert.Contains("https://192.168.1.10:8443", text);
        Assert.DoesNotContain("10.0.0.5", text);
        Assert.Contains("tajne", text);
        Assert.Contains("Przejdź dalej", text);
        Assert.DoesNotContain("Hasło:", ShareEdit.Message(web, ["https://192.168.1.10:8443"], "jan", null)); // nieznanego nie udaje
        Assert.DoesNotContain("Hasło", ShareEdit.Message(new SharedFolder { Name = "Zdjęcia", Protocol = ShareProtocol.Https, Login = ShareLogin.Guest }, ["https://192.168.1.10:8443"], null, null));
    }

    [Fact]
    public void Smb_message_has_an_address_for_every_system()
    {
        // Linux podaje obie postacie adresu, Windows tylko swoją.
        string[] linux = ["smb://serwer-nas/Zdj%C4%99cia", "smb://192.168.1.10/Zdj%C4%99cia", @"\\192.168.1.10\Zdjęcia"], windows = [@"\\KOMPUTER\Zdjęcia", @"\\192.168.1.10\Zdjęcia"];
        foreach (var addresses in new[] { linux, windows }) Assert.Equal("smb://192.168.1.10/Zdj%C4%99cia", ShareEdit.OtherAddress(addresses));
        Assert.Equal(@"\\KOMPUTER\Zdjęcia", ShareEdit.WindowsAddress(windows));
        var text = ShareEdit.Message(new SharedFolder { Name = "Zdjęcia", Protocol = ShareProtocol.Smb }, linux, "jan", "tajne");
        Assert.Contains(@"Windows: \\192.168.1.10\Zdjęcia", text);
        Assert.Contains("Mac, Linux, telefon: smb://192.168.1.10/", text);
    }
}
