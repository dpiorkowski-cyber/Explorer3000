using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Timery kopii z systemu (D31): wyjście systemctl z CachyOS (systemd 262) i starszy format tekstowy.</summary>
public sealed class SystemTimersTests
{
    // systemctl list-timers --all --output=json (systemd 262), plus dopisane przykładowe timery kopii.
    const string Json = """
        [{"next":1797672809293699,"left":1797672809293699,"last":1797669209292782,"passed":4231753146,"unit":"snapper-cleanup.timer","activates":"snapper-cleanup.service"},
        {"next":1797721200000000,"left":1797721200000000,"last":1797643062955141,"passed":0,"unit":"shadow.timer","activates":"shadow.service"},
        {"next":1797721200000000,"left":1797721200000000,"last":null,"passed":null,"unit":"etc-backup.timer","activates":"etc-backup.service"},
        {"next":null,"left":null,"last":0,"passed":0,"unit":"rclone-gdrive.timer","activates":"rclone-gdrive.service"},
        {"next":1797721200000000,"left":1797721200000000,"last":0,"passed":0,"unit":"explorer3000-sync-abc123-0.timer","activates":"explorer3000-sync-abc123.service"}]
        """;

    // Ten sam systemd bez --output=json (tak wygląda u starszych wersji).
    const string Text = """
        NEXT                             LEFT LAST                              PASSED UNIT                             ACTIVATES
        Sat 2026-12-19 10:33:29 CET     34min Sat 2026-12-19 09:33:29 CET    25min ago snapper-cleanup.timer            snapper-cleanup.service
        Sun 2026-12-20 00:00:00 CET       14h Sat 2026-12-19 02:17:42 CET            - shadow.timer                     shadow.service
        n/a                               n/a n/a                                  n/a rclone-gdrive.timer              rclone-gdrive.service
        Sun 2026-12-20 00:12:40 CET       14h -                                      - etc-backup.timer                 etc-backup.service

        4 timers listed.
        Pass --all to see loaded but inactive timers, too.
        """;

    // systemctl show snapper-cleanup.service etc-backup.service etc-backup.timer -p … (kolejność właściwości jak w systemd).
    const string Show = """
        Id=snapper-cleanup.service
        Description=Hourly Cleanup of Snapper Snapshots
        ActiveState=inactive
        Result=success
        ExecMainExitTimestamp=Sat 2026-12-19 09:33:29 CET
        ExecMainStatus=0

        Id=etc-backup.service
        Description=
        ActiveState=failed
        Result=exit-code
        ExecMainExitTimestamp=Fri 2026-12-18 21:00:04 CET
        ExecMainStatus=23

        Id=etc-backup.timer
        Description=Kopia /etc co noc
        ActiveState=active
        Result=success

        Id=rclone-gdrive.service
        Description=rclone sync gdrive
        ActiveState=inactive
        Result=success
        ExecMainExitTimestamp=
        ExecMainStatus=0
        """;

