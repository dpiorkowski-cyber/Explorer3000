using System.Collections.Concurrent;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Plik z trafieniem: numer linii (od 1) i fragment tej linii wokół pierwszego trafienia.</summary>
public sealed record ContentHit(string Path, long Size, DateTime Modified, int Line, string Snippet)
{
    /// <summary>„12: fragment linii” - kolumna „Trafienie” w wynikach.</summary>
    public string Text => $"{Line}: {Snippet}";
}

/// <summary>Dlaczego plik nie został przeszukany.</summary>
public enum ContentSkip { None, Binary, TooLarge, Error, NoTool }

/// <summary>Liczniki do paska stanu (kopia z chwili odczytu).</summary>
public sealed record ContentSearchProgress(long Files, long Searched, long Binary, long TooLarge, long Errors, long Hits, long Bytes,
    string CurrentPath, bool Running, bool Cancelled)
{
    /// <summary>PDF-y pominięte, bo brakuje programu do ich czytania (<c>pdftotext</c>, <c>bwrap</c>).</summary>
    public long NoTool { get; init; }
}

public sealed class ContentSearchOptions
{
    /// <summary>Ile plików czytać równocześnie.</summary>
    public int Threads { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 4);
    /// <summary>Pomija ukryte pliki i foldery (jak zwykłe szukanie bez „Pokaż ukryte”).</summary>
    public bool SkipHidden { get; init; } = true;
    /// <summary>Po tylu trafieniach szukanie się kończy (jak limit wyników zwykłego szukania).</summary>
    public int MaxHits { get; init; } = 5000;
    /// <summary>Filtry z pola szukania (typ, rozmiar, data): pliki spoza nich nie są nawet czytane.</summary>
    public Func<DiskFile, bool>? Filter { get; init; }
    /// <summary>Większe pliki są pomijane (domyślnie <see cref="ContentSearch.MaxFileSize"/>).</summary>
    public long MaxFileSize { get; init; } = ContentSearch.MaxFileSize;
}

/// <summary>
/// Szukanie tekstu w zawartości plików folderu i podfolderów (D8: dyski lokalne i udziały sieciowe; serwery nie).
/// Foldery czyta skaner analizy zajętości (te same reguły: bez dowiązań, punktów montowania i folderów chmury),
/// pliki czyta kilka wątków naraz, a trafienia idą do odbiorcy od razu, w trakcie szukania.
/// <para>Dokumenty (docx, xlsx, pptx, odt, ods, odp, PDF) czytane są przez <see cref="DocumentText"/>.</para>
/// <para>Poza nimi tylko pliki wyglądające na tekstowe: bajt zerowy w pierwszych <see cref="ProbeBytes"/> bajtach (bez BOM UTF-16)
/// oznacza plik binarny; znane rozszerzenia binarne (obrazy, archiwa, programy) są pomijane bez czytania.
/// Kodowanie: BOM UTF-8 / UTF-16 / UTF-32, bez BOM poprawny UTF-8, a jeśli nie - Windows-1250.</para>
/// <para>Bez rozróżniania wielkości liter (także polskich: „Ż” = „ż”), ale z rozróżnianiem znaków diakrytycznych
/// („ż” ≠ „z”) - tak jak filtr w folderze.</para>
/// </summary>
public sealed class ContentSearch
{
    /// <summary>Limit rozmiaru przeszukiwanego pliku (20 MB).</summary>
    public const long MaxFileSize = 20L * 1024 * 1024;
    /// <summary>Ile pierwszych bajtów sprawdzamy pod kątem bajtów zerowych (plik binarny).</summary>
    public const int ProbeBytes = 8 * 1024;
    /// <summary>Najdłuższy fragment linii pokazywany przy trafieniu.</summary>
    public const int SnippetLength = 160;

