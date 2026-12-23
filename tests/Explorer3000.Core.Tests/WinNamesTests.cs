using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// „proba.” i „F ” (z WSL albo Linuksa) obok „proba” i „F”: Windows obcina zakończenie, więc operacja na jednym
/// trafiała w drugi. Trwałe usunięcie „proba.” kasowało „proba”, a synchronizacja lustrzana - cały folder „F”.
/// Sprawdzane na Windows albo pod Wine.
/// </summary>
[Collection("SyncState")]
public sealed class WinNamesTests : SyncTestBase
{
    [Theory]
    [InlineData(@"C:\a\proba.", true)]
    [InlineData(@"C:\a\proba ", true)]
    [InlineData(@"C:\a.\proba", true)]
    [InlineData(@"C:\a\...", true)]
    [InlineData(@"C:\a\proba", false)]
    [InlineData(@"C:\a\.git\x.y", false)]
    [InlineData(@"C:\", false)]
    [InlineData(@"C:\a\..\b\.", false)]
    [InlineData(@"\\serwer\udział\x", false)]
    [InlineData(@"\\?\Volume{1}\proba.", false)]
    [InlineData("sftp://ja@serwer/a/proba.", false)]
    public void Rule(string path, bool bad) => Assert.Equal(bad, WinNames.EndsBadly(path));

    string Make(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Root, name)).FullName;
        Write(dir + @"\proba", "właściwy");
        Write(@"\\?\" + dir + @"\proba.", "z kropką");
        Directory.CreateDirectory(dir + @"\F");
        Write(dir + @"\F\w", "folder");
        Directory.CreateDirectory(@"\\?\" + dir + @"\F ");
        Write(@"\\?\" + dir + @"\F \w", "ze spacją");
        return dir;
    }

    static void Write(string path, string text)
    {
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    static void Untouched(string dir)
    {
        Assert.Equal("właściwy", File.ReadAllText(dir + @"\proba"));
        Assert.Equal("z kropką", File.ReadAllText(@"\\?\" + dir + @"\proba."));
        Assert.Equal("folder", File.ReadAllText(dir + @"\F\w"));
        Assert.True(File.Exists(@"\\?\" + dir + @"\F \w"));
    }

    [Fact]
    public void Delete_and_rename_refuse()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Make("a");
        Assert.Equal(2, PermanentDelete.Delete([dir + @"\proba.", dir + @"\F "]).Count);
        Assert.Throws<IOException>(() => PathUtil.Move(dir + @"\proba.", dir + @"\inna")); // także „do Kosza”
        Assert.Throws<IOException>(() => TreeDelete.Delete(dir + @"\F "));
        Assert.Single(Renamer.Apply([new RenameStep(dir + @"\proba.", dir + @"\inna")]).Errors);
        Untouched(dir);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Copy_and_move_refuse(bool move)
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Make("a");
        var to = Directory.CreateDirectory(Path.Combine(Root, "do")).FullName;
        Assert.Equal(2, Transfer.Execute(Transfer.Plan([dir + @"\proba.", dir + @"\F "], to, move, default), null, default).Errors.Count);
        Assert.Empty(Directory.EnumerateFileSystemEntries(to));
        Assert.Throws<IOException>(() => Transfer.Plan([dir + @"\proba"], dir + @"\F ", move, default));
        Untouched(dir);

        // Scalanie i kopia całego folderu: reszta idzie, te dwa zostają w źródle.
        if (move) Directory.CreateDirectory(to + @"\a");
        var whole = Transfer.Execute(Transfer.Plan([dir], to, move, default), null, default);
        Assert.Equal(2, whole.Errors.Count);
        Assert.Equal("właściwy", File.ReadAllText(to + @"\a\proba"));
        Assert.Equal("folder", File.ReadAllText(to + @"\a\F\w"));
        Assert.Equal("z kropką", File.ReadAllText(@"\\?\" + dir + @"\proba."));
        Assert.True(File.Exists(@"\\?\" + dir + @"\F \w"));
    }

    [Fact]
    public async Task Pack_skips_them_and_says_so()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Make("a");
        var warnings = await Archives.PackAsync([dir], Path.Combine(Root, "a.zip"), Archives.PackFormat.Zip, null, default);
        Assert.Equal(2, warnings.Count);
        Assert.Equal(["F", "proba"], Archives.List(Path.Combine(Root, "a.zip"), "a").Select(e => e.Name).Order());
    }

    [Theory]
    [InlineData(SyncMode.Mirror)]
    [InlineData(SyncMode.Update)]
    [InlineData(SyncMode.TwoWay)]
    [InlineData(SyncMode.Merge)]
    public void Sync_leaves_them_alone(SyncMode mode)
    {
        if (!OperatingSystem.IsWindows()) return;
        var right = Make("prawa");
        Directory.CreateDirectory(right + @"\G");
        Write(@"\\?\" + right + @"\G\x.", "jedyny");
        var left = Directory.CreateDirectory(Path.Combine(Root, "lewa")).FullName;
        Write(left + @"\proba", "właściwy");
        Directory.CreateDirectory(left + @"\F");
        Write(left + @"\F\w", "folder");
        var job = new SyncJob { Id = "nazwy" + mode, Name = "nazwy", Mode = mode };
        job.Pairs.Add(new SyncPair { Left = left, Right = right });
        for (int i = 0; i < 2; i++)
        {
            var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
            Assert.Equal(3, plan.Pairs[0].ScanErrors.Count);
            Run(plan);
            Untouched(right);
            Assert.True(File.Exists(@"\\?\" + right + @"\G\x."));
            Assert.Equal("właściwy", File.ReadAllText(left + @"\proba"));
            Assert.Equal("folder", File.ReadAllText(left + @"\F\w"));
        }
    }
}
