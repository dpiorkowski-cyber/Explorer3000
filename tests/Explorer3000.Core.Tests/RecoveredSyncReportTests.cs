using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using static Explorer3000.Services.MarkdownLite;

namespace Explorer3000.Core.Tests;

/// <summary>Odzyskane testy raportów i historii synchronizacji (histtest, reporttest): MarkdownLite, raport .md, log, historia, licznik prędkości.</summary>
[Collection("SyncState")]
public sealed class RecoveredSyncReportTests : SyncTestBase
{
    static SyncJob NamedJob(string name, SyncMode mode, string left, string right) =>
        new() { Name = name, Mode = mode, Pairs = { new SyncPair { Left = left, Right = right } } };

    [Fact]
    public void MarkdownLite_parses_blocks_tables_and_code()
    {
        var b = Parse("# Tytuł\n\nAkapit **gruby** i `C:\\a_b*c|d`.\ndruga linia\n\n- jeden\n- dwa `x`\n\n| A | B |\n|---|---:|\n| 1 | `p|q` |\n| a \\| b | 2 |\n\n```\nkod ## nie nagłówek\n```\n### Pod");
        Assert.Equal(6, b.Count);
        Assert.True(b[0] is Heading { Level: 1 } h && Plain(h.Text) == "Tytuł");
        var p = Assert.IsType<Paragraph>(b[1]);
        Assert.Equal("Akapit gruby i C:\\a_b*c|d. druga linia", Plain(p.Text));
        Assert.Contains(p.Text, s => s.Bold && s.Text == "gruby");
        Assert.Contains(p.Text, s => s.Code && s.Text == "C:\\a_b*c|d");
        Assert.True(b[2] is BulletList { Items.Count: 2 } l && l.Items[1].Any(s => s.Code && s.Text == "x"));
        var t = Assert.IsType<Table>(b[3]);
        Assert.Equal(3, t.Rows.Count);
        Assert.Equal(new[] { false, true }, t.RightAligned);
        Assert.Equal("p|q", Plain(t.Rows[1][1]));
        Assert.Equal(2, t.Rows[2].Count);
        Assert.Equal("a | b", Plain(t.Rows[2][0]));
        Assert.True(b[4] is CodeBlock { Text: "kod ## nie nagłówek" });
        Assert.True(b[5] is Heading { Level: 3 });
        Assert.Contains(Inline("x `` a`b `` y"), s => s.Code && s.Text == "a`b");
        Assert.Equal("a*b_c|d#[e]", Plain(Inline(SyncReport.Escape("a*b_c|d#[e]"))));
        Assert.Equal("C:\\Users\\x", Plain(Inline("C:\\Users\\x")));
    }