    /// <summary>Rozszerzenia na pewno binarne: pomijane bez otwierania pliku.</summary>
    static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".so", ".o", ".obj", ".lib", ".a", ".pdb", ".msi", ".sys", ".bin", ".iso", ".img", ".vhd", ".vhdx", ".vmdk",
        ".zip", ".7z", ".rar", ".gz", ".tgz", ".xz", ".bz2", ".zst", ".cab", ".jar", ".apk", ".deb", ".rpm", ".nupkg",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff", ".heic", ".raw", ".cr2", ".nef", ".psd",
        ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".aac", ".wma", ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v",
        ".pdf", ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".doc", ".xls", ".ppt",
        ".ttf", ".otf", ".woff", ".woff2", ".class", ".pyc", ".db", ".sqlite", ".mdb", ".accdb", ".pst", ".ost",
    };

    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    static Encoding? _cp1250;

    /// <summary>Windows-1250 (polskie pliki z dawnych programów Windows); bez dostawcy stron kodowych - Latin-1.</summary>
    static Encoding Cp1250
    {
        get
        {
            if (_cp1250 != null) return _cp1250;
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                _cp1250 = Encoding.GetEncoding(1250);
            }
            catch
            {
                _cp1250 = Encoding.Latin1;
            }
            return _cp1250;
        }
    }

    /// <summary>Czy w tej lokalizacji można szukać w treści (nie na serwerach SFTP / FTP / WebDAV).</summary>
    public static bool Supported(string? path) =>
        !string.IsNullOrEmpty(path) && !RemotePath.IsRemote(path) && !path.Contains("://", StringComparison.Ordinal);

    /// <summary>Wyjaśnienie dla serwerów.</summary>
    public static string UnsupportedReason => L.T("w treści: tylko dyski i udziały sieciowe, nie serwery (trzeba by pobrać wszystkie pliki)");

    readonly string _root;
    readonly string _text;
    readonly ContentSearchOptions _opt;
    long _files, _searched, _binary, _large, _errors, _hits, _bytes, _noTool;
    DiskUsageScanner? _scanner;
    volatile string _current = "";
    volatile bool _running, _cancelled;

    public ContentSearch(string root, string text, ContentSearchOptions? options = null)
    {
        _root = root;
        _text = text;
        _opt = options ?? new ContentSearchOptions();
    }

    public ContentSearchProgress Progress => new(
        Interlocked.Read(ref _files), Interlocked.Read(ref _searched), Interlocked.Read(ref _binary), Interlocked.Read(ref _large),
        // Foldery bez dostępu to też błędy odczytu: ich plików nie przeszukano, a „brak trafień” wyglądał na pewny.
        Interlocked.Read(ref _errors) + (_scanner?.Progress.Denied ?? 0), Interlocked.Read(ref _hits), Interlocked.Read(ref _bytes), _current, _running, _cancelled)
    {
        NoTool = Interlocked.Read(ref _noTool),
    };

    /// <summary>
    /// Szuka do końca, do <see cref="ContentSearchOptions.MaxHits"/> trafień albo do przerwania. <paramref name="onHit"/>
    /// jest wołane na wątkach roboczych (odbiorca sam synchronizuje). Przerwanie nie rzuca wyjątku - zadanie po prostu się kończy.
    /// </summary>
    public async Task RunAsync(Action<ContentHit> onHit, CancellationToken ct = default)
    {
        if (!Supported(_root)) throw new NotSupportedException(UnsupportedReason);
        if (string.IsNullOrEmpty(_text)) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = cts.Token;
        _running = true;
        _cancelled = false;
        // Ograniczona kolejka: skaner nie ucieknie z całym dyskiem do pamięci, gdy czytanie plików nie nadąża.
        using var queue = new BlockingCollection<DiskFile>(20_000);
        var scanner = new DiskUsageScanner(_root, new DiskUsageOptions
        {
            KeepFiles = false,
            Threads = 2,
            SkipHidden = _opt.SkipHidden,
            FilesListed = (_, files) =>
            {
                foreach (var f in files)
                {
                    if (token.IsCancellationRequested) return;
                    if (_opt.Filter?.Invoke(f) == false) continue;
                    Interlocked.Increment(ref _files);
                    try { queue.Add(f, token); }
                    catch (OperationCanceledException) { return; }
                }
            },
        });

        _scanner = scanner;
        var scan = scanner.StartAsync(token).ContinueWith(_ => queue.CompleteAdding(), TaskScheduler.Default);
        var readers = Enumerable.Range(0, Math.Max(1, _opt.Threads)).Select(_ => Task.Factory.StartNew(() =>
        {
            try
            {
                foreach (var f in queue.GetConsumingEnumerable(token))
                {
                    if (token.IsCancellationRequested) break;
                    ContentHit? hit;
                    try { hit = SearchOne(f); }
                    catch
                    {
                        // Nieoczekiwany błąd jednego pliku nie może zatrzymać wątku (skaner czekałby na pełnej kolejce).
                        Interlocked.Increment(ref _errors);
                        continue;
                    }
                    if (hit == null) continue;
                    if (Interlocked.Increment(ref _hits) > _opt.MaxHits)
                    {
                        cts.Cancel();
                        break;
                    }
                    try { onHit(hit); } catch { /* błąd odbiorcy nie zatrzymuje szukania */ }
                    if (Interlocked.Read(ref _hits) >= _opt.MaxHits) cts.Cancel();
                }
            }
            catch (OperationCanceledException) { }
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        try
        {
            await Task.WhenAll(readers.Append(scan)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (Interlocked.Read(ref _hits) > _opt.MaxHits) Interlocked.Exchange(ref _hits, _opt.MaxHits);
            _cancelled = ct.IsCancellationRequested;
            _current = "";
            _running = false;
        }
    }

    ContentHit? SearchOne(DiskFile f)
    {
        if (f.Size == 0) return null;
        bool document = DocumentText.Supports(f.Name);
        if (!document && BinaryExtensions.Contains(Path.GetExtension(f.Name)))
        {
            Interlocked.Increment(ref _binary);
            return null;
        }
        if (f.Size > (document ? DocumentText.MaxDocumentSize : _opt.MaxFileSize))
        {
            Interlocked.Increment(ref _large);
            return null;
        }
        var path = f.FullPath;
        _current = path;
        var hit = SearchFile(path, _text, _opt.MaxFileSize, out var skip);
        switch (skip)
        {
            case ContentSkip.Binary: Interlocked.Increment(ref _binary); break;
            case ContentSkip.TooLarge: Interlocked.Increment(ref _large); break;
            case ContentSkip.Error: Interlocked.Increment(ref _errors); break;
            case ContentSkip.NoTool: Interlocked.Increment(ref _noTool); break;
            default:
                Interlocked.Increment(ref _searched);
                Interlocked.Add(ref _bytes, f.Size);
                break;
        }
        return hit == null ? null : hit with { Size = f.Size, Modified = f.Modified };
    }

    // =====================================================================
    // Jeden plik (publiczne do testów)
    // =====================================================================

    /// <summary>Szuka w jednym pliku; null = brak trafienia albo plik pominięty (<paramref name="skip"/>).</summary>
    public static ContentHit? SearchFile(string path, string text, long maxSize, out ContentSkip skip)
    {
        var content = DocumentText.Supports(path) ? DocumentText.Read(path, out skip) : ReadText(path, maxSize, out skip);
        if (content == null) return null;
        var found = Find(content, text);
        if (found is not { } m) return null;
        DateTime modified = default;
        long size = 0;
        try
        {
            var fi = new FileInfo(path);
            size = fi.Length;
            modified = FileDate.Shown(fi);
        }
        catch { }
        return new ContentHit(path, size, modified, m.Line, m.Snippet);
    }

    /// <summary>Treść pliku jako tekst albo null (binarny, za duży, błąd odczytu).</summary>
    public static string? ReadText(string path, long maxSize, out ContentSkip skip)
    {
        skip = ContentSkip.None;
        byte[] data;
        int len;
        try
        {
            if (PathUtil.IsSpecialFile(path))
            {
                skip = ContentSkip.Error;
                return null;
            }
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            long length = fs.Length;
            if (length > maxSize)
            {
                skip = ContentSkip.TooLarge;
                return null;
            }
            data = new byte[length];
            len = 0;
            int n;
            while (len < data.Length && (n = fs.Read(data, len, data.Length - len)) > 0) len += n;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            skip = ContentSkip.Error;
            return null;
        }
        var text = Decode(data.AsSpan(0, len));
        if (text == null) skip = ContentSkip.Binary;
        return text;
    }

    /// <summary>Bajty na tekst według BOM; bez BOM: bajt zerowy na początku = binarny (null), poprawny UTF-8 albo Windows-1250.</summary>
    public static string? Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xFE && data[2] == 0 && data[3] == 0)
            return Encoding.UTF32.GetString(data[4..]);
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return Encoding.UTF8.GetString(data[3..]);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            return Encoding.Unicode.GetString(data[2..]);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data[2..]);
        if (LooksBinary(data)) return null;
        try
        {
            return StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return Cp1250.GetString(data);
        }
    }

    /// <summary>Bajt zerowy w pierwszych <see cref="ProbeBytes"/> bajtach.</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> data) => data[..Math.Min(data.Length, ProbeBytes)].IndexOf((byte)0) >= 0;

    /// <summary>Pierwsze trafienie: numer linii (od 1) i fragment linii wokół niego; null, gdy brak.</summary>
    public static (int Line, string Snippet)? Find(string content, string text)
    {
        if (text.Length == 0) return null;
        int at = content.IndexOf(text, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var span = content.AsSpan();
        int line = span[..at].Count('\n') + 1;
        int start = content.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
        if (at == 0) start = 0;
        int end = content.IndexOf('\n', at);
        if (end < 0) end = content.Length;
        if (end > start && content[end - 1] == '\r') end--;

        // Długa linia (np. zminifikowany plik): okno wokół trafienia.
        bool cutLeft = false, cutRight = false;
        if (end - start > SnippetLength)
        {
            int from = Math.Max(start, at - SnippetLength / 3);
            int to = Math.Min(end, from + SnippetLength);
            cutLeft = from > start;
            cutRight = to < end;
            start = from;
            end = to;
        }
        var snippet = content[start..end].Replace('\t', ' ').Trim();
        return (line, (cutLeft ? "…" : "") + snippet + (cutRight ? "…" : ""));
    }
}
