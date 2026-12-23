using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Wiersz „Panelu synchronizacji”: zadanie z harmonogramem, jego terminy, ostatnie i najbliższe uruchomienie.
/// Wspólny dla Windows i Linuksa.
/// </summary>
public sealed class SyncPlanRow : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public required SyncJob Job { get; init; }

    bool _checked;
    /// <summary>Zaznaczone pole wyboru („Synchronizuj zaznaczone”).</summary>
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            PropertyChanged?.Invoke(this, new(nameof(Checked)));
        }
    }
    public string Name => Job.Name;
    /// <summary>Podgrupy jak w panelu: „Kopie › Dyski USB”.</summary>
    public string GroupText => (Job.Group ?? "").Replace("/", " › ");
    public string ModeText => SyncRunner.ModeName(Job.Mode);
    public string ScheduleText => Job.DescribeSchedules();

    /// <summary>Ostatnie uruchomienie dowolnego rodzaju - jego wynik pokazuje kolumna „Wynik”.</summary>
    public DateTime? LastRun { get; init; }
    public bool? LastOk { get; init; }
    /// <summary>Kod wyniku ostatniego uruchomienia (<see cref="SyncReport.StatusWord"/>); null w starszym statusie.</summary>
    public string? LastOutcome { get; init; }
    bool Held => LastOutcome == SyncReport.Held;
    public string LastSummary { get; init; } = "";
    /// <summary>Ostatnie uruchomienie ręczne (z panelu) i automatyczne (z harmonogramu), czas lokalny.</summary>
    public DateTime? LastManual { get; init; }
    public DateTime? LastScheduled { get; init; }
    public DateTime? NextRun { get; init; }
    /// <summary>Ostatnie udane uruchomienie (czas lokalny) i czy kopia jest nieaktualna (za długo bez sukcesu).</summary>
    public DateTime? LastSuccess { get; init; }
    public bool Stale { get; init; }
    public DateTime LastSuccessSort => LastSuccess ?? DateTime.MinValue;
    public string LastSuccessText => (Stale ? "⚠ " : "") + (LastSuccess is { } t ? Relative(t) : L.T("jeszcze nie"));

    /// <summary>Do sortowania: brak daty na końcu listy (rosnąco).</summary>
    public DateTime LastRunSort => LastRun ?? DateTime.MinValue;
    public DateTime LastManualSort => LastManual ?? DateTime.MinValue;
    public DateTime LastScheduledSort => LastScheduled ?? DateTime.MinValue;
    public DateTime NextRunSort => NextRun ?? DateTime.MaxValue;

    public string LastRunText => LastRun is { } t ? Relative(t) : L.T("jeszcze nie");
    public string LastManualText => LastManual is { } t ? Relative(t) : "-";
    public string LastScheduledText => LastScheduled is { } t ? Relative(t) : L.T("jeszcze nie");
    public string NextRunText => NextRun is { } t ? Relative(t)
        : Job.Schedules.Any(s => s.Kind == SyncScheduleKind.AtLogon) ? L.T("przy logowaniu") : "";
    /// <summary>Wąska kolumna „Wynik”: „wstrzymano” (pełne „wstrzymano (zabezpieczenie)” - historia i podpowiedź koloru).</summary>
    public string StatusText => Held ? L.T("wstrzymano") : LastOk switch
    {
        true => "OK",
        false => L.T("błędy"),
        null => "",
    };
    /// <summary>Do koloru i sortowania: „OK”, „ERR”, „HELD” (wstrzymano przez zabezpieczenie) albo pusty.</summary>
    public string StatusKey => Held ? "HELD" : LastOk switch { true => "OK", false => "ERR", null => "" };

    /// <summary>
    /// Czy nowa lista pokazuje to samo i dotyczy tych samych zadań: wtedy okno nie podmienia wierszy. Podmiana przy
    /// powrocie do okna gubiła kliknięcie w pole wyboru, a „Synchronizuj zaznaczone” szło bez tego zadania.
    /// </summary>
    public static bool Same(IReadOnlyList<SyncPlanRow> shown, IReadOnlyList<SyncPlanRow> now) =>
        shown.Count == now.Count && shown.Zip(now).All(p => ReferenceEquals(p.First.Job, p.Second.Job) && p.First._look == p.Second._look);

    /// <summary>Tekst wiersza z chwili utworzenia: zadanie zmienia się w miejscu, a „dziś” o północy staje się „wczoraj”.</summary>
    string _look = "";

    string Look() => string.Join("\n", Name, GroupText, ModeText, ScheduleText, LastRun?.Ticks, LastSummary, StatusKey,
        LastManualText, LastScheduledText, LastSuccessText, NextRunText);

    public static List<SyncPlanRow> For(IEnumerable<SyncJob> jobs, DateTime now)
    {
        var scheduled = jobs.Where(j => j.IsScheduled).ToList();
        // Status sprzed rozdzielenia na ręczne i automatyczne zna tylko ostatnie uruchomienie - brakującą datę
        // uzupełnia historia (wczytywana tylko wtedy, gdy jest potrzebna).
        List<SyncHistoryEntry>? history = null;
        DateTime? FromHistory(string jobId, bool sched)
        {
            history ??= SyncHistory.Load();
            return history.FirstOrDefault(e => e.JobId == jobId && e.Scheduled == sched)?.Started;
        }
        return scheduled.Select(j =>
        {
            var s = SyncRunner.LoadStatus(j);
            DateTime? manual = s?.LastManualUtc?.ToLocalTime(), auto = s?.LastScheduledUtc?.ToLocalTime();
            if (s != null && s.LastManualUtc == null && s.LastScheduledUtc == null)
            {
                manual = s.Scheduled ? FromHistory(j.Id, false) : s.LastRunUtc.ToLocalTime();
                auto = s.Scheduled ? s.LastRunUtc.ToLocalTime() : FromHistory(j.Id, true);
            }
            var row = new SyncPlanRow
            {
                Job = j,
                LastRun = s?.LastRunUtc.ToLocalTime(),
                LastOk = s?.Ok,
                LastOutcome = s?.Outcome,
                LastSummary = s?.Summary ?? "",
                LastManual = manual,
                LastScheduled = auto,
                NextRun = j.NextRun(now),
                LastSuccess = SyncFreshness.LastSuccessUtc(s)?.ToLocalTime(),
                Stale = SyncFreshness.IsStale(j, s, now.ToUniversalTime()),
            };
            row._look = row.Look();
            return row;
        }).ToList();
    }

    /// <summary>„dziś 21:00”, „jutro 06:00”, „wczoraj 12:15”, dalej pełna data.</summary>
    public static string Relative(DateTime t)
    {
        var today = DateTime.Today;
        var day = t.Date;
        string at = t.ToString("HH:mm");
        if (day == today) return L.T($"dziś {at}");
        if (day == today.AddDays(1)) return L.T($"jutro {at}");
        if (day == today.AddDays(-1)) return L.T($"wczoraj {at}");
        return t.ToString("yyyy-MM-dd HH:mm");
    }
}
