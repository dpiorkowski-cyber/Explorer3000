namespace Explorer3000.Services.Sync;

/// <summary>
/// Prędkość i czas do końca dla okna postępu (jak w FreeFileSync): próbki co ok. pół sekundy,
/// prędkość z ostatnich kilku sekund, historia prędkości do dwóch wykresów (bajty/s i elementy/s).
/// </summary>
public sealed class SyncSpeedMeter
{
    /// <summary>Z ilu ostatnich sekund liczona jest bieżąca prędkość.</summary>
    public double WindowSeconds { get; init; } = 5;
    /// <summary>Ile punktów historii trzyma każdy wykres (starsze są uśredniane parami, więc wykres obejmuje całe uruchomienie).</summary>
    public int MaxPoints { get; init; } = 120;

    readonly List<(double T, long Bytes, int Items)> _samples = new();
    readonly List<double> _byteRates = new();
    readonly List<double> _itemRates = new();

    public double BytesPerSecond { get; private set; }
    public double ItemsPerSecond { get; private set; }
    public IReadOnlyList<double> ByteRateHistory => _byteRates;
    public IReadOnlyList<double> ItemRateHistory => _itemRates;

    /// <summary>Dokłada próbkę: <paramref name="seconds"/> od startu i ile już zrobiono.</summary>
    public void Add(double seconds, long bytesDone, int itemsDone)
    {
        if (_samples.Count > 0 && bytesDone < _samples[^1].Bytes) _samples.Clear(); // następny etap liczy od zera
        _samples.Add((seconds, bytesDone, itemsDone));
        while (_samples.Count > 2 && seconds - _samples[1].T >= WindowSeconds) _samples.RemoveAt(0);

        var first = _samples[0];
        double dt = seconds - first.T;
        if (dt > 0.05)
        {
            BytesPerSecond = Math.Max(0, (bytesDone - first.Bytes) / dt);
            ItemsPerSecond = Math.Max(0, (itemsDone - first.Items) / dt);
        }
        Push(_byteRates, BytesPerSecond);
        Push(_itemRates, ItemsPerSecond);
    }

    void Push(List<double> list, double value)
    {
        list.Add(value);
        if (list.Count <= MaxPoints) return;
        // Kompresja: pierwsza połowa uśredniana parami - wykres dalej pokazuje cały przebieg.
        var half = list.Count / 2;
        var merged = new List<double>(MaxPoints);
        for (int i = 0; i + 1 < half; i += 2) merged.Add((list[i] + list[i + 1]) / 2);
        merged.AddRange(list.Skip(half - half % 2));
        list.Clear();
        list.AddRange(merged);
    }

    /// <summary>
    /// Szacowany czas do końca albo null, gdy jeszcze nie wiadomo. Liczy z bajtów, a gdy nie ma czego kopiować
    /// (same usunięcia i foldery), z elementów. Na początku (mniej niż 2 s, za mało danych) nie zgaduje.
    /// </summary>
    public TimeSpan? Remaining(double seconds, long bytesDone, long bytesTotal, int itemsDone, int itemsTotal)
    {
        if (seconds < 2) return null;
        double? s = null;
        if (bytesTotal > 0 && BytesPerSecond > 0)
            s = Math.Max(0, bytesTotal - bytesDone) / BytesPerSecond;
        else if (itemsTotal > 0 && ItemsPerSecond > 0)
            s = Math.Max(0, itemsTotal - itemsDone) / ItemsPerSecond;
        if (s == null || double.IsInfinity(s.Value) || s.Value > TimeSpan.FromDays(30).TotalSeconds) return null;
        return TimeSpan.FromSeconds(Math.Ceiling(s.Value));
    }

    public static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    public static string Rate(double bytesPerSecond) => Fmt.Size((long)bytesPerSecond) + "/s";
}
