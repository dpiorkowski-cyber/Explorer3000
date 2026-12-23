using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

public sealed class SyncFreshnessTests
{
    static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
    static SyncJob Daily() => new() { Schedules = [new SyncSchedule { Kind = SyncScheduleKind.Daily }] };

    [Fact]
    public void Next_tracks_last_success()
    {
        var s1 = SyncStatus.Next(null, Now.AddDays(-3), ok: true, "", scheduled: true, "OK");
        var s2 = SyncStatus.Next(s1, Now.AddDays(-1), ok: false, "", scheduled: true, "błędy");
        Assert.Equal(Now.AddDays(-3), s2.LastSuccessUtc);
        var held = SyncStatus.Next(s2, Now, ok: false, "", scheduled: true, SyncReport.Held);
        Assert.Equal(Now.AddDays(-3), held.LastSuccessUtc);
    }

    [Fact]
    public void Legacy_status_success_from_last_runs()
    {
        var legacy = new SyncStatus { LastRunUtc = Now.AddDays(-1), Ok = true, Scheduled = true };
        Assert.Equal(Now.AddDays(-1), SyncFreshness.LastSuccessUtc(legacy));
        Assert.False(SyncFreshness.NeedsFirstPreview(legacy));
    }

    [Fact]
    public void Stale_by_schedule_and_explicit_days()
    {
        var ok3 = new SyncStatus { LastSuccessUtc = Now.AddDays(-3), LastRunUtc = Now.AddDays(-3), Ok = true };
        Assert.True(SyncFreshness.IsStale(Daily(), ok3, Now));                              // codziennie: 2 dni
        Assert.False(SyncFreshness.IsStale(new SyncJob { Schedules = [new SyncSchedule { Kind = SyncScheduleKind.Weekly }] }, ok3, Now));
        Assert.False(SyncFreshness.IsStale(new SyncJob(), ok3, Now));                        // bez harmonogramu: bez ostrzeżeń
        Assert.True(SyncFreshness.IsStale(new SyncJob { StaleAfterDays = 1 }, ok3, Now));     // własny próg
        Assert.False(SyncFreshness.IsStale(Daily(), null, Now));                             // jeszcze nie biegło
        var never = Daily();
        never.CreatedUtc = Now.AddDays(-1);
        Assert.False(SyncFreshness.IsStale(never, null, Now));                               // nowe zadanie: ma 2 dni
        never.CreatedUtc = Now.AddDays(-3);
        Assert.True(SyncFreshness.IsStale(never, null, Now));                                // harmonogram nigdy nie ruszył
        never.Schedules.Clear();
        Assert.False(SyncFreshness.IsStale(never, null, Now));                               // tylko ręcznie
        Assert.True(SyncFreshness.IsStale(Daily(), new SyncStatus { LastRunUtc = Now, Ok = false, Outcome = "błędy", LastScheduledUtc = Now, LastScheduledOk = false }, Now));
    }

    [Fact]
    public void First_preview_required_until_manual_run()
    {
        Assert.True(SyncFreshness.NeedsFirstPreview(null));
        var heldOnly = SyncStatus.Next(null, Now, ok: false, "", scheduled: true, SyncReport.Held);
        Assert.True(SyncFreshness.NeedsFirstPreview(heldOnly));
        var manual = SyncStatus.Next(heldOnly, Now, ok: false, "", scheduled: false, "błędy");
        Assert.False(SyncFreshness.NeedsFirstPreview(manual));
    }
}
