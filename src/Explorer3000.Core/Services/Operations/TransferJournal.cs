using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Explorer3000.Services;

/// <summary>
/// Dziennik trwającego kopiowania albo przenoszenia: co i dokąd, jakie były odpowiedzi na pytania i co już powstało.
/// Po awarii albo zamknięciu programu można z niego dokończyć operację (<see cref="UnfinishedTransfer"/>) albo ją cofnąć.
/// Plik z wierszami JSON, tylko dopisywany, trzymany otwarty: zajęty należy do działającego programu. Kłopot
/// z zapisem dziennika nigdy nie zatrzymuje operacji, wtedy po prostu nie da się jej dokończyć po awarii.
/// </summary>
public sealed class TransferJournal : IDisposable
{
    const int Version = 1;
    static readonly TimeSpan FlushEvery = TimeSpan.FromMilliseconds(500);

    public static string Folder => Path.Combine(ConfigService.Dir, "operacje");

    internal static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        IgnoreReadOnlyProperties = true, // wyliczane z reszty
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Pierwszy wiersz: polecenie użytkownika.</summary>
    internal sealed record Header(int Version, string Title, bool IsMove, bool LeaveMounted, string TargetDir, List<string> Sources,
        Dictionary<string, ConflictChoice> Choices, DateTime Started, string Boot, bool KeepReplaced = false);

    /// <summary>Plik tymczasowy dużego pliku: skąd wznowić (<see cref="Line.Synced"/>).</summary>
    internal sealed record PartFile(string Source, string Dest, string Path, FileStamp Stamp);

    /// <summary>Jeden wiersz; wypełnione jest tylko jedno pole poza czasem.</summary>
    internal sealed record Line
    {
        public Header? Header { get; init; }
        /// <summary>Powstał element (bieżącego, jeszcze nieskończonego kroku).</summary>
        public CreatedItem? Item { get; init; }
        /// <summary>Koniec kroku; elementy z wierszy <see cref="Item"/> od poprzedniego takiego wiersza należą do niego.</summary>
        public TransferDone? Step { get; init; }
        public PartFile? Part { get; init; }
        /// <summary>Tyle bajtów pliku tymczasowego jest na pewno na dysku.</summary>
        public long Synced { get; init; }
        public string? Error { get; init; }
        /// <summary>Dysk docelowy nie przyjął zapisu: kopie zapisane w dzienniku wcześniej mogą być uszkodzone.</summary>
        public bool WriteFailed { get; init; }
        /// <summary>Operacja doszła do końca (z błędami, inaczej dziennik znika).</summary>
        public bool End { get; init; }
        /// <summary>Sekundy od początku.</summary>
        public long At { get; init; }
    }

    readonly Lock _lock = new();
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew(), _sinceFlush = System.Diagnostics.Stopwatch.StartNew();
    FileStream? _file;
    readonly Action<Line>? _sink;
    string? _part;

    TransferJournal(FileStream? file, Action<Line>? sink = null) => (_file, _sink) = (file, sink);

    /// <summary>Dziennik, który zapisuje ktoś inny (<see cref="AdminTransfer"/>).</summary>
    internal static TransferJournal To(Action<Line> sink, Header header)
    {
        var journal = new TransferJournal(null, sink);
        journal.Write(new Line { Header = header });
        return journal;
    }

    internal void Append(Line line) => Write(line, flush: line.Part != null || line.Synced > 0);

    /// <summary>
    /// Przerwanie ma zostawić niedokończony duży plik i dziennik („Zamknij i dokończ później”), zamiast po sobie posprzątać.
    /// </summary>
    public bool KeepForLater { get; set; }

    /// <summary>Niedokończony plik z poprzedniego razu do użycia przy wznowieniu.</summary>
    internal (PartFile File, long Synced)? Resumable { get; set; }

    public string? FilePath { get; private init; }

    /// <summary>Zakłada dziennik po odpowiedziach na pytania o konflikty; null, gdy się nie da albo nie ma sensu.</summary>
    public static TransferJournal? Start(TransferPlan plan, IReadOnlyList<string> sources, string title)
    {
        // Źródła wypakowane z archiwum znikają razem z programem, nie byłoby z czego kończyć.
        if (plan.TemporarySource || plan.IsArranged) return null;
        var choices = new Dictionary<string, ConflictChoice>(StringComparer.Ordinal);
        foreach (var s in plan.Steps.Where(s => s.IsConflict)) choices[s.Dest] = s.Choice;
        return Create(new Header(Version, title, plan.IsMove, plan.LeaveMounted, plan.TargetDir, sources.Select(PathUtil.Normalize).ToList(), choices, DateTime.UtcNow, BootId(), plan.KeepReplaced));
    }

    internal static TransferJournal? Create(Header header)
    {
        try
        {
            SafeFile.CreateDirectory(Folder);
            var path = Path.Combine(Folder, $"{header.Started:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.jsonl");
            var journal = new TransferJournal(Open(path, FileMode.CreateNew)) { FilePath = path };
            journal.Write(new Line { Header = header }, flush: true);
            return journal;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write(ex, "dziennik operacji"); // i18n: bez tłumaczenia
            return null;
        }
    }

    /// <summary>Otwiera na wyłączność: drugi proces (albo drugie okno) nie weźmie dziennika trwającej operacji.</summary>
    internal static FileStream Open(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None, BufferSize = 1 << 16 };
        if (!OperatingSystem.IsWindows() && mode == FileMode.CreateNew) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    internal void Item(CreatedItem item) => Write(new Line { Item = item });

