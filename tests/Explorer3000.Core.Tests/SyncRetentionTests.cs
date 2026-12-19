using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

public sealed class SyncRetentionTests
{
    static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0); // sobota

    static SyncVersions.Entry V(string key, DateTime t, long size = 1) => new($"{key}@{t:yyyyMMddHHmm}", key, t, size);

    [Fact]
    public void Key_strips_stamp_and_keeps_folder()
    {
        Assert.Equal(Path.Combine("Raporty", "plan.xlsx"), SyncVersions.KeyOf(Path.Combine("Raporty", "plan.xlsx 2026-12-17 153012.xlsx")));
        Assert.Equal("README", SyncVersions.KeyOf("README 2026-12-17 153012"));
        Assert.Null(SyncVersions.KeyOf("zwykly.txt"));
    }

    [Fact]
    public void Days_mode_deletes_older_than_limit()
    {
        var job = new SyncJob { VersionKeepDays = 30 };
        var old = V("a", Now.AddDays(-31));
        var fresh = V("a", Now.AddDays(-29));
        Assert.Equal([old.Path], SyncVersions.ToDelete([old, fresh], job, Now));
        Assert.Empty(SyncVersions.ToDelete([old, fresh], new SyncJob { VersionKeepDays = 0 }, Now));
    }

    [Fact]
    public void Gfs_keeps_newest_per_day_week_month()
    {
        var job = new SyncJob { VersionGfs = true };
        var today1 = V("a", Now.AddHours(-3));
        var today2 = V("a", Now.AddHours(-1));           // najnowsza z dziś
        var day5 = V("a", Now.AddDays(-5));              // w oknie 7 dni
        var day10a = V("a", Now.AddDays(-10).AddHours(-2));
        var day10b = V("a", Now.AddDays(-10));           // najnowsza z tamtego tygodnia (środa 9.12)
        var day12 = V("a", Now.AddDays(-12));            // poniedziałek 7.12 - ten sam tydzień, starsza
        var month3 = V("a", Now.AddMonths(-3));          // wrzesień - miesięczna
        var month3b = V("a", Now.AddMonths(-3).AddDays(-1));
        var year = V("a", Now.AddMonths(-8));            // poza 6 miesiącami
        var other = V("b", Now.AddMonths(-3).AddDays(-1)); // inny plik: najnowsza w swoim miesiącu
        var del = SyncVersions.ToDelete([today1, today2, day5, day10a, day10b, day12, month3, month3b, year, other], job, Now);
        Assert.Equal([today1.Path, day10a.Path, day12.Path, month3b.Path, year.Path], del);
    }

    [Fact]
    public void Size_limit_removes_oldest_first()
    {
        var job = new SyncJob { VersionKeepDays = 0, VersionMaxMB = 3 };
        long mb = 1024 * 1024;
        var v1 = V("a", Now.AddDays(-3), 2 * mb);
        var v2 = V("b", Now.AddDays(-2), 2 * mb);
        var v3 = V("c", Now.AddDays(-1), 1 * mb);
        Assert.Equal([v1.Path], SyncVersions.ToDelete([v3, v1, v2], job, Now));
    }

    [Fact]
    public void Clean_on_disk_uses_job_rules()
    {
        var dir = Directory.CreateTempSubdirectory("e3k-ret").FullName;
        try
        {
            var sub = Directory.CreateDirectory(Path.Combine(dir, "x")).FullName;
            var oldV = Path.Combine(sub, SyncVersions.VersionName("f.txt", Now.AddMonths(-8)));
            var newV = Path.Combine(sub, SyncVersions.VersionName("f.txt", Now.AddDays(-1)));
            File.WriteAllText(oldV, "1");
            File.WriteAllText(newV, "2");
            SyncVersions.Clean(dir, new SyncJob { VersionGfs = true }, removeEmptyRoot: false, now: Now);
            Assert.False(File.Exists(oldV));
            Assert.True(File.Exists(newV));
        }
        finally { Directory.Delete(dir, true); }
    }
}
