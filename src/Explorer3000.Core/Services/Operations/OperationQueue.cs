namespace Explorer3000.Services;

public enum OperationState
{
    /// <summary>Czeka, aż skończy się operacja na tym samym dysku (także wznowiona po wstrzymaniu).</summary>
    Waiting,
    Running,
    /// <summary>Wstrzymana przez użytkownika. Nie zajmuje dysku: następna może ruszyć.</summary>
    Paused,
    Finished,
}

/// <summary>
/// Kolejka operacji na plikach: na jednym dysku po kolei, na różnych naraz. Kolejność na liście to kolejność startu.
/// Wszystkie metody można wołać z dowolnego wątku.
/// </summary>
public sealed class OperationQueue
{
    readonly Lock _lock = new();
    readonly List<QueuedOperation> _items = new();

    /// <summary>Zmiana stanu albo kolejności. Przychodzi z wątku, który ją wywołał.</summary>
    public event Action? Changed;

    /// <summary>Niezakończone operacje w kolejności startu.</summary>
    public IReadOnlyList<QueuedOperation> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    /// <summary>
    /// Zgłasza operację. Praca zaczyna się po <see cref="QueuedOperation.WaitTurnAsync"/>, kończy ją Dispose.
    /// </summary>
    /// <param name="disks">Dyski, na które trzeba czekać (<see cref="PhysicalDisks.Limiting(IEnumerable{string})"/>).</param>
    /// <param name="cancel">Przerwanie, które działało już przed zgłoszeniem (liczenie danych); inaczej kolejka tworzy własne.</param>
    /// <param name="quick">Gotowa w chwilę (zmiana nazwy, klon, kilka małych plików): nie czeka na nikogo i nikt na nią.</param>
    /// <param name="canPause">False: po starcie już się nie zatrzyma, np. serwer zerwałby połączenie.</param>
    public QueuedOperation Add(string title, IReadOnlySet<string> disks, bool quick = false, CancellationTokenSource? cancel = null, bool canPause = true)
    {
        var op = new QueuedOperation(this, title, disks, quick, cancel ?? new CancellationTokenSource()) { CanPauseRunning = canPause };
        Change(() =>
        {
            _items.Add(op);
            return true;
        });
        return op;
    }

    /// <summary>Przesuwa operację o <paramref name="by"/> miejsc (ujemne: wcześniej).</summary>
    public void Move(QueuedOperation op, int by) => Change(() =>
    {
        int from = _items.IndexOf(op);
        if (from < 0) return false;
        int to = Math.Clamp(from + by, 0, _items.Count - 1);
        if (to == from) return false;
        _items.RemoveAt(from);
        _items.Insert(to, op);
        return true;
    });

    public void PauseAll()
    {
        foreach (var op in Items) op.Pause();
    }

    public void ResumeAll()
    {
        foreach (var op in Items) op.Resume();
    }

    internal void Pause(QueuedOperation op) => Change(() =>
    {
        if (op.State is not (OperationState.Running or OperationState.Waiting) || !op.CanPause) return false;
        op.State = OperationState.Paused;
        op.Now = false;
        op.Gate.Reset();
        return true;
    });

    /// <param name="now">Bez czekania na dysk zajęty przez inną operację.</param>
    internal void Resume(QueuedOperation op, bool now) => Change(() =>
    {
        if (op.State != OperationState.Paused && !(now && op.State == OperationState.Waiting)) return false;
        op.State = OperationState.Waiting;
        op.Now |= now;
        return true;
    });

    internal void Finish(QueuedOperation op) => Change(() =>
    {
        op.State = OperationState.Finished;
        return _items.Remove(op);
    });

    void Change(Func<bool> change)
    {
        lock (_lock)
        {
            if (!change()) return;
            // Zajęte dyski i te, na które czeka ktoś wcześniejszy: późniejsza operacja go nie wyprzedza.
            var taken = _items.Where(o => o is { State: OperationState.Running, Quick: false }).SelectMany(o => o.Disks).ToHashSet();
            foreach (var op in _items.Where(o => o.State == OperationState.Waiting))
            {
                if (op.Quick || op.Now || !op.Disks.Any(taken.Contains))
                {
                    op.State = OperationState.Running;
                    op.Start();
                }
                if (!op.Quick) taken.UnionWith(op.Disks);
            }
        }
        Changed?.Invoke();
    }
}

/// <summary>Jedna operacja w kolejce. Pracujący wątek woła <see cref="Checkpoint"/> co kawałek danych.</summary>
public sealed class QueuedOperation : IDisposable
{
    readonly OperationQueue _queue;
    readonly CancellationTokenSource _cancel;
    readonly TaskCompletionSource _turn = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal QueuedOperation(OperationQueue queue, string title, IReadOnlySet<string> disks, bool quick, CancellationTokenSource cancel)
    {
        _cancel = cancel;
        _queue = queue;
        Title = title;
        Disks = disks;
        Quick = quick;
    }

    public string Title { get; }
    public IReadOnlySet<string> Disks { get; }
    public bool Quick { get; }
    public OperationState State { get; internal set; } = OperationState.Waiting;
    /// <summary>Kiedyś już ruszyła: „czeka” oznacza wtedy dokończenie, nie start.</summary>
    public bool HasStarted => _turn.Task.IsCompleted;
    public CancellationToken Token => _cancel.Token;
    internal bool CanPauseRunning { get; init; } = true;
    public bool CanPause => CanPauseRunning || !HasStarted;

    internal bool Now;
    internal readonly ManualResetEventSlim Gate = new(false);

    /// <summary>Czeka na swoją kolej. Przerwana w tym czasie rzuca <see cref="OperationCanceledException"/>.</summary>
    public Task WaitTurnAsync() => _turn.Task.WaitAsync(Token);

    /// <summary>
    /// Zatrzymuje pracujący wątek, gdy operacja jest wstrzymana albo po wznowieniu czeka na dysk. Przerwana rzuca
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    public void Checkpoint()
    {
        if (!Gate.IsSet) Gate.Wait(Token);
        Token.ThrowIfCancellationRequested();
    }

    public void Pause() => _queue.Pause(this);
    public void Resume() => _queue.Resume(this, now: false);
    /// <summary>Rusza od razu, choć na tym samym dysku pracuje inna operacja.</summary>
    public void StartNow() => _queue.Resume(this, now: true);
    public void Cancel() => _cancel.Cancel();

    /// <summary>Pod blokadą kolejki: inaczej wstrzymanie w tej samej chwili zostałoby zgubione.</summary>
    internal void Start()
    {
        Gate.Set();
        _turn.TrySetResult();
    }

    /// <summary>Koniec pracy (udany albo nie): następna w kolejce może ruszyć.</summary>
    public void Dispose() => _queue.Finish(this);
}