    internal void Step(TransferDone done) => Write(new Line { Step = done with { Created = [] } });

    internal void Part(string source, string dest, string part)
    {
        _part = part;
        if (FileStamp.Of(source) is { } stamp) Write(new Line { Part = new PartFile(source, dest, part, stamp) }, flush: true);
    }

    internal void WriteFailed() => Write(new Line { WriteFailed = true }, flush: true);

    internal void Synced(long bytes) => Write(new Line { Synced = bytes }, flush: true);

    /// <summary>Po „dokończ później” ten plik tymczasowy zostaje, bo dziennik wie, ile w nim jest.</summary>
    internal bool Keeps(string part) => KeepForLater && _part == part;

    /// <summary>
    /// Plik tymczasowy z poprzedniego razu, jeśli można pisać do niego dalej: oryginał się nie zmienił, a koniec tego,
    /// co już skopiowano, zgadza się z oryginałem. Nieprzydatny od razu znika.
    /// </summary>
    internal (string Path, FileStream Open, long From)? TakeStarted(string source, string dest)
    {
        if (Resumable is not { } r || r.File.Source != source) return null;
        Resumable = null;
        FileStream? open = null;
        try
        {
            if (r.Synced > 0 && r.File.Dest == dest && r.File.Path.EndsWith(FileCopy.PartSuffix, StringComparison.Ordinal)
                && FileStamp.Of(source) is { } now && r.File.Stamp.Unchanged(now) && FsEntry.LinkTarget(r.File.Path) == null)
            {
                open = new FileStream(r.File.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 0);
                if (open.Length >= r.Synced && SameTail(source, open, r.Synced)) return (r.File.Path, open, r.Synced);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        open?.Dispose();
        TryDelete(r.File.Path);
        return null;
    }

    static bool SameTail(string source, FileStream copy, long end)
    {
        using var original = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int length = (int)Math.Min(end, 1 << 20);
        byte[] a = new byte[length], b = new byte[length];
        return ReadAt(original, a, end - length) && ReadAt(copy.SafeFileHandle, b, end - length) && a.AsSpan().SequenceEqual(b);
    }

    static bool ReadAt(Microsoft.Win32.SafeHandles.SafeFileHandle file, byte[] buffer, long offset)
    {
        for (int done = 0; done < buffer.Length;)
        {
            int n = RandomAccess.Read(file, buffer.AsSpan(done), offset + done);
            if (n <= 0) return false;
            done += n;
        }
        return true;
    }

    void Write(Line line, bool flush = false)
    {
        _sink?.Invoke(line);
        lock (_lock)
        {
            if (_file == null) return;
            try
            {
                JsonSerializer.Serialize(_file, line with { At = (long)_clock.Elapsed.TotalSeconds }, Json);
                _file.WriteByte((byte)'\n');
                if (!flush && _sinceFlush.Elapsed < FlushEvery) return;
                _file.Flush();
                _sinceFlush.Restart();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                ErrorLog.Write(ex, "dziennik operacji"); // i18n: bez tłumaczenia
                try { _file.Dispose(); } catch (IOException) { }
                _file = null;
            }
        }
    }

    /// <summary>
    /// Koniec operacji. Bez błędów dziennik znika, z błędami zostaje do „Spróbuj ponownie”, a po „dokończ później” czeka
    /// na następne uruchomienie programu.
    /// </summary>
    public void Close(TransferResult result)
    {
        if (result.Cancelled && KeepForLater) Dispose();
        else if (result.Cancelled || result.Errors.Count == 0) Delete();
        else
        {
            foreach (var error in result.Errors) Write(new Line { Error = error });
            Write(new Line { End = true }, flush: true);
            Dispose();
        }
    }

    public void Delete()
    {
        Dispose();
        TryDelete(FilePath);
    }

    internal static void TryDelete(string? path)
    {
        try { if (path != null) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _file?.Dispose(); }
            catch (IOException) { }
            _file = null;
        }
    }

    /// <summary>
    /// Uruchomienie systemu. Inne niż w dzienniku: komputer stracił zasilanie albo był restartowany, więc to, co
    /// program zdążył zapisać w ostatniej chwili, mogło nie trafić na dysk.
    /// </summary>
    internal static string BootId()
    {
        try
        {
            if (OperatingSystem.IsLinux()) return File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var started = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        return new DateTime(started.Ticks / TimeSpan.TicksPerHour * TimeSpan.TicksPerHour).ToString("s"); // z dokładnością do godziny
    }

    internal static List<Line> Read(Stream file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, leaveOpen: true);
        return Read(reader);
    }

    /// <param name="untilEmpty">Pusty wiersz kończy dziennik, a za nim jest coś jeszcze.</param>
    internal static List<Line> Read(TextReader reader, bool untilEmpty = false)
    {
        var lines = new List<Line>();
        while (reader.ReadLine() is { } text && !(untilEmpty && text.Length == 0))
        {
            try
            {
                if (JsonSerializer.Deserialize<Line>(text, Json) is { } line) lines.Add(line);
            }
            catch (JsonException) when (!untilEmpty) { break; } // ucięty ostatni wiersz
            catch (JsonException) { }
        }
        return lines;
    }
}
