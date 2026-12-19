using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

[Collection("SyncState")]
public sealed class SyncVerificationTests : SyncTestBase
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 5)]
    [InlineData(20, 20)]
    [InlineData(100, 20)]
    [InlineData(1000, 50)]
    [InlineData(1001, 51)]
    [InlineData(100000, 500)]
    public void Sample_size_is_5_percent_between_20_and_500(int copied, int expected) =>
        Assert.Equal(expected, SyncVerification.SampleSize(copied));

    [Fact]
    public void Sample_is_deterministic_with_seed_distinct_and_in_order()
    {
        var items = Enumerable.Range(0, 1000).ToList();
        var a = SyncVerification.Pick(items, SyncVerify.Sample, new Random(7));
        var b = SyncVerification.Pick(items, SyncVerify.Sample, new Random(7));
        var c = SyncVerification.Pick(items, SyncVerify.Sample, new Random(8));
        Assert.Equal(50, a.Count);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(a.Distinct().Count(), a.Count);
        Assert.Equal(a.Order(), a);
        Assert.Equal(items, SyncVerification.Pick(items, SyncVerify.Full, new Random(1)));
        Assert.Empty(SyncVerification.Pick(items, SyncVerify.Off, new Random(1)));
    }

    [Fact]
    public void Same_content_compares_sha256()
    {
        var d = Dir("pliki");
        string F(string n, string t) { var p = Path.Combine(d, n); File.WriteAllText(p, t); return p; }
        var a = F("a", "zawartość");
        var b = F("b", "zawartość");
        var c = F("c", "zawartość!"); // inny rozmiar
        var e = F("e", "zawartośź"); // ten sam rozmiar, inna treść
        Assert.True(SyncVerification.SameContent(a, b));
        Assert.False(SyncVerification.SameContent(a, c));
        Assert.False(SyncVerification.SameContent(a, e));
    }

    [Fact]
    public void Mismatch_after_copy_is_an_error_in_the_run()
    {
        var src = Dir("zrodlo", 3);
        var dst = Dir("kopia");
        var job = Job(src, dst);
        job.Verify = SyncVerify.Full;
        var copies = Directory.GetFiles(src).Select(f => new SyncVerification.Copy(f, Path.Combine(dst, Path.GetFileName(f)), false, false)).ToList();
        foreach (var c in copies) File.Copy(c.Src, c.Dst);
        File.WriteAllText(copies[1].Dst, "zepsute!!!!!"); // inna zawartość, ten sam plik
        var result = new SyncResult();
        var seen = new List<string>();
        SyncVerification.AfterCopy(job, copies, result, seen.Add, CancellationToken.None, new Random(1));
        Assert.Equal(3, seen.Count);
        var err = Assert.Single(result.Errors);
        Assert.Contains("różna zawartość", err);
        Assert.False(result.Ok);
        Assert.Equal("błędy", SyncReport.StatusWord(result));
    }

    [Fact]
    public void Engine_verifies_copies_and_reports_ok()
    {
        var src = Dir("zrodlo", 30);
        var dst = Dir("kopia");
        var job = Job(src, dst);
        job.Verify = SyncVerify.Sample;
        var result = Run(SyncEngine.Plan(job, SyncPlanOptions.Unattended));
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Contains(result.Log, l => l.Action.Contains("zgodnych 20 z 20"));
    }

    [Fact]
    public void Remote_target_skips_verification()
    {
        var job = Job("/a", "sftp://ja@serwer/kopie");
        job.Verify = SyncVerify.Full;
        var result = new SyncResult();
        SyncVerification.AfterCopy(job, new[] { new SyncVerification.Copy("/a/x", "sftp://ja@serwer/kopie/x", false, true) }, result, _ => { }, CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Contains(result.Log, l => l.Action == "Weryfikacja pominięta (zdalny cel)");
    }
}
