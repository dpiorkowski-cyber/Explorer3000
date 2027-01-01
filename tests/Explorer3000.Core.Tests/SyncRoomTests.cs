using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Podgląd synchronizacji: ile miejsca potrzeba i w jakiej kolejności stoją zmiany.</summary>
public sealed class SyncRoomTests
{
    const long GB = 1L << 30;

    static SyncAction Action(SyncActionKind kind, string name, long bytes = 0, int day = 1) =>
        new(kind, name, kind == SyncActionKind.CreateDirRight, bytes, Overwrite: false) { Modified = new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc) };

    static SyncPlan Plan(params (string Left, string Right, SyncAction[] Actions)[] pairs)
    {
        var plan = new SyncPlan { Job = new SyncJob { Mode = SyncMode.Mirror } };
        foreach (var (left, right, actions) in pairs)
        {
            var p = new SyncPairPlan { Pair = new SyncPair { Left = left, Right = right } };
            p.Actions.AddRange(actions);
            plan.Pairs.Add(p);
        }
        return plan;
    }

    [Fact]
    public void Two_folders_on_one_drive_need_the_sum_and_the_tightest_drive_is_first()
    {
        var plan = Plan(
            ("/a", "/usb/a", [Action(SyncActionKind.CopyToRight, "1", 3 * GB), Action(SyncActionKind.DeleteRight, "x", 50 * GB)]),
            ("/b", "/usb/b", [Action(SyncActionKind.CopyToRight, "2", 4 * GB)]),
            ("/c", "/chmura/c", [Action(SyncActionKind.CopyToRight, "3", GB)]),
            ("/d", "/nas/d", [Action(SyncActionKind.CopyToRight, "4", GB)]));
        var rooms = SyncRoom.Of(plan, f => f.StartsWith("/usb") ? 5 * GB : f.StartsWith("/nas") ? 100 * GB : null, f => f.Split('/')[1]);

        Assert.Equal([("/usb/a", 7 * GB, (long?)(5 * GB)), ("/nas/d", GB, 100 * GB), ("/chmura/c", GB, null)], rooms.Select(r => (r.Folder, r.Need, r.Free)));
        Assert.True(rooms[0].Short);
        Assert.StartsWith("Za mało miejsca", rooms[0].Text);
        Assert.EndsWith("nie wiadomo", rooms[2].Text);
    }

    [Fact]
    public void Nothing_to_copy_needs_no_space() =>
        Assert.Empty(SyncRoom.Of(Plan(("/a", "/b", [Action(SyncActionKind.DeleteRight, "x", GB)]))));

    [Fact]
    public void Deleting_stands_at_the_top_of_the_list()
    {
        var rows = SyncPreview.Sorted(SyncPreview.Rows(Plan(("/a", "/b",
        [
            Action(SyncActionKind.CopyToRight, "nowy", 1, 20), Action(SyncActionKind.CreateDirRight, "folder"), Action(SyncActionKind.DeleteRight, "stary", 1, 2),
            Action(SyncActionKind.CopyToRight, "nowszy", 1, 25), Action(SyncActionKind.DeleteRight, "mniej stary", 1, 5),
        ]))));
        Assert.Equal(["mniej stary", "stary", "nowszy", "nowy", "folder"], rows.Select(r => r.Name));
        Assert.Equal("Usuń", rows[0].Action);
    }
}
