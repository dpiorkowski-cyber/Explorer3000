namespace Explorer3000.Services;

/// <summary>Dysk albo partycja z udisks (<c>org.freedesktop.UDisks2.Block</c>), tyle, ile trzeba do powiadomienia.</summary>
/// <param name="Device">Ścieżka urządzenia, np. <c>/dev/sdb1</c>.</param>
/// <param name="Drive">Obiekt całego napędu, wspólny dla partycji jednego dysku, albo „/”, gdy udisks go nie zna.</param>
/// <param name="Internal">Dysk wewnętrzny, ukryty regułą udev albo wnętrze odblokowanego LUKS: o takim nie powiadamiamy.</param>
public sealed record UdisksBlock(string Device, string Drive, bool Internal);

/// <summary>
/// Które dyski właśnie podłączono, z sygnałów udisks. Dysk obecny przy starcie programu, sformatowany albo zamknięty
/// (LUKS) w trakcie pracy to nie nowy dysk. Partycje jednego dysku mają wspólny klucz, więc idą do jednego
/// powiadomienia. Czysta logika bez zegara i D-Bus. Nie jest bezpieczna dla kilku wątków naraz.
/// </summary>
public sealed class DriveArrivals
{
    /// <summary>
    /// udisks potrafi pokazać dysk na raty: najpierw samo urządzenie, a system plików chwilę później. Później niż po
    /// takim czasie to już formatowanie dysku, który jest podłączony od dawna.
    /// </summary>
    static readonly TimeSpan Settling = TimeSpan.FromSeconds(10);

    sealed class Entry
    {
        public UdisksBlock? Block;
        public bool Openable, New;
        public DateTime Since;
    }

    readonly Dictionary<string, Entry> _known = new(StringComparer.Ordinal);

    /// <summary>Dysk podłączony już przy starcie programu.</summary>
    public void AlreadyConnected(string path) => _known.TryAdd(path, new Entry { Since = DateTime.MinValue });

    /// <summary>
    /// Sygnał <c>InterfacesAdded</c>. Zwraca klucz dysku, o którym trzeba powiadomić, albo null.
    /// </summary>
    /// <param name="block">Właściwości urządzenia albo null, gdy sygnał ich nie ma (sam system plików).</param>
    /// <param name="openable">Ma system plików albo jest zaszyfrowany.</param>
    public string? Added(string path, UdisksBlock? block, bool openable, DateTime now)
    {
        if (!_known.TryGetValue(path, out var e)) _known[path] = e = new Entry { Since = now };
        e.Block = block ?? e.Block;
        e.Openable |= openable;
        if (e.New || !e.Openable || e.Block is not { Internal: false } || now - e.Since > Settling) return null;
        e.New = true;
        return Key(path, e.Block);
    }

    /// <summary>
    /// Sygnał <c>InterfacesRemoved</c>. Zwraca klucz odłączonego dysku, gdy nie została z niego żadna partycja.
    /// </summary>
    /// <param name="wholeBlock">Zniknęło urządzenie, a nie tylko system plików (formatowanie).</param>
    public string? Removed(string path, bool wholeBlock)
    {
        if (!_known.TryGetValue(path, out var e)) return null;
        if (!wholeBlock)
        {
            e.Openable = false;
            return null;
        }
        _known.Remove(path);
        if (e.Block == null || !e.New) return null;
        var key = Key(path, e.Block);
        return Devices(key).Count == 0 ? key : null;
    }

    /// <summary>Nowe urządzenia tego dysku, które da się otworzyć.</summary>
    public IReadOnlyList<string> Devices(string key) =>
        _known.Where(p => p.Value is { New: true, Openable: true, Block: not null } && Key(p.Key, p.Value.Block) == key)
            .Select(p => p.Value.Block!.Device).Order(StringComparer.Ordinal).ToList();

    static string Key(string path, UdisksBlock block) => block.Drive is "/" or "" ? path : block.Drive;
}

/// <summary>Przycisk powiadomienia: urządzenie do otwarcia albo null („Ten komputer”).</summary>
public sealed record DriveNoticeAction(string? Device, string Label);

/// <summary>
/// Treść powiadomienia o podłączonym dysku.
/// </summary>
/// <param name="Click">Kliknięcie w samo powiadomienie: urządzenie do otwarcia albo null („Ten komputer”), gdy partycji jest kilka.</param>
public sealed record DriveNotice(string Title, string Body, IReadOnlyList<DriveNoticeAction> Actions, string? Click)
{
    /// <summary>Więcej przycisków nie mieści się w powiadomieniu.</summary>
    const int MaxButtons = 3;

    /// <param name="all">Wszystkie dyski z <c>lsblk</c>.</param>
    /// <param name="devices">Urządzenia podłączonego dysku.</param>
    /// <returns>Null, gdy na dysku nie ma nic do otwarcia (same partycje techniczne).</returns>
    public static DriveNotice? For(IReadOnlyList<BlockDevice> all, IReadOnlyCollection<string> devices, Func<long, string> size)
    {
        var parts = all.Where(d => devices.Contains(d.Path) && BlockDevices.HasUserData(d)).ToList();
        if (parts.Count == 0) return null;
        if (parts is [var only])
        {
            var kind = only.IsLocked ? L.T("zaszyfrowany (LUKS)") : only.FsType;
            var name = Label(only) ?? only.Model?.Trim();
            var label = Opened(all, only) ? L.T("Otwórz") : only.IsLocked ? L.T("Odblokuj i otwórz") : L.T("Zamontuj i otwórz");
            return new DriveNotice(TitleFor(name), $"{size(only.Size)} · {kind}", [new(only.Path, label)], only.Path);
        }
        var actions = parts.Count <= MaxButtons
            ? parts.Select(d => new DriveNoticeAction(d.Path, L.T($"Otwórz „{Label(d) ?? d.Name}”"))).ToList()
            : [new DriveNoticeAction(null, L.T("Pokaż dyski"))];
        return new DriveNotice(TitleFor(parts[0].Model?.Trim()),
            string.Join("\n", parts.Select(d => $"{Label(d) ?? d.Name} · {size(d.Size)}")), actions, null);
    }

    static string TitleFor(string? name) => string.IsNullOrEmpty(name) ? L.T("Podłączono dysk") : L.T($"Podłączono dysk „{name}”");

    static string? Label(BlockDevice d) =>
        !string.IsNullOrWhiteSpace(d.Label) ? d.Label : !string.IsNullOrWhiteSpace(d.PartLabel) ? d.PartLabel : null;

    /// <summary>System albo inny program już go zamontował (montowanie automatyczne w GNOME i Plasmie).</summary>
    static bool Opened(IReadOnlyList<BlockDevice> all, BlockDevice d) =>
        (d.IsLocked ? BlockDevices.Unlocked(all, d.Path) : d) is { IsMounted: true };
}
