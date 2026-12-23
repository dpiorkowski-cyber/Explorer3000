using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Plik z datą spoza zakresu .NET (rok ponad 9999): jeden taki wśród innych zatrzymywał kopiowanie z konfliktem,
/// pakowanie, porównanie folderów i okno wyboru folderu, a synchronizacja go pomijała (z błędem odczytu).
/// </summary>
[Collection("SyncState")]
public sealed class FileDateTests : SyncTestBase
{
    /// <summary>Folder „F” z plikiem „daleki” (rok ponad 11000) i zwykłym „z”; null - dysk nie przyjmuje takiej daty (ext4).</summary>
    string? Folder(string name)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/touch")) return null;
        var dir = Path.Combine(Root, name);
        Directory.CreateDirectory(Path.Combine(dir, "F"));
        File.WriteAllText(Path.Combine(dir, "F", "z"), "z");
        var far = Path.Combine(dir, "F", "daleki");
        File.WriteAllText(far, "daleki");
        System.Diagnostics.Process.Start("/usr/bin/touch", new[] { "-d", "@300000000000", far }).WaitForExit();
        try { _ = File.GetLastWriteTimeUtc(far); return null; }
        catch (ArgumentOutOfRangeException) { return dir; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copy_and_move_with_a_conflict(bool move)
    {
        if (Folder("z") is not { } from) return;
        var to = Path.Combine(Root, "do");
        Directory.CreateDirectory(Path.Combine(to, "F"));
        File.WriteAllText(Path.Combine(to, "F", "daleki"), "poprzedni");

        var plan = Transfer.Plan(new[] { Path.Combine(from, "F") }, to, move, default);
        var step = Assert.Single(plan.Steps, s => s.IsConflict);
        Assert.Equal(ConflictChoice.Skip, step.Choice); // nieprawidłowa data nie jest „nowsza”
        step.Choice = ConflictChoice.Replace;
        var result = Transfer.Execute(plan, null, default);

        Assert.Empty(result.Errors);
        Assert.Equal("daleki", File.ReadAllText(Path.Combine(to, "F", "daleki")));
        Assert.Equal("z", File.ReadAllText(Path.Combine(to, "F", "z")));
        Assert.Equal(move, !Directory.Exists(Path.Combine(from, "F")));
    }

    [Theory]
    [InlineData(Archives.PackFormat.Zip)]
    [InlineData(Archives.PackFormat.TarGz)]
    public async Task Pack(Archives.PackFormat format)
    {
        if (Folder("z") is not { } from) return;
        var archive = Path.Combine(Root, format == Archives.PackFormat.Zip ? "a.zip" : "a.tar.gz");
        await Archives.PackAsync(new[] { Path.Combine(from, "F") }, archive, format, null, default);
        Assert.Equal(["daleki", "z"], Archives.List(archive, "F").Select(e => e.Name).Order());
    }

    [Theory]
    [InlineData(SyncMode.Mirror)]
    [InlineData(SyncMode.Update)]
    [InlineData(SyncMode.TwoWay)]
    [InlineData(SyncMode.Merge)]
    public void Sync_copies_it_once(SyncMode mode)
    {
        if (Folder("z") is not { } left) return;
        var right = Path.Combine(Root, "kopia");
        Directory.CreateDirectory(right);
        var job = new SyncJob { Id = "daty" + mode, Name = "daty", Mode = mode };
        job.Pairs.Add(new SyncPair { Left = left, Right = right });

        var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
        Assert.Empty(plan.Pairs[0].ScanErrors);
        Assert.Empty(Run(plan).Errors);
        Assert.Equal("daleki", File.ReadAllText(Path.Combine(right, "F", "daleki")));

        Assert.False(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)).HasChanges);
    }

    [Fact]
    public async Task Compare_and_folder_picker()
    {
        if (Folder("z") is not { } left) return;
        var right = Path.Combine(Root, "drugi");
        Directory.CreateDirectory(Path.Combine(right, "F"));
        File.WriteAllText(Path.Combine(right, "F", "daleki"), "daleki i inny");
        var compared = FolderCompare.Compare(left, right, deep: false);
        Assert.False(compared.Identical);
        Assert.Empty(compared.Errors);

        var listed = await FolderPicker.ListAsync(Path.Combine(left, "F"), showHidden: true, includeFiles: true, default);
        Assert.Equal(["daleki", "z"], listed.Select(f => f.Name));
    }

    /// <summary>Przy samych konfliktach tytuł podglądu brzmiał „Foldery są zsynchronizowane”.</summary>
    [Fact]
    public void Preview_title_with_only_conflicts()
    {
        var (left, right) = (Path.Combine(Root, "l"), Path.Combine(Root, "p"));
        Directory.CreateDirectory(Path.Combine(left, "x"));
        Directory.CreateDirectory(right);
        File.WriteAllText(Path.Combine(right, "x"), "plik");
        var job = new SyncJob { Id = "tytul", Name = "tytuł", Mode = SyncMode.Update };
        job.Pairs.Add(new SyncPair { Left = left, Right = right });
        var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
        Assert.False(plan.HasChanges);
        Assert.Contains("konflikty", SyncPreview.IdleTitle(plan));
    }
}