    [Fact]
    public void Report_markdown_header_summary_journal_and_limit()
    {
        var l = Dir("L"); var r = Dir("R");
        Directory.CreateDirectory(Path.Combine(l, "sub"));
        File.WriteAllText(Path.Combine(l, "a.txt"), "A");
        File.WriteAllText(Path.Combine(l, "sub", "b.txt"), "BB");
        File.WriteAllText(Path.Combine(r, "old.txt"), "O");
        var job = NamedJob("Raport *test* | 1", SyncMode.Mirror, l, r);
        var res = Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)));
        Assert.True(res.Ok, string.Join("; ", res.Errors));

        var md = SyncReport.Markdown(job, res, scheduled: false);
        var blocks = Parse(md);
        Assert.True(blocks[0] is Heading { Level: 2 } h2 && Plain(h2.Text).Contains("Raport *test* | 1: OK"));
        Assert.Contains(blocks.OfType<Table>(), t => t.Rows.Any(row => Plain(row[0]) == "Skopiowano" && Plain(row[1]) == "2"));
        Assert.Contains(blocks.OfType<BulletList>(), x => x.Items.Count == 4);
        Assert.Contains($"`{l}` → `{r}`", md);

        var bad = new SyncResult();
        bad.Log.Add(new SyncLogItem(DateTime.Now, "Skopiowano", "x", 1));
        bad.Log.Add(new SyncLogItem(DateTime.Now, "Kopiowanie", "y", 0, "Odmowa dostępu"));
        bad.Errors.Add("Kopiowanie y: Odmowa dostępu");
        var badMd = SyncReport.Markdown(job, bad, true);
        var list = Parse(badMd).OfType<BulletList>().Last();
        Assert.Contains("Błąd: Kopiowanie y - Odmowa dostępu", Plain(list.Items[0])); // błędy najpierw
        Assert.Contains(": błędy", badMd);
        Assert.Contains("z harmonogramu", badMd);
        Assert.Contains("… i 3 więcej", SyncReport.Markdown(job, res, false, maxEntries: 1));
        SyncRunner.Forget(job);
    }

    [Fact]
    public void Log_file_is_markdown_newest_first_and_legacy_log_is_moved()
    {
        var l = Dir("L", 2); var r = Dir("R");
        var job = NamedJob("Raport log", SyncMode.Mirror, l, r);
        var res = Run(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)));
        var legacy = Path.Combine(SyncEngine.StateDir, job.Id + ".log");
        Directory.CreateDirectory(SyncEngine.StateDir);
        File.WriteAllText(legacy, "=== 2026-01-01 stary wpis\nskopiowano 1\n");
        SyncRunner.Record(job, res, false);
        var logPath = SyncRunner.LogFile(job);
        Assert.EndsWith(".md", logPath);
        Assert.True(File.Exists(logPath));
        Assert.False(File.Exists(legacy));
        Assert.Contains("stary wpis", File.ReadAllText(logPath));

        var r2 = new SyncResult { Started = res.Started.AddSeconds(5) };
        SyncRunner.Record(job, r2, true);
        var text = File.ReadAllText(logPath);
        var heads = Parse(text).OfType<Heading>().Where(h => h.Level == 2).Select(h => Plain(h.Text)).ToList();
        Assert.Equal(3, heads.Count);
        Assert.StartsWith(r2.Started.ToString("yyyy-MM-dd HH:mm:ss"), heads[0]);
        Assert.StartsWith(res.Started.ToString("yyyy-MM-dd HH:mm:ss"), heads[1]);
        Assert.StartsWith("Wcześniejszy", heads[2]);
        Assert.Equal(1, text.Split('\n').Count(x => x.StartsWith("# ")));
        Assert.Equal(text, SyncRunner.ReadLog(job));
        Assert.True(SyncRunner.HasLog(job));

        // Przycinanie całymi uruchomieniami.
        var big = SyncReport.PrependRun(job, null, "## A\n\n" + new string('x', 400));
        big = SyncReport.PrependRun(job, big, "## B\n\n" + new string('y', 400));
        big = SyncReport.PrependRun(job, big, "## C\n\n" + new string('z', 400), maxChars: 1000);
        Assert.Equal(new[] { "Log synchronizacji: Raport log", "C", "B" }, Parse(big).OfType<Heading>().Select(h => Plain(h.Text)));
        SyncRunner.Forget(job);
    }

    [Fact]
    public void Journal_is_removed_from_shown_report_and_log()
    {
        var job = NamedJob("TEST: kopia/zdjęcia?", SyncMode.Mirror, @"C:\a", @"D:\b");
        var r = new SyncResult { Started = new DateTime(2026, 12, 11, 14, 15, 16), Copied = 3, CreatedDirs = 2, Bytes = 5_000_000, Duration = TimeSpan.FromSeconds(70), Cancelled = true };
        for (int i = 0; i < 5; i++) r.Log.Add(new SyncLogItem(DateTime.Now, "Skopiowano", $@"C:\a\f{i}.txt", 10, null));
        var md = SyncReport.Markdown(job, r, false);
        var shown = SyncReport.WithoutJournal(md, out int removed);
        Assert.DoesNotContain("### Dziennik", shown);
        Assert.DoesNotContain("f0.txt", shown);
        Assert.Equal(5, removed);
        Assert.Contains("| Wynik | przerwano |", shown);
        Assert.Contains("**Pary folderów**", shown);
        Assert.Contains("1:10 min", shown);
        Assert.Contains("`C:\\a`", shown);
        Assert.Contains("(5 wpisów)", SyncReport.JournalNote(5));
        Assert.Contains("(1 wpis)", SyncReport.JournalNote(1));
        Assert.Contains("(3 wpisy)", SyncReport.JournalNote(3));
        Assert.DoesNotContain("(", SyncReport.JournalNote(0));

        // Log z dwoma uruchomieniami i starym logiem: zostają oba nagłówki, bez dzienników i bez starego logu.
        var log = SyncReport.PrependRun(job, null, md);
        log = SyncReport.PrependRun(job, log + "\n" + SyncReport.LegacySection("stary log\nlinia"), md);
        var logShown = SyncReport.WithoutJournal(log, out int removed2);
        Assert.Equal(3, logShown.Split("## 2026-12-11").Length);
        Assert.DoesNotContain("Dziennik", logShown);
        Assert.DoesNotContain("stary log", logShown);
        Assert.Equal(10, removed2);

        var name = SyncHistory.ReportName(job, r.Started);
        Assert.DoesNotContain(name, c => "\\/:*?\"<>|".Contains(c));
        Assert.StartsWith("2026-12-11 141516 TEST_ kopia_zdjęcia_", name);
    }

    [Fact]
    public void Record_writes_history_entries_and_reports()
    {
        var real = NamedJob("Zadanie testowe historii", SyncMode.TwoWay, @"C:\x", @"C:\y");
        var r1 = new SyncResult { Started = DateTime.Now.AddMinutes(-10), Copied = 4, Overwritten = 1, Deleted = 2, CreatedDirs = 1, Bytes = 1234, Duration = TimeSpan.FromSeconds(3) };
        r1.Log.Add(new SyncLogItem(DateTime.Now, "Skopiowano", @"C:\x\a", 1, null));
        var r2 = new SyncResult { Started = DateTime.Now, Duration = TimeSpan.FromSeconds(1) };
        r2.Errors.Add("Brak dostępu");
        int events = 0;
        void OnChanged() => events++;
        SyncHistory.Changed += OnChanged;
        try
        {
            var e1 = SyncRunner.Record(real, r1, scheduled: false);
            var e2 = SyncRunner.Record(real, r2, scheduled: true);
            Assert.Equal(7, e1.Files);
            Assert.Equal(1, e1.Folders);
            Assert.Equal(1234, e1.Bytes);
            Assert.Equal("OK", e1.Status);
            Assert.True(e1.HasReport);
            Assert.Equal("błędy", e2.Status);
            Assert.Equal(1, e2.Errors);
            Assert.True(e2.Scheduled);
            Assert.Equal("błędy (1) · harmonogram", e2.StatusText);
            var report = File.ReadAllText(e1.ReportPath!);
            Assert.Contains("### Dziennik", report);
            Assert.Contains("C:\\x\\a", report);
            var loaded = SyncHistory.Load().Where(e => e.JobId == real.Id).ToList();
            Assert.Equal(2, loaded.Count);
            Assert.Equal(e2.Report, loaded[0].Report); // najnowsze najpierw
            Assert.Equal(2, events);
            Assert.Contains("Zadanie testowe historii", File.ReadAllText(SyncHistory.HistoryFile));

            File.AppendAllText(SyncHistory.HistoryFile, "{zepsute\n");
            Assert.Equal(2, SyncHistory.Load().Count(e => e.JobId == real.Id)); // uszkodzony wiersz pominięty
        }
        finally
        {
            SyncHistory.Changed -= OnChanged;
            SyncRunner.Forget(real);
        }
    }

    [Fact]
    public void Prune_reports_by_count_and_size()
    {
        var tmp = Dir("raporty");
        for (int i = 0; i < 10; i++)
        {
            var p = Path.Combine(tmp, $"r{i}.md");
            File.WriteAllText(p, new string('x', 100));
            File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(i));
        }
        SyncHistory.PruneReports(tmp, 6, 10_000);
        var left = Directory.GetFiles(tmp).Select(Path.GetFileName).ToList();
        Assert.Equal(6, left.Count);
        Assert.Contains("r9.md", left);
        Assert.DoesNotContain("r3.md", left);
        SyncHistory.PruneReports(tmp, 100, 250);
        Assert.Equal(2, Directory.GetFiles(tmp).Length);
    }

    [Fact]
    public void Speed_meter_rates_eta_window_and_history()
    {
        var m = new SyncSpeedMeter();
        for (int i = 0; i <= 20; i++) m.Add(i * 0.5, i * 5_000_000L, i); // 10 MB/s, 2 el./s
        Assert.Equal(10_000_000, m.BytesPerSecond, 0);
        Assert.Equal(2, m.ItemsPerSecond, 3);
        Assert.Equal(TimeSpan.FromSeconds(10), m.Remaining(10, 100_000_000, 200_000_000, 20, 40));
        Assert.Equal(TimeSpan.FromSeconds(10), m.Remaining(10, 0, 0, 20, 40));
        Assert.Null(m.Remaining(1, 1, 100, 1, 10));
        for (int i = 21; i <= 40; i++) m.Add(i * 0.5, 100_000_000L + (i - 20) * 1_000_000L, 20);
        Assert.Equal(2_000_000, m.BytesPerSecond, 0);
        Assert.Equal(0, m.ItemsPerSecond);
        var big = new SyncSpeedMeter { MaxPoints = 50 };
        for (int i = 0; i < 1000; i++) big.Add(i * 0.5, i * 1000L, i);
        Assert.InRange(big.ByteRateHistory.Count, 25, 50);
        Assert.Equal("01:15", SyncSpeedMeter.Clock(TimeSpan.FromSeconds(75)));
        Assert.Equal("1:02:05", SyncSpeedMeter.Clock(TimeSpan.FromSeconds(3725)));
    }

    [Theory]
    [InlineData("v1.0.1", "1.0.1")]
    [InlineData("v.1.0.1", "1.0.1")]
    [InlineData("V 2.3.4-beta", "2.3.4")]
    [InlineData("1.1", "1.1.0")]
    public void Version_from_release_tag(string tag, string expected)
    {
        Assert.True(Updates.TryParseVersion(tag, out var v));
        Assert.Equal(expected, v.ToString(3));
    }

    [Fact]
    public void Garbage_tag_is_not_a_version() => Assert.False(Updates.TryParseVersion("latest", out _));
}
