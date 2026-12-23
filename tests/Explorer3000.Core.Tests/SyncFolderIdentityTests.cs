using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Folder podmieniony w trakcie synchronizacji (odłączony dysk, inny pendrive pod tą samą literą). Na Windows program
/// sprawdzał tylko, czy folder istnieje, i pisał dalej do pustego - znalezione losową synchronizacją pod Wine.
/// </summary>
[Collection("SyncState")]
public sealed class SyncFolderIdentityTests : SyncTestBase
{
    [Theory]
    [InlineData(SyncMode.Mirror, 1)]
    [InlineData(SyncMode.Mirror, 2)]
    [InlineData(SyncMode.Update, 2)]
    [InlineData(SyncMode.TwoWay, 2)]
    public void Folder_swapped_during_the_run_stays_empty(SyncMode mode, int at)
    {
        var left = Directory.CreateDirectory(Path.Combine(Root, "lewa")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(Root, "prawa")).FullName;
        for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(left, $"plik{i}.txt"), "treść " + i);
        File.WriteAllText(Path.Combine(right, "stary.txt"), "stary");
        var job = new SyncJob { Id = "podmiana" + mode + at, Name = "podmiana", Mode = mode };
        job.Pairs.Add(new SyncPair { Left = left, Right = right });
        var plan = SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true));
        bool swapped = false;
        var result = SyncEngine.Execute(plan, new DeletingTrash(), new SyncFuzzProgress((at, () =>
        {
            Directory.Move(right, right + ".dysk");
            Directory.CreateDirectory(right);
            swapped = true;
        })));
        Assert.True(swapped);
        Assert.Empty(Directory.EnumerateFileSystemEntries(right));
        Assert.Equal(1, result.SafetyBlocks);
    }

    sealed class Last : IProgress<SyncProgress>
    {
        public SyncProgress? Value;
        public Action? Then;
        public void Report(SyncProgress value)
        {
            Value = value;
            if (value.ItemsDone >= 2 && Then is { } then)
            {
                Then = null;
                then();
            }
        }
    }

    /// <summary>Okno po odłączeniu dysku pokazywało pełne paski („10 z 10”) obok „skopiowano 2”.</summary>
    [Fact]
    public void Interrupted_run_ends_with_the_real_progress()
    {
        var left = Directory.CreateDirectory(Path.Combine(Root, "lewa")).FullName;
        var right = Directory.CreateDirectory(Path.Combine(Root, "prawa")).FullName;
        for (int i = 0; i < 10; i++) File.WriteAllText(Path.Combine(left, $"plik{i}.txt"), "treść");
        File.WriteAllText(Path.Combine(right, "stary.txt"), "stary");
        var job = new SyncJob { Id = "postep", Name = "postęp", Mode = SyncMode.Update };
        job.Pairs.Add(new SyncPair { Left = left, Right = right });
        var last = new Last { Then = () => { Directory.Move(right, right + ".dysk"); Directory.CreateDirectory(right); } };
        var result = SyncEngine.Execute(SyncEngine.Plan(job, new SyncPlanOptions(Interactive: true)), new DeletingTrash(), last);
        Assert.False(result.Ok);
        Assert.Equal(result.Copied, last.Value!.ItemsDone);
        Assert.Equal(result.Bytes, last.Value.BytesDone);
        Assert.Equal(10, last.Value.ItemsTotal);
    }

    [Fact]
    public void Folder_has_an_identity_on_every_system()
    {
        var a = Directory.CreateDirectory(Path.Combine(Root, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(Root, "b")).FullName;
        var id = SyncEngine.FolderId(a);
        Assert.NotNull(id);
        Assert.NotEqual((0UL, 0UL), id!.Value);
        Assert.Equal(id, SyncEngine.FolderId(a));
        Assert.Equal(id.Value.Dev, SyncEngine.FolderId(b)!.Value.Dev);
        Assert.NotEqual(id, SyncEngine.FolderId(b));
        Assert.Null(SyncEngine.FolderId(Path.Combine(Root, "nie ma")));
    }

    /// <summary>Wyrwany dysk daje najpierw błędy wejścia/wyjścia, a dopiero potem znika (całość: tools/gui-test/testy/E3K-04.sh).</summary>
    [Fact]
    public void Only_device_errors_make_the_run_wait_for_a_vanishing_disk()
    {
        Assert.Equal(!OperatingSystem.IsWindows(), SyncEngine.DiskFailure(new IOException("Input/output error", 5)));
        Assert.Equal(!OperatingSystem.IsWindows(), SyncEngine.DiskFailure(new IOException("No such device", 19)));
        Assert.False(SyncEngine.DiskFailure(new IOException("No space left on device", 28)));
        Assert.False(SyncEngine.DiskFailure(new UnauthorizedAccessException()));
    }

    [Fact]
    public void Unknown_identity_is_not_a_lost_disk()
    {
        Assert.True(SyncEngine.OtherDevice(null, 5));
        Assert.True(SyncEngine.OtherDevice((6, 1), 5));
        Assert.False(SyncEngine.OtherDevice((5, 1), 5));
        Assert.False(SyncEngine.OtherDevice((0, 0), 5));
        Assert.False(SyncEngine.OtherDevice((5, 1), 0));
    }
}
