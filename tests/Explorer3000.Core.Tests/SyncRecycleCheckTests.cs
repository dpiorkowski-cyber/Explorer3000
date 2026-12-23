using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Ostrzeżenie w podglądzie: co przy wyłączonym albo za małym Koszu zniknie na stałe (decyzja właściciela, punkt 15).</summary>
[Collection("SyncState")]
public sealed class SyncRecycleCheckTests : SyncTestBase
{
    static readonly SyncPlanOptions Interactive = new(Interactive: true);
    static readonly RecycleBinSettings Limit100 = new("D:", Disabled: false, MaxBytes: 100);
    static readonly RecycleBinSettings Off = new("D:", Disabled: true);

    static void Put(string root, string relative, int bytes, int hoursAgo = 5)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, new string('x', bytes));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-hoursAgo));
    }

    /// <summary>Lustro, w którym po prawej jest co usuwać (pliki i foldery) i co zastępować, małe i ponad 100 B.</summary>
    (SyncJob Job, string Source, string Target) Mirrored()
    {
        var src = Dir("zrodlo");
        var dst = Dir("cel");
        Put(dst, "duzy.bin", 500);
        Put(dst, "maly.txt", 10);
        Put(dst, "album/a.jpg", 60); // żaden nie przekracza limitu, ale cały folder już tak
        Put(dst, "album/b.jpg", 60);
        Put(dst, "album/glebiej/c.jpg", 10);
        Put(dst, "drobne/d.txt", 10);
        Put(src, "kurczy.bin", 5, hoursAgo: 1);
        Put(dst, "kurczy.bin", 400);
        Put(src, "rosnie.bin", 400, hoursAgo: 1);
        Put(dst, "rosnie.bin", 5);
        Put(src, "nowy.bin", 1000);
        var job = Job(src, dst);
        job.MaxDeletePercent = 0;
        return (job, src, dst);
    }

    static string Summary(SyncPlan plan, Func<string, RecycleBinSettings?>? bins) =>
        string.Join("\n", SyncPreview.Describe(plan, bins).Select(l => l.Text));

    static List<(string, int)> Lost(SyncPlan plan, Func<string, RecycleBinSettings?> bins) =>
        SyncRecycleCheck.Find(plan, bins).Select(l => (l.Action.Relative, l.Files)).OrderBy(l => l.Relative, StringComparer.Ordinal).ToList();

    [Fact]
    public void Files_and_folders_over_the_limit_are_counted_by_the_old_content()
    {
        var (job, _, dst) = Mirrored();
        var plan = SyncEngine.Plan(job, Interactive);
        var asked = new List<string>();
        var lost = Lost(plan, p => { asked.Add(p); return Limit100; });

        // kurczy.bin: nowy ma 5 B, ale w Koszu musiałby zmieścić się stary (400 B); rosnie.bin odwrotnie.
        Assert.Equal([("album", 3), ("duzy.bin", 1), ("kurczy.bin", 1)], lost);
        Assert.All(asked, p => Assert.StartsWith(dst + Path.DirectorySeparatorChar, p));

        var lines = SyncPreview.Describe(plan, _ => Limit100);
        var warning = Assert.Single(lines, l => l.Text.StartsWith("Na stałe, bez Kosza", StringComparison.Ordinal));
        Assert.True(warning.Alert);
        Assert.Equal($"Na stałe, bez Kosza: 5 plików w „{dst}” (usuwane albo stare wersje zastępowanych). Usuwany plik albo folder przekracza limit Kosza dysku D: (100 B).", warning.Text);
        var text = Summary(plan, _ => Limit100);
        Assert.Contains("Pozostałe trafią do Kosza.", text);
        Assert.Contains("Pozostałe poprzednie wersje trafią do Kosza.", text);
    }

    [Fact]
    public void With_the_bin_turned_off_everything_is_lost_and_nothing_promises_the_bin()
    {
        var (job, _, _) = Mirrored();
        var plan = SyncEngine.Plan(job, Interactive);

        Assert.Equal(8, SyncRecycleCheck.Find(plan, _ => Off).Sum(l => l.Files));
        var text = Summary(plan, _ => Off);
        Assert.Contains("Kosz dysku D: jest wyłączony.", text);
        Assert.DoesNotContain("trafią do Kosza", text, StringComparison.OrdinalIgnoreCase);

        var rows = SyncPreview.Rows(plan, _ => Off);
        Assert.All(rows.Where(r => r.Change is SyncChange.Delete or SyncChange.Update), r => Assert.Contains("zniknie na stałe", r.Note));
        Assert.All(rows.Where(r => r.Change is SyncChange.Copy), r => Assert.Null(r.Note));
    }

    [Fact]
    public void No_warning_without_a_limit_without_a_bin_or_with_a_versions_folder()
    {
        var (job, _, _) = Mirrored();
        var plan = SyncEngine.Plan(job, Interactive);

        // Linux (brak funkcji), dysk bez Kosza (null - własny kosz programu), Kosz z dużym limitem.
        foreach (var bins in new Func<string, RecycleBinSettings?>?[] { null, _ => null, _ => new("D:", false, 1 << 20) })
        {
            Assert.Empty(SyncRecycleCheck.Find(plan, bins));
            var text = Summary(plan, bins);
            Assert.DoesNotContain("Na stałe", text);
            Assert.Contains("Trafią do Kosza.", text);
            Assert.DoesNotContain("Pozostałe", text);
        }

        job.Versioning = true;
        var versioned = SyncEngine.Plan(job, Interactive);
        Assert.Empty(SyncRecycleCheck.Find(versioned, _ => Off));
        Assert.DoesNotContain("Na stałe", Summary(versioned, _ => Off));
    }

    [Fact]
    public void Two_way_counts_the_side_that_is_being_changed()
    {
        var left = Dir("lewa");
        var right = Dir("prawa");
        Put(left, "duzy.bin", 500);
        Put(left, "zostaje.txt", 10);
        var job = Job(left, right, SyncMode.TwoWay);
        job.MaxDeletePercent = 0;
        Assert.True(Run(SyncEngine.Plan(job, Interactive)).Ok);
        File.Delete(Path.Combine(right, "duzy.bin"));

        var plan = SyncEngine.Plan(job, Interactive);
        var lost = Assert.Single(SyncRecycleCheck.Find(plan, _ => Limit100));
        Assert.False(lost.ToRight);
        Assert.Contains($"1 plik w „{left}”", Summary(plan, _ => Limit100));
    }

    [Fact]
    public void Deletes_held_by_the_limit_are_counted_once_released()
    {
        var src = Dir("zrodlo", 1);
        var dst = Dir("cel");
        for (int i = 0; i < 40; i++) Put(dst, $"stary{i:00}.bin", 200);
        var job = Job(src, dst);
        job.MaxDeletePercent = 10;

        var plan = SyncEngine.Plan(job, Interactive);
        Assert.True(plan.DeleteLimitHit);
        Assert.Empty(SyncRecycleCheck.Find(plan, _ => Limit100));

        plan.ReleaseDeleteLimit();
        Assert.Equal(40, SyncRecycleCheck.Find(plan, _ => Limit100).Sum(l => l.Files));
    }

    [Fact]
    public void Windows_settings_are_read_like_the_system_does()
    {
        const long gb = 1L << 30;
        // Bez wpisu w rejestrze: 10% z pierwszych 40 GB i 5% reszty.
        Assert.Equal(7 * gb, RecycleBinSettings.From("C:", 100 * gb, null, null).MaxBytes);
        Assert.Equal(2 * gb, RecycleBinSettings.From("C:", 20 * gb, null, null).MaxBytes);
        Assert.Equal(gb, RecycleBinSettings.From("C:", 100 * gb, 0, maxCapacityMb: 1024).MaxBytes);
        Assert.True(RecycleBinSettings.From("C:", 100 * gb, nukeOnDelete: 1, 1024).Loses(0));
        Assert.True(RecycleBinSettings.From("C:", 100 * gb, 0, 1024, noRecycleFiles: 1).Loses(1));
        // Zasada grupy (procent dysku) wygrywa z ustawieniem użytkownika.
        Assert.Equal(100 * gb / 100, RecycleBinSettings.From("C:", 100 * gb, 0, maxCapacityMb: 50_000, policySizePercent: 1).MaxBytes);
        // Nie znam ani limitu, ani wielkości dysku: nie straszymy.
        var unknown = RecycleBinSettings.From("C:", 0, null, null);
        Assert.Null(unknown.MaxBytes);
        Assert.False(unknown.Loses(long.MaxValue));

        var bin = new RecycleBinSettings("C:", false, 100);
        Assert.False(bin.Loses(100));
        Assert.True(bin.Loses(101));
    }
}
