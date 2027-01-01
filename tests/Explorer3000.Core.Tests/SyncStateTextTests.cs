using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Druga linia wiersza w panelu: stan zadania słowami i to, czy wymaga działania.</summary>
public sealed class SyncStateTextTests
{
    static readonly DateTime Now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Local);

    static SyncJob Job(bool scheduled)
    {
        var job = new SyncJob { Name = "Dokumenty" };
        if (scheduled) job.Schedules.Add(new SyncSchedule { Kind = SyncScheduleKind.Daily, Time = "21:00" });
        return job;
    }

    static SyncStatus Run(DateTime local, string outcome = "OK", DateTime? success = null) => new()
    {
        LastRunUtc = local.ToUniversalTime(), Ok = outcome == "OK", Outcome = outcome, LastManualUtc = local.ToUniversalTime(),
        LastSuccessUtc = (success ?? (outcome == "OK" ? local : null))?.ToUniversalTime(),
    };

    static (string, SyncStateKind) Of(bool scheduled, SyncStatus? s)
    {
        var t = SyncStateText.Of(Job(scheduled), s, Now.ToUniversalTime());
        return (t.Text, t.Kind);
    }

    [Fact]
    public void Last_run_is_told_in_words()
    {
        var yesterday = new DateTime(2026, 12, 29, 21, 0, 0, DateTimeKind.Local);
        Assert.Equal(("wczoraj 21:00, bez błędów", SyncStateKind.Plain), Of(true, Run(yesterday)));
        Assert.Equal(("dziś 08:05, z błędami", SyncStateKind.Bad), Of(false, Run(Now.Date.AddHours(8).AddMinutes(5), "błędy")));
        Assert.Equal(("28.12 21:00, wstrzymana", SyncStateKind.Warning), Of(false, Run(yesterday.AddDays(-1), SyncReport.Held)));
        Assert.Equal(("29.12.2025, bez błędów", SyncStateKind.Plain), Of(false, Run(yesterday.AddYears(-1))));
    }

    [Fact]
    public void Copy_that_is_too_old_is_red_and_says_for_how_long()
    {
        var good = Now.AddDays(-9).AddHours(-1);
        Assert.Equal(("nieudana od 9 dni", SyncStateKind.Bad), Of(true, Run(Now.AddHours(-3), "błędy", good)));
        Assert.Equal(("nie ruszyła od 9 dni", SyncStateKind.Bad), Of(true, Run(good)));
        Assert.Equal(("ani razu się nie udała", SyncStateKind.Bad), Of(true, Run(Now.AddHours(-3), "błędy")));
    }

    [Fact]
    public void Job_that_never_ran_says_what_it_waits_for()
    {
        Assert.Equal(("tylko ręcznie", SyncStateKind.Plain), Of(false, null));
        Assert.Equal(("czeka, kliknij ▶", SyncStateKind.Warning), Of(true, null));
    }

    [Fact]
    public void System_timer_uses_the_same_words()
    {
        SystemTimer T(string result, string active = "") => new() { Unit = "etc.timer", ExitTime = Now.AddHours(-2), Result = result, ActiveState = active };
        Assert.Equal(new SyncStateText("dziś 10:00, bez błędów", SyncStateKind.Plain), SyncStateText.Of(T("success"), Now));
        Assert.Equal(new SyncStateText("dziś 10:00, z błędami", SyncStateKind.Bad), SyncStateText.Of(T("exit-code"), Now));
        Assert.Equal(new SyncStateText("trwa", SyncStateKind.Plain), SyncStateText.Of(T("success", "activating"), Now));
    }
}
