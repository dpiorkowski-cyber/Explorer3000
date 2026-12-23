using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Okno edycji zadania otwarte, gdy lista zadań się zmienia.</summary>
public sealed class SyncJobStoreTests
{
    [Fact]
    public void A_job_deleted_while_being_edited_does_not_come_back_on_save()
    {
        var job = new SyncJob { Name = "kopia" };
        var edited = new SyncJob { Id = job.Id, Name = "kopia 2" }; // okno edycji oddaje nowy obiekt
        var jobs = new List<SyncJob>();

        Assert.False(SyncRunner.Store(jobs, edited, isNew: false));
        Assert.Empty(jobs);

        Assert.True(SyncRunner.Store(jobs, edited, isNew: true)); // świadomie dodane z powrotem
        Assert.Same(edited, Assert.Single(jobs));
    }

    [Fact]
    public void A_job_replaced_in_the_meantime_is_updated_in_place_not_duplicated()
    {
        var other = new SyncJob { Name = "inne" };
        var first = new SyncJob { Name = "kopia" };
        var replaced = new SyncJob { Id = first.Id, Name = "kopia (drugie okno)" };
        var jobs = new List<SyncJob> { other, replaced };
        var edited = new SyncJob { Id = first.Id, Name = "kopia 2" };

        Assert.True(SyncRunner.Store(jobs, edited, isNew: false));
        Assert.Equal(new[] { other, edited }, jobs);
    }
}
