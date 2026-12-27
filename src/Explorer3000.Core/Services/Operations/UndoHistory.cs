using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Explorer3000.Services;

/// <summary>Operacja do cofnięcia (Ctrl+Z).</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "Kind")]
[JsonDerivedType(typeof(TransferUndo), "transfer")]
[JsonDerivedType(typeof(RenameUndo), "rename")]
[JsonDerivedType(typeof(TrashUndo), "trash")]
[JsonDerivedType(typeof(ReplaceUndo), "replace")]
[JsonDerivedType(typeof(PermissionsUndo), "permissions")]
[JsonDerivedType(typeof(ShortcutsUndo), "shortcuts")]
public abstract record UndoEntry
{
    public DateTime When { get; init; } = DateTime.Now;

    /// <summary>Z poprzedniego uruchomienia programu: użytkownik mógł o niej zapomnieć, więc pytamy przed cofnięciem.</summary>
    [JsonIgnore]
    public bool FromBefore { get; init; }

    /// <summary>Co zostanie cofnięte, np. „przeniesienie do „Filmy” (12 elementów)”.</summary>
    public abstract string Describe();

    /// <summary>Ile elementów trzeba zapisać na dysku.</summary>
    public virtual int Size => 1;

    /// <summary>
    /// Bez elementów, które zmieniły się od tamtej pory (nowa treść, coś innego pod tą nazwą): te zostają tam, gdzie są.
    /// Kopii to nie dotyczy, bo <see cref="Transfer.Undo"/> sprawdza je zawsze.
    /// </summary>
    public virtual UndoEntry WithoutChanged(List<string> left) => this;

    protected static FileStamp? StampOf(string path) => FileStamp.Of(path);

    protected static bool Changed(string path, FileStamp? then, List<string> left)
    {
        if (then is not { } was || FileStamp.Of(path) is not { } now || was.Unchanged(now)) return false; // brak elementu zgłosi samo cofanie
        left.Add(L.T($"{Path.GetFileName(path)}: zmieniony po tej operacji, zostaje tam, gdzie jest"));
        return true;
    }
}

public sealed record TransferUndo(bool IsMove, List<TransferDone> Steps, string TargetName) : UndoEntry
{
    /// <summary>Przeniesione elementy tuż po operacji, w kolejności <see cref="Steps"/>.</summary>
    public List<FileStamp?> After { get; init; } = new();

    /// <summary>Plik, któremu kopia zajęła miejsce (przywrócenie wcześniejszej wersji): po cofnięciu wraca z kosza.</summary>
    public List<TrashItem> Trashed { get; init; } = new();

    /// <summary>Co zlecił użytkownik (kopie i wypakowania cofa się tak samo).</summary>
    public TransferKind Work { get; init; } = TransferWords.Of(IsMove);

    public static TransferUndo Of(bool isMove, List<TransferDone> steps, string targetName) =>
        new(isMove, steps, targetName) { After = isMove ? steps.Select(s => IsMoved(s) ? StampOf(s.Dest) : null).ToList() : new() };

    static bool IsMoved(TransferDone s) => !s.SourceKept && s.RemovedFolders.Count == 0 && s.CreatedFolders.Count == 0;

    public override int Size => Steps.Sum(s => 1 + s.Created.Count);

    public override string Describe()
    {
        if (Trashed.Count > 0) return L.T($"przywrócenie wcześniejszej wersji „{Trashed[0].Name}”");
        var count = Fmt.Count(Steps.Count(s => s.RemovedFolders.Count == 0 && s.CreatedFolders.Count == 0));
        return TransferWords.Describe(Work, TargetName, count);
    }

    public override UndoEntry WithoutChanged(List<string> left)
    {
        if (!IsMove || After.Count != Steps.Count) return this;
        var same = new List<TransferDone>();
        for (int i = 0; i < Steps.Count; i++)
            if (!Changed(Steps[i].Dest, After[i], left)) same.Add(Steps[i]);
        return this with { Steps = same, After = new() };
    }
}

