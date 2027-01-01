using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Raport wszystkich zadań do Markdown (E2).</summary>
public sealed class SyncJobsReportTests
{
    static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Local);

    static SyncJob Pendrive() => new()
    {
        Id = "aaa111",
        Name = "Kopia | pendrive",
        Group = "Kopie/USB",
        Mode = SyncMode.Mirror,
        Pairs = { new SyncPair { Left = "/home/ja/Dokumenty", Right = "/run/media/ja/PEN DRIVE/Kopia", RightTarget = new SyncTargetIdentity { Marker = "m1", FsUuid = "1234-ABCD" } } },
        Schedules = { new SyncSchedule { Kind = SyncScheduleKind.Daily, Time = "21:00" } },
        Excludes = { "*\\node_modules\\" },
        Versioning = true,
        VersionGfs = true,
        MaxDeletePercent = 0,
        RunOnTargetMount = true,
        Before = new SyncHook { Program = "/usr/bin/systemctl", Arguments = "--user stop baza", TimeoutMinutes = 5 },
    };

    static SyncJob Manual() => new() { Id = "bbb222", Name = "Zdjęcia", Mode = SyncMode.TwoWay, Pairs = { new SyncPair { Left = "/a", Right = "/b" } } };

    /// <summary>Okno pisało „Przerwano: skopiowano 5, …, przerwano”.</summary>
    [Fact]
    public void Headline_says_cancelled_once()
    {
        var r = new SyncResult { Copied = 5, Cancelled = true };
        Assert.Equal("Przerwano: skopiowano 5 plików", r.Headline());
        Assert.Equal("skopiowano 5 plików, przerwano", r.Summary()); // status zadania i dziennik: bez początku zdania
        Assert.Equal("Gotowe: skopiowano 5 plików", new SyncResult { Copied = 5 }.Headline());
    }

    [Fact]
    public void Lists_every_job_with_settings_and_state()
    {
        var ok = new SyncStatus { LastRunUtc = Now.AddHours(-1).ToUniversalTime(), Ok = true, Outcome = "OK", Summary = "skopiowano 3", LastSuccessUtc = Now.AddHours(-1).ToUniversalTime() };
        var md = SyncJobsReport.Markdown(new[] { Manual(), Pendrive() }, j => j.Id == "aaa111" ? ok : null, Now, "laptop");

        Assert.Contains("laptop", md);
        // Tabela: najpierw zadania bez grupy, potem według grupy; „|” w nazwie nie psuje wiersza.
        var rows = md.Split('\n').Where(l => l.StartsWith("| ") && !l.StartsWith("| " + L.T("Zadanie"))).ToList();
        Assert.Equal(2, rows.Count);
        Assert.StartsWith("| Zdjęcia |", rows[0]);
        Assert.Contains("Kopia \\| pendrive", rows[1]);
        Assert.Equal(7, rows[1].Replace("\\|", "").Count(c => c == '|'));

        Assert.Contains("`aaa111`", md);
        Assert.Contains("`/run/media/ja/PEN DRIVE/Kopia`", md);
        Assert.Contains("1234-ABCD", md);
        Assert.Contains("Kopie › USB", md);
        Assert.Contains("`/usr/bin/systemctl --user stop baza`", md);
        Assert.Contains("`*\\node_modules\\`", md);
        Assert.Contains(L.T("tylko ręcznie"), md);
        Assert.Contains(L.T("- Jeszcze nie uruchamiane"), md);
        Assert.Contains("skopiowano 3", md);
        Assert.Contains(L.T("- Uruchamiane także po podłączeniu dysku celu"), md);
    }

    [Fact]
    public void Marks_stale_backup_and_held_run()
    {
        var old = Now.AddDays(-30).ToUniversalTime();
        var held = new SyncStatus { LastRunUtc = Now.AddHours(-2).ToUniversalTime(), Ok = false, Outcome = SyncReport.Held, LastSuccessUtc = old };
        var md = SyncJobsReport.Markdown(new[] { Pendrive() }, _ => held, Now, "pc");
        Assert.Contains(L.T("nieaktualna"), md);
        Assert.Contains(SyncReport.StatusLabel(SyncReport.Held), md);
    }

    [Fact]
    public void Windows_volume_name_keeps_backslashes_in_report_window()
    {
        var job = Pendrive();
        job.Pairs[0].RightTarget!.FsUuid = @"\\?\Volume{0e3a}\";
        var md = SyncJobsReport.Markdown(new[] { job }, _ => null, Now, "pc");
        var shown = string.Concat(MarkdownLite.Parse(md).OfType<MarkdownLite.BulletList>().SelectMany(l => l.Items).SelectMany(i => i).Select(x => x.Text));
        Assert.Contains(@"\\?\Volume{0e3a}\", shown);
    }

    [Fact]
    public void Empty_list()
    {
        var md = SyncJobsReport.Markdown(Array.Empty<SyncJob>(), _ => null, Now, "pc");
        Assert.Contains(L.T("Brak zadań."), md);
    }
}
