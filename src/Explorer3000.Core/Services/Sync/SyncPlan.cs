using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Wiersz „Panelu synchronizacji”: zadanie z harmonogramem, jego terminy, ostatnie i najbliższe uruchomienie.
/// Wspólny dla Windows i Linuksa.
/// </summary>
public sealed class SyncPlanRow
{
    public required SyncJob Job { get; init; }
    public string Name => Job.Name;
    public string GroupText => Job.Group ?? "";
    public string ModeText => SyncRunner.ModeName(Job.Mode);
    public string ScheduleText => Job.DescribeSchedules();

    public DateTime? LastRun { get; init; }
    public bool? LastOk { get; init; }
    public string LastSummary { get; init; } = "";
    public DateTime? NextRun { get; init; }

    /// <summary>Do sortowania: brak daty na końcu listy (rosnąco).</summary>
    public DateTime LastRunSort => LastRun ?? DateTime.MinValue;
    public DateTime NextRunSort => NextRun ?? DateTime.MaxValue;

    public string LastRunText => LastRun is { } t ? Relative(t) : "jeszcze nie";
    public string NextRunText => NextRun is { } t ? Relative(t)
        : Job.Schedules.Any(s => s.Kind == SyncScheduleKind.AtLogon) ? "przy logowaniu" : "";
    public string StatusText => LastOk switch
    {
        true => "OK",
        false => "błędy",
        null => "",
    };
    public string StatusKey => LastOk switch { true => "OK", false => "ERR", null => "" };

    public static List<SyncPlanRow> For(IEnumerable<SyncJob> jobs, DateTime now) => jobs
        .Where(j => j.IsScheduled)
        .Select(j =>
        {
            var s = SyncRunner.LoadStatus(j);
            return new SyncPlanRow
            {
                Job = j,
                LastRun = s?.LastRunUtc.ToLocalTime(),
                LastOk = s?.Ok,
                LastSummary = s?.Summary ?? "",
                NextRun = j.NextRun(now),
            };
        })
        .ToList();

    /// <summary>„dziś 21:00”, „jutro 06:00”, „wczoraj 12:15”, dalej pełna data.</summary>
    public static string Relative(DateTime t)
    {
        var today = DateTime.Today;
        var day = t.Date;
        string at = t.ToString("HH:mm");
        if (day == today) return "dziś " + at;
        if (day == today.AddDays(1)) return "jutro " + at;
        if (day == today.AddDays(-1)) return "wczoraj " + at;
        return t.ToString("yyyy-MM-dd HH:mm");
    }
}