    [Fact]
    public void Json_list_parses_times_and_services()
    {
        var list = SystemTimers.ParseListJson(Json, user: false)!;
        Assert.Equal(5, list.Count);
        var snapper = list[0];
        Assert.Equal("snapper-cleanup.timer", snapper.Unit);
        Assert.Equal("snapper-cleanup.service", snapper.Service);
        Assert.Equal("snapper-cleanup", snapper.Name);
        Assert.False(snapper.User);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1797672809293).LocalDateTime, snapper.NextRun);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1797669209292).LocalDateTime, snapper.LastRun);
        var etc = list.Single(t => t.Name == "etc-backup");
        Assert.Null(etc.LastRun);
        var rclone = list.Single(t => t.Name == "rclone-gdrive");
        Assert.Null(rclone.NextRun);
        Assert.Null(rclone.LastRun); // 0 = nigdy
    }

    [Fact]
    public void Json_parser_rejects_text_output()
    {
        Assert.Null(SystemTimers.ParseListJson(Text, user: false));
        Assert.Null(SystemTimers.ParseListJson("{}", user: false));
    }

    [Fact]
    public void Backup_filter_matches_keywords_and_skips_own_timers()
    {
        var names = SystemTimers.ParseListJson(Json, user: true)!
            .Where(t => SystemTimers.LooksLikeBackup(t.Unit, t.Service)).Select(t => t.Name).ToList();
        Assert.Equal(new[] { "snapper-cleanup", "etc-backup", "rclone-gdrive" }, names);
        Assert.True(SystemTimers.LooksLikeBackup("nightly.timer", "Restic-Home.service"));
        Assert.True(SystemTimers.LooksLikeBackup("moja-kopia.timer"));
        Assert.False(SystemTimers.LooksLikeBackup("fstrim.timer", "fstrim.service"));
    }

    [Fact]
    public void Text_list_uses_header_columns()
    {
        var list = SystemTimers.ParseListText(Text, user: true);
        Assert.Equal(new[] { "snapper-cleanup.timer", "shadow.timer", "rclone-gdrive.timer", "etc-backup.timer" }, list.Select(t => t.Unit));
        Assert.All(list, t => Assert.True(t.User));
        Assert.Equal(new DateTime(2026, 12, 19, 10, 33, 29), list[0].NextRun);
        Assert.Equal(new DateTime(2026, 12, 19, 9, 33, 29), list[0].LastRun);
        Assert.Equal("snapper-cleanup.service", list[0].Service);
        Assert.Null(list[2].NextRun);
        Assert.Null(list[2].LastRun);
        Assert.Equal(new DateTime(2026, 12, 20, 0, 12, 40), list[3].NextRun);
        Assert.Null(list[3].LastRun);
    }

    [Fact]
    public void Text_list_without_header_is_empty()
    {
        Assert.Empty(SystemTimers.ParseListText("0 timers listed.\n", user: false));
        Assert.Empty(SystemTimers.ParseListText("", user: false));
    }

    [Theory]
    [InlineData("Sat 2026-12-19 09:33:29 CET", 2026, 12, 19, 9, 33, 29)]
    [InlineData("2026-12-19 09:33:29", 2026, 12, 19, 9, 33, 29)]
    [InlineData("Mon 2027-03-29 01:00:00 CEST", 2027, 3, 29, 1, 0, 0)]
    public void Timestamps_parse_as_local_time(string s, int y, int mo, int d, int h, int mi, int sec)
    {
        Assert.Equal(new DateTime(y, mo, d, h, mi, sec), SystemTimers.ParseTimestamp(s));
    }

    [Theory]
    [InlineData("")]
    [InlineData("n/a")]
    [InlineData("-")]
    [InlineData(null)]
    [InlineData("jutro")]
    public void Missing_timestamps_are_null(string? s) => Assert.Null(SystemTimers.ParseTimestamp(s));

    [Fact]
    public void Unix_timestamp_parses()
    {
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797669209).LocalDateTime, SystemTimers.ParseTimestamp("@1797669209"));
    }

    [Fact]
    public void Show_fills_status_and_description()
    {
        var timers = SystemTimers.ParseListJson(Json, user: false)!.Where(t => SystemTimers.LooksLikeBackup(t.Unit, t.Service)).ToList();
        var show = SystemTimers.ParseShow(Show);
        Assert.Equal(4, show.Count);
        SystemTimers.ApplyShow(timers, show);

        var snapper = timers.Single(t => t.Name == "snapper-cleanup");
        Assert.Equal("OK", snapper.StatusKey);
        Assert.Equal("Hourly Cleanup of Snapper Snapshots", snapper.Description);
        Assert.Equal(new DateTime(2026, 12, 19, 9, 33, 29), snapper.ExitTime);

        var etc = timers.Single(t => t.Name == "etc-backup");
        Assert.Equal("ERR", etc.StatusKey);
        Assert.Equal(23, etc.ExitStatus);
        Assert.Equal("nieudana", etc.StatusText);
        Assert.Contains("błąd numer 23", etc.StatusHelp);
        Assert.Equal("Kopia /etc co noc", etc.Description); // usługa bez opisu - opis timera

        var rclone = timers.Single(t => t.Name == "rclone-gdrive");
        Assert.Null(rclone.StatusKey); // nigdy nie działała
        Assert.Null(rclone.ExitTime);
        Assert.Equal("jeszcze nie ruszyła", rclone.StatusText);
        Assert.Equal("wynik nieznany", new SystemTimer { LastRun = DateTime.Now }.StatusText); // system nie podał wyniku
    }

    [Fact]
    public void Running_service_is_reported_as_running()
    {
        var t = new SystemTimer { Unit = "restic.timer", Service = "restic.service", ActiveState = "activating", Result = "success" };
        Assert.Equal("RUN", t.StatusKey);
    }

    [Fact]
    public void Commands_never_elevate_user_units()
    {
        var user = new SystemTimer { Unit = "rclone-a.timer", Service = "rclone-a.service", User = true };
        var system = new SystemTimer { Unit = "etc-backup.timer", Service = "etc-backup.service" };
        Assert.Equal("systemctl --user start rclone-a.service", SystemTimers.StartCommand(user));
        Assert.Equal("sudo systemctl start etc-backup.service", SystemTimers.StartCommand(system));
        Assert.Equal(new[] { "--user", "-u", "rclone-a.service", "-n", "200", "-o", "short-iso", "--no-pager" }, SystemTimers.JournalArgs(user));
        Assert.Equal("-u", SystemTimers.JournalArgs(system)[0]);
    }

    /// <summary>W dzienniku stała angielska uwaga journalctl („Hint: You are currently not seeing messages…”).</summary>
    [Theory]
    [InlineData(false, "wpis", true)]
    [InlineData(false, "", true)]
    [InlineData(true, "wpis", false)]
    [InlineData(true, "", false)]
    public void Journal_explains_missing_access_instead_of_showing_the_english_hint(bool user, string output, bool explains)
    {
        var t = new SystemTimer { Unit = "kopia.timer", Service = "kopia.service", User = user };
        var text = SystemTimers.JournalText(t, 0, output, "Hint: You are currently not seeing messages from other users and the system.\n      Pass -q to turn off this notice.");
        Assert.DoesNotContain("Hint", text);
        Assert.StartsWith(output, text);
        Assert.Equal(explains, text.Contains("sudo journalctl -u kopia.service"));
        Assert.NotEqual("", text);
    }
}
