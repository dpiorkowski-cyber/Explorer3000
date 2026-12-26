namespace Explorer3000.Services;

/// <summary>
/// Jak <see cref="Progress{T}"/>, ale okno dostaje tylko najświeższy stan. Kopiowanie tysięcy małych plików zgłasza każdy
/// z nich: gdy wszystkie zgłoszenia czekają w kolejce okna, to ono zajmuje się samym rysowaniem i przestaje odpowiadać.
/// </summary>
public sealed class LatestProgress<T> : IProgress<T>
{
    readonly Action<T> _show;
    readonly SynchronizationContext _context = SynchronizationContext.Current ?? new SynchronizationContext();
    readonly Lock _lock = new();
    T _latest = default!;
    bool _waiting;

    /// <param name="show">Wywoływane tam, gdzie powstał obiekt (wątek okna).</param>
    public LatestProgress(Action<T> show) => _show = show;

    public void Report(T value)
    {
        lock (_lock)
        {
            _latest = value;
            if (_waiting) return;
            _waiting = true;
        }
        _context.Post(_ => Show(), null);
    }

    void Show()
    {
        T value;
        lock (_lock)
        {
            value = _latest;
            _waiting = false;
        }
        _show(value);
    }
}
