using Explorer3000.Services;
using Xunit;

namespace Explorer3000.Core.Tests;

public class OperationQueueTests
{
    static readonly IReadOnlySet<string> A = new HashSet<string> { "a" }, B = new HashSet<string> { "b" }, AB = new HashSet<string> { "a", "b" };

    [Fact]
    public async Task Transfer_that_cannot_stop_is_left_out_of_pausing()
    {
        var queue = new OperationQueue();
        using var server = queue.Add("serwer", new HashSet<string> { "server:nas" }, canPause: false);
        using var next = queue.Add("następna", new HashSet<string> { "server:nas" }, canPause: false);
        await server.WaitTurnAsync();
        Assert.False(server.CanPause);
        Assert.True(next.CanPause); // jeszcze nie ruszyła
        queue.PauseAll();
        Assert.Equal((OperationState.Running, OperationState.Paused), (server.State, next.State));
        server.Dispose();
        Assert.False(next.HasStarted);
        queue.ResumeAll();
        await next.WaitTurnAsync();
    }

    [Fact]
    public void Same_disk_waits_different_disk_does_not()
    {
        var q = new OperationQueue();
        var first = q.Add("1", A);
        var second = q.Add("2", A);
        var other = q.Add("3", B);
        Assert.Equal(OperationState.Running, first.State);
        Assert.Equal(OperationState.Waiting, second.State);
        Assert.Equal(OperationState.Running, other.State);
        Assert.False(second.WaitTurnAsync().IsCompleted);
        first.Dispose();
        Assert.Equal(OperationState.Running, second.State);
        Assert.True(second.WaitTurnAsync().IsCompletedSuccessfully);
        Assert.Equal([second, other], q.Items);
    }

    [Fact]
    public void Later_operation_does_not_overtake_one_waiting_for_the_same_disk()
    {
        var q = new OperationQueue();
        using var running = q.Add("1", A);
        var both = q.Add("2", AB);
        var later = q.Add("3", B);
        Assert.Equal(OperationState.Waiting, later.State);
        running.Dispose();
        Assert.Equal(OperationState.Running, both.State);
        Assert.Equal(OperationState.Waiting, later.State);
        both.Dispose();
        Assert.Equal(OperationState.Running, later.State);
    }

    [Fact]
    public void Quick_operation_neither_waits_nor_blocks()
    {
        var q = new OperationQueue();
        using var big = q.Add("1", A);
        using var quick = q.Add("2", A, quick: true);
        Assert.Equal(OperationState.Running, quick.State);
        big.Dispose();
        using var next = q.Add("3", A);
        Assert.Equal(OperationState.Running, next.State);
    }

    [Fact]
    public void Paused_operation_gives_the_disk_away_and_waits_for_it_after_resume()
    {
        var q = new OperationQueue();
        var first = q.Add("1", A);
        var second = q.Add("2", A);
        first.Pause();
        Assert.Equal(OperationState.Paused, first.State);
        Assert.Equal(OperationState.Running, second.State);
        first.Resume();
        Assert.Equal(OperationState.Waiting, first.State);
        Assert.True(first.HasStarted);
        second.Dispose();
        Assert.Equal(OperationState.Running, first.State);
    }

    [Fact]
    public async Task Pause_stops_the_worker_and_resume_lets_it_go_on()
    {
        var q = new OperationQueue();
        using var op = q.Add("1", A);
        op.Checkpoint();
        op.Pause();
        var worker = Task.Factory.StartNew(op.Checkpoint, TaskCreationOptions.LongRunning);
        Assert.NotSame(worker, await Task.WhenAny(worker, Task.Delay(100)));
        op.Resume();
        await worker;
    }

