using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Odpowiedzi dysku potrzebne do narysowania paska i menu - bez czekania w wątku okna. Zawieszony udział sieciowy
/// potrafi trzymać <c>Directory.Exists</c> przez minuty, więc pytanie idzie do osobnego wątku, a okno dostaje
/// ostatnią znaną odpowiedź (<c>unknown</c>, gdy jeszcze żadnej nie było). Odczyt trwający dłużej niż
/// <see cref="Timeout"/> daje <c>stuck</c>. Gdy odpowiedź różni się od tej, którą dostało okno, przychodzi
/// <see cref="Changed"/> (na wątku w tle).
/// </summary>
public sealed class DiskProbe<T>(T unknown, T stuck)
{
    sealed class Entry
    {
        public T Value = default!, Given = default!;
        public bool Known, Running, Asked, Waiting;
        public int Run;
        public long ReadAt;
        public readonly ManualResetEventSlim Done = new(false);
    }

    readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    readonly object _gate = new();
    long _slowUntil;

    /// <summary>Tyle czeka się na pierwszą odpowiedź: lokalny dysk zdąża, więc nic nie mruga.</summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromMilliseconds(100);

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Młodszej odpowiedzi nie sprawdza się ponownie (przebudowa po <see cref="Changed"/> nie może zapętlić).</summary>
    public TimeSpan Refresh { get; init; } = TimeSpan.FromSeconds(1);

    public event Action? Changed;

    /// <summary>Czy <see cref="Get"/> zwraca już prawdziwą odpowiedź dysku (albo <c>stuck</c>), a nie <c>unknown</c>.</summary>
    public bool Known(string key)
    {
        lock (_gate) return _entries.TryGetValue(key, out var e) && e.Known;
    }

    public T Get(string key, Func<T> read)
    {
        Entry entry;
        bool wait;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var found)) _entries[key] = found = new Entry { Value = unknown };
            entry = found;
            if (!entry.Running && (!entry.Known || Environment.TickCount64 - entry.ReadAt >= Refresh.TotalMilliseconds))
                Start(entry, read);
            // Po jednym odczycie, który nie zdążył, kolejne przez chwilę nie czekają: 20 folderów z tego samego
            // zawieszonego udziału nie może dać 20 przerw.
            wait = entry.Waiting = !entry.Known && !entry.Asked && Environment.TickCount64 >= _slowUntil;
            entry.Asked = true;
            entry.Given = entry.Value;
        }
        if (wait && !entry.Done.Wait(Grace))
            lock (_gate) _slowUntil = Environment.TickCount64 + (long)Timeout.TotalMilliseconds;
        lock (_gate)
        {
            entry.Waiting = false;
            return entry.Given = entry.Value;
        }
    }

    /// <summary>Wywoływane pod blokadą.</summary>
    void Start(Entry entry, Func<T> read)
    {
        entry.Running = true;
        entry.Done.Reset();
        int run = ++entry.Run;
        // Osobny wątek, nie pula: zawieszony odczyt może w nim utknąć na dobre.
        new Thread(() =>
        {
            T result;
            try { result = read(); }
            catch { result = stuck; }
            Finish(entry, run, result, ended: true);
        }) { IsBackground = true, Name = "sonda dysku" }.Start();
        Task.Delay(Timeout).ContinueWith(_ => Finish(entry, run, stuck, ended: false), TaskScheduler.Default);
    }

    void Finish(Entry entry, int run, T value, bool ended)
    {
        bool changed;
        lock (_gate)
        {
            if (entry.Run != run || !entry.Running) return; // odczyt już się skończył (albo trwa nowszy)
            // Gdy Get jeszcze czeka na tę odpowiedź, sam ją odda. Pierwsza spóźniona odpowiedź też się liczy:
            // okno mogło narysować coś zastępczego (patrz Known).
            changed = !entry.Waiting && (!entry.Known || !EqualityComparer<T>.Default.Equals(entry.Given, value));
            entry.Value = value;
            entry.Known = true;
            if (ended)
            {
                entry.Running = false;
                entry.ReadAt = Environment.TickCount64;
                entry.Done.Set();
            }
        }
        if (changed) Changed?.Invoke();
    }
}

/// <summary>
/// Odczyt z limitem czasu dla kodu, który i tak działa w tle (lista dysków). Zawieszony udział nie może zabrać
/// z listy pozostałych, a jego odczyt nie jest zaczynany drugi raz, dopóki trwa (każdy to wątek w jądrze).
/// </summary>
public sealed class HungRead<T>
{
    readonly Dictionary<string, Task<T>> _pending = new(StringComparer.Ordinal);

    public TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(2);

    public bool TryRead(string key, Func<T> read, out T value)
    {
        value = default!;
        Task<T>? task;
        bool fresh = false;
        lock (_pending)
        {
            if (!_pending.TryGetValue(key, out task))
            {
                fresh = true;
                _pending[key] = task = Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }
        try
        {
            // Na odczyt, który już raz nie zdążył, czeka się tylko chwilę.
            if (!task.Wait(fresh ? Limit : TimeSpan.FromMilliseconds(100))) return false;
            value = task.Result;
        }
        catch (AggregateException)
        {
            lock (_pending) _pending.Remove(key);
            return false;
        }
        lock (_pending) _pending.Remove(key);
        return true;
    }
}

/// <summary>Czy folder jest - do rysowania pasków i menu (patrz <see cref="DiskProbe{T}"/>).</summary>
public static class FolderProbe
{
    public static readonly DiskProbe<bool> Shared = new(unknown: true, stuck: false);

    public static bool Exists(string? path) => !string.IsNullOrEmpty(path) && Shared.Get(path, () => Directory.Exists(path));
}

/// <summary>Czy ulubiony plik jest (oryginał, kopia, brak) - do rysowania panelu i menu.</summary>
public static class FavoriteProbe
{
    public static readonly DiskProbe<FavoriteSource> Shared = new(unknown: FavoriteSource.Original, stuck: FavoriteSource.Missing);

    static string Key(FavoriteFile fav) => fav.Path + "\n" + fav.CopyFile;

    public static FavoriteSource Source(FavoriteFile fav) => Shared.Get(Key(fav), () => FavoritesStore.SourceOf(fav));

    public static bool Known(FavoriteFile fav) => Shared.Known(Key(fav));

    /// <summary>Jak <see cref="FavoritesStore.Resolve"/>, ale bez czekania na dysk. Do rysowania, nie do działań.</summary>
    public static string? Resolve(FavoriteFile fav, out FavoriteSource source)
    {
        source = Source(fav);
        return source switch
        {
            FavoriteSource.Original => fav.Path,
            FavoriteSource.Backup => FavoritesStore.CopyPath(fav),
            _ => null,
        };
    }
}