public sealed record RenameUndo(List<RenameStep> Done) : UndoEntry
{
    /// <summary>Elementy pod nowymi nazwami tuż po zmianie.</summary>
    public List<FileStamp?> After { get; init; } = new();

    public static RenameUndo Of(List<RenameStep> done) => new(done) { After = done.Select(s => StampOf(s.To)).ToList() };

    public override int Size => Done.Count;

    public override string Describe() => Done.Count == 1
        ? L.T($"zmiana nazwy „{Path.GetFileName(Done[0].From)}” na „{Path.GetFileName(Done[0].To)}”")
        : L.T($"zmiana nazw ({Fmt.Count(Done.Count)})");

    public override UndoEntry WithoutChanged(List<string> left) => this with { Done = Same(Done, After, left), After = new() };

    internal static List<RenameStep> Same(List<RenameStep> done, List<FileStamp?> after, List<string> left) =>
        after.Count != done.Count ? done : done.Where((s, i) => !Changed(s.To, after[i], left)).ToList();
}

public sealed record TrashUndo(List<TrashItem> Entries) : UndoEntry
{
    public override int Size => Entries.Count;

    public override string Describe() => Entries.Count == 1
        ? L.T($"przeniesienie „{Entries[0].Name}” do kosza")
        : L.T($"przeniesienie do kosza ({Fmt.Count(Entries.Count)})");
}

/// <summary>Zmiana nazw, która zastąpiła starsze pliki (te trafiły do kosza).</summary>
public sealed record ReplaceUndo(List<RenameStep> Done, List<TrashItem> Trashed) : UndoEntry
{
    public List<FileStamp?> After { get; init; } = new();

    public static ReplaceUndo Of(List<RenameStep> done, List<TrashItem> trashed) =>
        new(done, trashed) { After = done.Select(s => StampOf(s.To)).ToList() };

    public override int Size => Done.Count + Trashed.Count;

    public override string Describe() => L.T($"zastąpienie plików ({Fmt.Count(Trashed.Count)})");

    public override UndoEntry WithoutChanged(List<string> left)
    {
        var same = RenameUndo.Same(Done, After, left);
        // Miejsce zmienionego pliku zostaje zajęte, więc zastąpiony czeka dalej w koszu.
        var free = same.Select(s => s.To).ToHashSet(PathUtil.Comparer);
        return same.Count == Done.Count ? this : new ReplaceUndo(same, Trashed.Where(t => free.Contains(t.OriginalPath)).ToList()) { When = When, FromBefore = FromBefore };
    }
}

public sealed record PermissionsUndo(List<ModeChange> Done) : UndoEntry
{
    public override int Size => Done.Count;

    public override string Describe() => L.T($"naprawa uprawnień ({Fmt.Count(Done.Count)})");

    public override UndoEntry WithoutChanged(List<string> left)
    {
        if (OperatingSystem.IsWindows()) return this;
        var same = Done.Where(c =>
        {
            try { if (!PathUtil.Exists(c.Path) || File.GetUnixFileMode(c.Path) == c.New) return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
            left.Add(L.T($"{Path.GetFileName(c.Path)}: uprawnienia zmieniono później, zostają"));
            return false;
        }).ToList();
        return this with { Done = same };
    }
}

public sealed record ShortcutsUndo(List<ShortcutItem> Created) : UndoEntry
{
    public override int Size => Created.Count;

    public override string Describe() => L.T($"utworzenie skrótów ({Fmt.Count(Created.Count)})");
}

/// <summary>
/// Stos Ctrl+Z, który przeżywa zamknięcie programu: każda operacja to osobny plik obok konfiguracji. Zapis idzie w tle
/// i nigdy nie przeszkadza operacji (najwyżej po ponownym uruchomieniu nie da się jej cofnąć).
/// </summary>
public sealed class UndoHistory
{
    public const int Max = 20;
    static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    /// <summary>Większej operacji nie zapisujemy: samo wczytanie trwałoby zbyt długo.</summary>
    const int MaxSize = 200_000;
    const string Extension = ".json.gz";