    [Fact]
    public async Task Cancel_wakes_a_paused_worker_and_a_waiting_start()
    {
        var q = new OperationQueue();
        using var first = q.Add("1", A);
        using var second = q.Add("2", A);
        first.Pause();
        second.Pause();
        var worker = Task.Factory.StartNew(first.Checkpoint, TaskCreationOptions.LongRunning);
        var turn = second.WaitTurnAsync();
        first.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => worker);
        using var third = q.Add("3", A);
        Assert.Equal(OperationState.Running, third.State);
        using var fourth = q.Add("4", A);
        fourth.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(fourth.WaitTurnAsync);
        Assert.True(turn.IsCompletedSuccessfully); // ruszyła, gdy pierwsza oddała dysk
    }

    [Fact]
    public void Order_can_be_changed()
    {
        var q = new OperationQueue();
        var a = q.Add("1", A);
        var b = q.Add("2", A);
        var c = q.Add("3", A);
        q.Move(c, -1);
        Assert.Equal([a, c, b], q.Items);
        q.Move(c, -10);
        Assert.Equal([c, a, b], q.Items);
        a.Dispose();
        Assert.Equal(OperationState.Running, c.State);
        Assert.Equal(OperationState.Waiting, b.State);
        q.Move(b, 5); // już na końcu
        Assert.Equal([c, b], q.Items);
    }

    [Fact]
    public void Start_now_does_not_wait_for_the_disk()
    {
        var q = new OperationQueue();
        var a = q.Add("1", A);
        var b = q.Add("2", A);
        b.StartNow();
        Assert.Equal(OperationState.Running, a.State);
        Assert.Equal(OperationState.Running, b.State);
        // Jednorazowo: po wstrzymaniu znów czeka na swoją kolej.
        b.Pause();
        b.Resume();
        Assert.Equal(OperationState.Waiting, b.State);
    }

    [Fact]
    public void Pause_all_and_resume_all_keep_the_order()
    {
        var q = new OperationQueue();
        var a = q.Add("1", A);
        var b = q.Add("2", A);
        q.PauseAll();
        Assert.All(q.Items, o => Assert.Equal(OperationState.Paused, o.State));
        q.ResumeAll();
        Assert.Equal(OperationState.Running, a.State);
        Assert.Equal(OperationState.Waiting, b.State);
    }
}

public class PhysicalDisksTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-dyski").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>Dysk (albo partycja, gdy podano rodzica) jak w /sys: prawdziwe foldery w devices, dowiązania w class.</summary>
    void Device(string name, string bus, string? parent = null, bool rotational = false, string[]? slaves = null)
    {
        var real = Path.Combine(_dir, "devices", bus, parent ?? "", name);
        Directory.CreateDirectory(real);
        if (parent != null) File.WriteAllText(Path.Combine(real, "partition"), "1");
        else
        {
            Directory.CreateDirectory(Path.Combine(real, "queue"));
            File.WriteAllText(Path.Combine(real, "queue", "rotational"), rotational ? "1\n" : "0\n");
            Directory.CreateDirectory(Path.Combine(real, "slaves"));
            foreach (var s in slaves ?? []) Directory.CreateDirectory(Path.Combine(real, "slaves", s));
        }
        Directory.CreateDirectory(Path.Combine(_dir, "block"));
        Directory.CreateSymbolicLink(Path.Combine(_dir, "block", name), real);
    }

    string[] Of(params string[] paths)
    {
        var mounts = new[]
        {
            new MountLine("/dev/dm-0", "/", "btrfs", ""),
            new MountLine("/dev/nvme0n1p1", "/boot", "vfat", ""),
            new MountLine("/dev/sda1", "/run/media/ola/A", "ext4", ""),
            new MountLine("/dev/sda2", "/run/media/ola/B", "ext4", ""),
            new MountLine("/dev/sdb1", "/mnt/dysk", "ext4", ""),
            new MountLine("nas:/filmy", "/mnt/filmy", "nfs4", ""),
            new MountLine("//nas/zdjecia", "/mnt/zdjecia", "cifs", ""),
        };
        return PhysicalDisks.Limiting(paths, mounts, Path.Combine(_dir, "block")).Order().ToArray();
    }

    [Fact]
    public void Slow_disk_decides_and_partitions_are_one_disk()
    {
        if (!OperatingSystem.IsLinux()) return;
        Device("nvme0n1", "pci0/nvme");
        Device("nvme0n1p1", "pci0/nvme", "nvme0n1");
        Device("nvme0n1p2", "pci0/nvme", "nvme0n1");
        Device("dm-0", "virtual", slaves: ["nvme0n1p2"]);
        Device("sda", "pci0/usb1/host6");
        Device("sda1", "pci0/usb1/host6", "sda");
        Device("sda2", "pci0/usb1/host6", "sda");
        Device("sdb", "pci0/ata1", rotational: true);
        Device("sdb1", "pci0/ata1", "sdb");

        Assert.Equal(["nvme0n1"], Of("/home/ola/x", "/boot/y")); // LUKS i zwykła partycja tego samego dysku
        Assert.Equal(["sda"], Of("/home/ola/x", "/run/media/ola/A/x"));
        Assert.Equal(["sda"], Of("/run/media/ola/A/x", "/run/media/ola/B/x"));
        Assert.Equal(["sda", "sdb"], Of("/run/media/ola/A/x", "/mnt/dysk/x"));
        Assert.Equal(["server:nas"], Of("/home/ola/x", "/mnt/filmy/x", "/mnt/zdjecia/y"));
        Assert.Equal(["server:nas"], Of("/home/ola/x", "sftp://jan@nas:22/dane", "/mnt/filmy/x"));
    }

    [Fact]
    public void Real_paths_have_a_disk()
    {
        Assert.Single(PhysicalDisks.Limiting([_dir, Path.Combine(_dir, "nie", "ma")]));
    }
}