    readonly string _folder;
    readonly List<Item> _items = new();
    readonly Lock _lock = new();
    Task _writing = Task.CompletedTask;

    /// <param name="Entry">Null: jest na dysku, jeszcze niewczytana.</param>
    sealed record Item(string Path, UndoEntry? Entry);

    public static string DefaultFolder => Path.Combine(ConfigService.Dir, "cofanie");

    public UndoHistory(string? folder = null)
    {
        _folder = folder ?? DefaultFolder;
        try
        {
            if (!Directory.Exists(_folder)) return;
            foreach (var path in Directory.GetFiles(_folder, "*" + Extension).Order(StringComparer.Ordinal))
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > MaxAge) TransferJournal.TryDelete(path);
                else _items.Add(new Item(path, null));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Trim();
    }

    public int Count
    {
        get { lock (_lock) return _items.Count; }
    }

    public void Push(UndoEntry entry)
    {
        lock (_lock)
        {
            // Nazwa ustala kolejność; druga operacja w tej samej chwili dostaje kolejny numer.
            long number = Math.Max(DateTime.UtcNow.Ticks, _items.Count > 0 && long.TryParse(NumberOf(_items[^1].Path), out var last) ? last + 1 : 0);
            var path = Path.Combine(_folder, number.ToString("D19") + Extension);
            _items.Add(new Item(path, entry));
            if (entry.Size <= MaxSize) Later(() => Save(path, entry));
            Trim();
        }
    }

    static string NumberOf(string path) => Path.GetFileName(path)[..^Extension.Length];

    /// <summary>Ostatnia operacja, bez zdejmowania ze stosu. Nieczytelne pliki po drodze znikają.</summary>
    public UndoEntry? Peek()
    {
        lock (_lock)
        {
            while (_items.Count > 0)
            {
                if (_items[^1].Entry is { } entry) return entry;
                var path = _items[^1].Path;
                if (Load(path) is { } loaded)
                {
                    _items[^1] = new Item(path, loaded);
                    return loaded;
                }
                Remove(_items.Count - 1);
            }
            return null;
        }
    }

    public void Pop()
    {
        lock (_lock)
            if (_items.Count > 0) Remove(_items.Count - 1);
    }

    /// <summary>Zdejmuje tę operację, gdziekolwiek jest na stosie: zastępuje ją jej dalszy ciąg.</summary>
    public void Remove(UndoEntry entry)
    {
        lock (_lock)
            if (_items.FindIndex(i => ReferenceEquals(i.Entry, entry)) is >= 0 and var index) Remove(index);
    }

    void Remove(int index)
    {
        var path = _items[index].Path;
        _items.RemoveAt(index);
        Later(() => TransferJournal.TryDelete(path));
    }

    void Trim()
    {
        while (_items.Count > Max) Remove(0);
    }

    /// <summary>Po kolei: usunięcie nie może wyprzedzić zapisu tego samego pliku.</summary>
    void Later(Action work) => _writing = _writing.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    /// <summary>Czeka na zapis (zamykanie programu), najwyżej podany czas.</summary>
    public void Flush(TimeSpan limit)
    {
        Task writing;
        lock (_lock) writing = _writing;
        writing.Wait(limit);
    }

    static void Save(string path, UndoEntry entry)
    {
        try
        {
            using var buffer = new MemoryStream();
            using (var zip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true)) JsonSerializer.Serialize(zip, entry, TransferJournal.Json);
            SafeFile.CreateDirectory(Path.GetDirectoryName(path)!);
            SafeFile.Write(path, buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or JsonException)
        {
            ErrorLog.Write(ex, "historia cofania"); // i18n: bez tłumaczenia
        }
    }

    static UndoEntry? Load(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            return JsonSerializer.Deserialize<UndoEntry>(zip, TransferJournal.Json) is { } entry ? entry with { FromBefore = true } : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or InvalidDataException)
        {
            return null;
        }
    }
}
