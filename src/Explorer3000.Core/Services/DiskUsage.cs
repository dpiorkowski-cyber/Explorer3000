using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Explorer3000.Services;

/// <summary>Plik leżący bezpośrednio w folderze drzewa zajętości.</summary>
public sealed class DiskFile
{
    public required string Name { get; init; }
    public required DiskNode Folder { get; init; }
    public long Size { get; init; }
    public long Allocated { get; init; }
    public DateTime Modified { get; init; }
    /// <summary>
    /// Ostatni dostęp z chwili skanowania (czas lokalny). Tyle, ile zapisał system plików - czy można temu wierzyć,
    /// mówi <see cref="AccessTimes"/>.
    /// </summary>
    public DateTime Accessed { get; init; }

    public string FullPath => Path.Join(Folder.FullPath, Name);
    public string FolderPath => Folder.FullPath;
    public string SizeText => Fmt.Size(Size);
    public string AllocatedText => Fmt.Size(Allocated);
    public string ModifiedText => Modified == default ? "" : Modified.ToString("dd.MM.yyyy HH:mm");
}

/// <summary>Rozszerzenie i suma jego plików (zakładka „Typy plików”).</summary>
public sealed record DiskExtensionStat(string Extension, long Size, long Allocated, int Count, double Share)
{
    public string SizeText => Fmt.Size(Size);
    public string AllocatedText => Fmt.Size(Allocated);
    public string CountText => Count.ToString("N0");
    public string ShareText => $"{Share * 100:0.0} %";
}

/// <summary>Stan skanowania do paska postępu (kopia liczników z chwili odczytu).</summary>
public sealed record DiskUsageProgress(long Files, long Folders, long Bytes, int Denied, int Skipped,
    string CurrentPath, TimeSpan Elapsed, bool Running, bool Cancelled);

/// <summary>
/// Folder w drzewie zajętości. Sumy (rozmiar, zajęte, pliki, foldery, najnowsza zmiana) obejmują całe poddrzewo
/// i rosną w trakcie skanowania. Listy dzieci i plików są podmieniane w całości, więc wątek UI może je czytać
/// w dowolnej chwili bez blokad.
/// </summary>
public sealed class DiskNode
{
    internal long _size, _allocated, _latestTicks, _filesSize, _filesAllocated, _filesLatestTicks;
    internal int _files, _folders, _denied, _pending = 1;
    volatile DiskNode[] _children = Array.Empty<DiskNode>();
    volatile DiskFile[] _fileList = Array.Empty<DiskFile>();
    volatile bool _listed, _complete, _accessDenied;

    internal DiskNode(string name, string fullPath, DiskNode? parent)
    {
        Name = name;
        FullPath = fullPath;
        Parent = parent;
        Depth = parent == null ? 0 : parent.Depth + 1;
    }

    public string Name { get; }
    public string FullPath { get; }
    /// <summary>Folder nadrzędny; null dla korzenia skanowania i dla usuniętego folderu.</summary>
    public DiskNode? Parent { get; internal set; }
    public int Depth { get; }

    /// <summary>Rozmiar plików w całym poddrzewie (bajty).</summary>
    public long Size => Interlocked.Read(ref _size);
    /// <summary>Miejsce zajęte na dysku przez pliki poddrzewa (zaokrąglone do klastrów, z kompresją i plikami rzadkimi).</summary>
    public long Allocated => Interlocked.Read(ref _allocated);
    /// <summary>Liczba plików w całym poddrzewie.</summary>
    public int Files => Volatile.Read(ref _files);
    /// <summary>Liczba podfolderów w całym poddrzewie (bez samego folderu).</summary>
    public int Folders => Volatile.Read(ref _folders);
    /// <summary>Folderów bez dostępu w poddrzewie (łącznie z tym folderem).</summary>
    public int DeniedInside => Volatile.Read(ref _denied);
    /// <summary>Najnowsza data modyfikacji czegokolwiek w środku (czas lokalny).</summary>
    public DateTime LatestWrite => Ticks(ref _latestTicks);

    /// <summary>Pliki leżące bezpośrednio w tym folderze: suma i najnowsza zmiana.</summary>
    public long FilesSize => Interlocked.Read(ref _filesSize);
    public long FilesAllocated => Interlocked.Read(ref _filesAllocated);
    public DateTime FilesLatestWrite => Ticks(ref _filesLatestTicks);

    public IReadOnlyList<DiskNode> Children => _children;
    public IReadOnlyList<DiskFile> FileList => _fileList;

    /// <summary>Zawartość folderu została już odczytana (dzieci i pliki są znane).</summary>
    public bool IsListed => _listed;
    /// <summary>Całe poddrzewo przeskanowane.</summary>
    public bool IsComplete => _complete;
    /// <summary>Nie udało się odczytać zawartości tego folderu.</summary>
    public bool AccessDenied => _accessDenied;

    public override string ToString() => FullPath;

    static DateTime Ticks(ref long t)
    {
        var v = Interlocked.Read(ref t);
        return v == 0 ? default : new DateTime(v, DateTimeKind.Utc).ToLocalTime();
    }

    internal void Publish(DiskNode[] children, DiskFile[] files)
    {
        _children = children;
        _fileList = files;
        _listed = true;
    }

    internal void SetChildren(DiskNode[] children) => _children = children;
    internal void SetFiles(DiskFile[] files) => _fileList = files;
    internal void MarkComplete() => _complete = true;
    internal void MarkDenied() => _accessDenied = true;

    /// <summary>Czyści folder przed ponownym skanowaniem (sumy przodków odejmuje wywołujący).</summary>
    internal void Reset()
    {
        // Stare dzieci odpinamy, żeby widok nie trzymał się folderów, których już nie ma w drzewie.
        foreach (var c in _children) c.Parent = null;
        _children = Array.Empty<DiskNode>();
        _fileList = Array.Empty<DiskFile>();
        _listed = _complete = _accessDenied = false;
        _size = _allocated = _latestTicks = _filesSize = _filesAllocated = _filesLatestTicks = 0;
        _files = _folders = _denied = 0;
        _pending = 1;
    }

    internal static void Max(ref long target, long value)
    {
        long cur;
        while (value > (cur = Interlocked.Read(ref target)))
            if (Interlocked.CompareExchange(ref target, value, cur) == cur) return;
    }
}

/// <summary>Ustawienia skanowania.</summary>
public sealed class DiskUsageOptions
{
    /// <summary>Ile folderów czytać równocześnie (1 = po kolei).</summary>
    public int Threads { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 6);
    /// <summary>Zapamiętywać pojedyncze pliki (lista plików, największe pliki, typy). False: same sumy, mniej pamięci.</summary>
    public bool KeepFiles { get; init; } = true;
    /// <summary>Pomija ukryte pliki i foldery (Windows: atrybut ukryty albo systemowy, Linux: nazwa od kropki).</summary>
    public bool SkipHidden { get; init; }
    /// <summary>
    /// Wołane na wątku roboczym po odczytaniu każdego folderu z jego plikami (także bez <see cref="KeepFiles"/>) -
    /// dla szukania w treści i duplikatów, które idą tymi samymi regułami co analiza zajętości.
    /// </summary>
    public Action<DiskNode, IReadOnlyList<DiskFile>>? FilesListed { get; init; }
}

/// <summary>
/// Skanowanie zajętości dysku: drzewo folderów z sumami rosnącymi na żywo. Kilka wątków czyta foldery
/// z jednej wspólnej kolejki (każdy folder czyta dokładnie jeden wątek), sumy idą w górę drzewa atomowo.
/// <para>Nie wchodzi w dowiązania: na Windows w punkty ponownej analizy typu „zastępca nazwy” (junction, symlink,
/// zamontowany wolumin), na Linuxie w symlinki i w inne systemy plików (inne st_dev, jak <c>du -x</c>).
/// Foldery bez dostępu są pomijane i liczone.</para>
/// <para>Do jednorazowego policzenia sumy folderu (np. kolumna rozmiaru folderu): <see cref="MeasureAsync"/>.</para>
/// </summary>
public sealed class DiskUsageScanner
{
    readonly DiskUsageOptions _opt;
    readonly ConcurrentStack<DiskNode> _stack = new();
    readonly object _runLock = new();
    CancellationTokenSource? _cts;
    Task _task = Task.CompletedTask;
    DiskNode? _runTop;
    int _outstanding;
    long _files, _folders, _bytes;
    int _deniedCount, _skipped;
    volatile string _current = "";
    volatile bool _running, _cancelled;
    System.Diagnostics.Stopwatch _clock = new();
    readonly ulong _rootDev;
    readonly bool _linuxStat;
    /// <summary>Punkty montowania z /proc/self/mountinfo: pomijane po samej ścieżce, bez <c>stat</c>
    /// (na martwym montażu NFS/SMB <c>stat</c> potrafi zawisnąć na minuty).</summary>
    readonly HashSet<string>? _mountPoints;
    /// <summary>Pliki z kilkoma twardymi dowiązaniami (urządzenie, i-węzeł) - liczone raz, jak w <c>du</c>.</summary>
    readonly ConcurrentDictionary<(ulong Dev, ulong Ino), byte> _inodes = new();
    long _hardLinks;

    public DiskUsageScanner(string path, DiskUsageOptions? options = null)
    {
        _opt = options ?? new DiskUsageOptions();
        var full = PathUtil.Normalize(path);
        Root = new DiskNode(full, full, null);

        if (OperatingSystem.IsWindows())
        {
            ClusterSize = WinNative.ClusterSize(full);
            AllocatedIsEstimate = ClusterSize <= 0;
            if (ClusterSize <= 0) ClusterSize = 1;
        }
        else
        {
            ClusterSize = 1;
            _linuxStat = UnixNative.Supported && UnixNative.Stat(full, follow: true, out var st);
            _rootDev = _linuxStat ? UnixNative.LastDev : 0;
            AllocatedIsEstimate = !_linuxStat;
            var mounts = FileSystems.Mounts().Select(m => m.MountPoint).Where(p => p != full).ToHashSet(StringComparer.Ordinal);
            if (mounts.Count > 0) _mountPoints = mounts;
        }
    }

    /// <summary>Korzeń skanowania (folder, od którego zaczęto).</summary>
    public DiskNode Root { get; }

    /// <summary>
    /// True, gdy systemu nie dało się zapytać o miejsce na dysku i „zajęte” to po prostu rozmiar plików.
    /// </summary>
    public bool AllocatedIsEstimate { get; }

    /// <summary>Rozmiar klastra (Windows) używany do zaokrąglania; 1 = bez zaokrąglania.</summary>
    public long ClusterSize { get; }

    public bool IsRunning => _running;

    /// <summary>Ile plików pominięto jako kolejne twarde dowiązanie do już policzonego (Linux).</summary>
    public long HardLinkDuplicates => Interlocked.Read(ref _hardLinks);

    /// <summary>Zgłaszane na wątku roboczym po zakończeniu albo przerwaniu skanowania.</summary>
    public event Action? Completed;

    /// <summary>Liczniki bieżącego (albo ostatniego) przebiegu.</summary>
    public DiskUsageProgress Progress => new(
        Interlocked.Read(ref _files), Interlocked.Read(ref _folders), Interlocked.Read(ref _bytes),
        Volatile.Read(ref _deniedCount), Volatile.Read(ref _skipped), _current, _clock.Elapsed, _running, _cancelled);

    /// <summary>Skanuje cały korzeń. Zadanie kończy się po zeskanowaniu albo przerwaniu.</summary>
    public Task StartAsync(CancellationToken ct = default) => Start(Root, ct);

    /// <summary>
    /// Skanuje ponownie jedną gałąź (tylko gdy nic innego nie jest skanowane): jej stare sumy odejmuje od przodków,
    /// a nowe dolicza w trakcie.
    /// </summary>
    public Task RescanAsync(DiskNode node, CancellationToken ct = default)
    {
        lock (_runLock)
        {
            if (_running) throw new InvalidOperationException(L.T("Skanowanie już trwa."));
            Subtract(node, includeSelfCount: false);
            node.Reset();
        }
        return Start(node, ct);
    }

    /// <summary>Przerywa skanowanie; przeskanowane foldery zostają w drzewie (niepełne).</summary>
    public void Cancel()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    Task Start(DiskNode top, CancellationToken ct)
    {
        lock (_runLock)
        {
            if (_running) throw new InvalidOperationException(L.T("Skanowanie już trwa."));
            _running = true;
            _cancelled = false;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _runTop = top;
            _files = _folders = _bytes = 0;
            _deniedCount = _skipped = 0;
            _current = top.FullPath;
            _clock = System.Diagnostics.Stopwatch.StartNew();
            _stack.Clear();
            // Przy ponownym skanie gałęzi też od zera: dowiązania wewnątrz gałęzi liczone raz, do plików spoza niej - jeszcze raz.
            _inodes.Clear();
            _outstanding = 1;
            _stack.Push(top);

            var token = _cts.Token;
            int n = Math.Max(1, _opt.Threads);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int alive = n;
            for (int i = 0; i < n; i++)
            {
                var t = new Thread(() =>
                {
                    try { Worker(token); }
                    finally
                    {
                        if (Interlocked.Decrement(ref alive) == 0) Finish(token, done);
                    }
                })
                { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Explorer3000 zajętość" }; // i18n: bez tłumaczenia (nazwa wątku)
                t.Start();
            }
            return _task = done.Task;
        }
    }

    void Finish(CancellationToken token, TaskCompletionSource done)
    {
        _clock.Stop();
        _cancelled = token.IsCancellationRequested && !(_runTop?.IsComplete ?? true);
        _current = "";
        _stack.Clear();
        _running = false;
        try { Completed?.Invoke(); } catch { }
        done.TrySetResult();
    }

    void Worker(CancellationToken token)
    {
        var spin = 0;
        while (!token.IsCancellationRequested)
        {
            if (_stack.TryPop(out var node))
            {
                spin = 0;
                try { ScanFolder(node, token); }
                catch { /* pojedynczy folder nie może zatrzymać skanowania */ }
                finally { Interlocked.Decrement(ref _outstanding); }
                continue;
            }
            if (Volatile.Read(ref _outstanding) == 0) return;
            // Inne wątki jeszcze czytają foldery, z których mogą dojść nowe.
            if (++spin < 20) Thread.Yield();
            else Thread.Sleep(1);
        }
    }

    readonly record struct Entry(string Name, bool IsDirectory, FileAttributes Attributes, long Length, long WriteTicks, long AccessTicks = 0, bool IsMount = false);

    static readonly EnumerationOptions EnumOptions = new()
    {
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    void ScanFolder(DiskNode node, CancellationToken token)
    {
        _current = node.FullPath;
        var dirs = new List<DiskNode>();
        var files = _opt.KeepFiles || _opt.FilesListed != null ? new List<DiskFile>() : null;
        bool skipHidden = _opt.SkipHidden;
        long size = 0, alloc = 0, latest = 0, filesLatest = 0;
        int fileCount = 0;
        bool denied = false;

        try
        {
            var dirPath = node.FullPath;
            var mounts = _mountPoints;
            bool linuxStat = _linuxStat;
            var en = new FileSystemEnumerable<Entry>(dirPath, (ref FileSystemEntry e) =>
                {
                    var name = e.FileName.ToString();
                    // Punkt montowania: bez czytania atrybutów (to już byłby stat na montażu).
                    if (mounts != null && mounts.Contains(Path.Join(dirPath, name)))
                        return new Entry(name, true, FileAttributes.Directory, 0, 0, IsMount: true);
                    // Linux: ostatni dostęp przychodzi niżej z tego samego stat co rozmiar na dysku.
                    return new Entry(name, e.IsDirectory, e.Attributes, e.Length, WriteTicks(ref e), linuxStat ? 0 : AccessTicks(ref e));
                },
                EnumOptions);
            foreach (var e in en)
            {
                if (token.IsCancellationRequested) break;
                if (e.IsMount)
                {
                    Interlocked.Increment(ref _skipped); // inny system plików (np. /proc, dysk USB, montaż sieciowy)
                    continue;
                }
                if (skipHidden && IsHidden(e)) continue;
                var path = Path.Join(node.FullPath, e.Name);
                if (e.IsDirectory || (e.Attributes & FileAttributes.Directory) != 0)
                {
                    if (!ShouldDescend(path, e)) continue;
                    dirs.Add(new DiskNode(e.Name, path, node));
                    if (e.WriteTicks > latest) latest = e.WriteTicks;
                    continue;
                }

                long len = e.Length, used, ticks = e.WriteTicks, accessed = e.AccessTicks;
                if (_linuxStat && UnixNative.Stat(path, follow: false, out var st))
                {
                    len = st.Size;
                    used = st.Blocks * 512;
                    if (st.MTimeTicks > 0 && st.MTimeTicks <= DateTime.MaxValue.Ticks) ticks = st.MTimeTicks;
                    accessed = st.ATimeTicks <= DateTime.MaxValue.Ticks ? st.ATimeTicks : 0;
                    // Kolejne twarde dowiązanie do już policzonego pliku (Timeshift, flatpak): bez rozmiaru, jak w du.
                    if (st.Links > 1 && !_inodes.TryAdd((st.Dev, st.Ino), 0))
                    {
                        fileCount++;
                        Interlocked.Increment(ref _hardLinks);
                        continue;
                    }
                }
                else used = AllocatedFor(path, e.Attributes, len);

                size += len;
                alloc += used;
                fileCount++;
                if (ticks > filesLatest) filesLatest = ticks;
                files?.Add(new DiskFile
                {
                    Name = e.Name,
                    Folder = node,
                    Size = len,
                    Allocated = used,
                    Modified = ticks == 0 ? default : new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(),
                    Accessed = accessed <= 0 ? default : new DateTime(accessed, DateTimeKind.Utc).ToLocalTime(),
                });
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // Bez dostępu (albo folder zniknął w trakcie). Jeśli coś już odczytano, zostaje.
            denied = ex is not DirectoryNotFoundException;
        }

        if (filesLatest > latest) latest = filesLatest;
        node._filesSize = size;
        node._filesAllocated = alloc;
        node._filesLatestTicks = filesLatest;
        if (denied) node.MarkDenied();

        var children = dirs.ToArray();
        var fileArray = files?.ToArray() ?? Array.Empty<DiskFile>();
        // Najpierw zapowiedź dzieci (żeby folder nie uznał się za skończony za wcześnie), potem publikacja.
        Interlocked.Add(ref node._pending, children.Length);
        node.Publish(children, _opt.KeepFiles ? fileArray : Array.Empty<DiskFile>());
        if (_opt.FilesListed is { } listed && fileArray.Length > 0)
        {
            try { listed(node, fileArray); }
            catch { /* błąd odbiorcy nie zatrzymuje skanowania */ }
        }

        // Sumy w górę aż do korzenia (także ponad gałęzią skanowaną ponownie - jej stare sumy odjęto wcześniej).
        for (var a = node; a != null; a = a.Parent)
        {
            Interlocked.Add(ref a._size, size);
            Interlocked.Add(ref a._allocated, alloc);
            Interlocked.Add(ref a._files, fileCount);
            Interlocked.Add(ref a._folders, children.Length);
            if (denied) Interlocked.Increment(ref a._denied);
            DiskNode.Max(ref a._latestTicks, latest);
        }

        Interlocked.Add(ref _files, fileCount);
        Interlocked.Add(ref _folders, children.Length);
        Interlocked.Add(ref _bytes, size);
        if (denied) Interlocked.Increment(ref _deniedCount);

        if (children.Length > 0)
        {
            Interlocked.Add(ref _outstanding, children.Length);
            // Odwrotnie, żeby pierwszy folder był zdjęty jako pierwszy (kolejność jak na dysku).
            for (int i = children.Length - 1; i >= 0; i--) _stack.Push(children[i]);
        }
        CompleteOne(node);
    }

    void CompleteOne(DiskNode node)
    {
        for (var n = node; n != null; n = n.Parent)
        {
            if (Interlocked.Decrement(ref n._pending) != 0) return;
            n.MarkComplete();
            if (ReferenceEquals(n, _runTop)) return;
        }
    }

    /// <summary>
    /// Data spoza zakresu .NET (np. rok 11000 po błędnym rozpakowaniu) rzuca wyjątek, który przerywał odczyt całego
    /// folderu: znikał z sum, z szukania w treści i z duplikatów. Zostaje plik bez daty.
    /// </summary>
    static long WriteTicks(ref FileSystemEntry e)
    {
        try { return e.LastWriteTimeUtc.UtcTicks; }
        catch (ArgumentOutOfRangeException) { return 0; }
    }

    static long AccessTicks(ref FileSystemEntry e)
    {
        try { return e.LastAccessTimeUtc.UtcTicks; }
        catch (ArgumentOutOfRangeException) { return 0; }
    }

    static bool IsHidden(in Entry e) => OperatingSystem.IsWindows()
        ? (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0
        : e.Name.Length > 1 && e.Name[0] == '.';

    bool ShouldDescend(string path, in Entry e)
    {
        if (OperatingSystem.IsWindows())
        {
            if ((e.Attributes & FileAttributes.ReparsePoint) == 0) return true;
            // Junction, symlink, zamontowany wolumin i foldery chmury (OneDrive i inni dostawcy „plików na żądanie”,
            // decyzja właściciela): pomijamy. Folder chmury można przeanalizować osobno, zaczynając od niego.
            Interlocked.Increment(ref _skipped);
            return false;
        }

        if ((e.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            Interlocked.Increment(ref _skipped);
            return false;
        }
        if (_linuxStat && UnixNative.Stat(path, follow: false, out _) && UnixNative.LastDev != _rootDev)
        {
            Interlocked.Increment(ref _skipped); // inny system plików (np. /proc, zamontowany dysk)
            return false;
        }
        return true;
    }

    long AllocatedFor(string path, FileAttributes attrs, long length)
    {
        if (OperatingSystem.IsWindows() && !AllocatedIsEstimate)
        {
            const FileAttributes special = FileAttributes.Compressed | FileAttributes.SparseFile | FileAttributes.Offline
                                           | (FileAttributes)0x00040000 /* RECALL_ON_OPEN */ | (FileAttributes)0x00400000 /* RECALL_ON_DATA_ACCESS */;
            // Zwykły plik: GetCompressedFileSizeW zwraca jego rozmiar, więc wystarczy zaokrąglić do klastra
            // bez pytania systemu o każdy plik. Pytamy tylko o skompresowane, rzadkie i pliki z chmury.
            long raw = (attrs & special) != 0 ? WinNative.CompressedSize(path) ?? length : length;
            return RoundUp(raw);
        }
        return length;
    }

    long RoundUp(long bytes) => ClusterSize <= 1 ? bytes : (bytes + ClusterSize - 1) / ClusterSize * ClusterSize;

    // =====================================================================
    // Zmiany drzewa bez ponownego skanowania
    // =====================================================================

    /// <summary>Odejmuje sumy węzła od przodków; z <paramref name="includeSelfCount"/> także sam folder z licznika folderów.</summary>
    static void Subtract(DiskNode node, bool includeSelfCount)
    {
        long size = node.Size, alloc = node.Allocated;
        int files = node.Files, folders = node.Folders + (includeSelfCount ? 1 : 0), denied = node.DeniedInside;
        for (var a = node.Parent; a != null; a = a.Parent)
        {
            Interlocked.Add(ref a._size, -size);
            Interlocked.Add(ref a._allocated, -alloc);
            Interlocked.Add(ref a._files, -files);
            Interlocked.Add(ref a._folders, -folders);
            Interlocked.Add(ref a._denied, -denied);
        }
    }

    /// <summary>Usuwa folder z drzewa (np. po przeniesieniu do Kosza) i odejmuje jego sumy w górę drzewa.</summary>
    public static bool Remove(DiskNode node)
    {
        var parent = node.Parent;
        if (parent == null) return false;
        lock (parent)
        {
            var list = parent.Children.Where(c => !ReferenceEquals(c, node)).ToArray();
            if (list.Length == parent.Children.Count) return false;
            parent.SetChildren(list);
        }
        Subtract(node, includeSelfCount: true);
        node.Parent = null;
        return true;
    }

    /// <summary>Usuwa plik z drzewa i odejmuje jego rozmiar w górę drzewa.</summary>
    public static bool RemoveFile(DiskFile file)
    {
        var folder = file.Folder;
        lock (folder)
        {
            var list = folder.FileList.Where(f => !ReferenceEquals(f, file)).ToArray();
            if (list.Length == folder.FileList.Count) return false;
            folder.SetFiles(list);
        }
        Interlocked.Add(ref folder._filesSize, -file.Size);
        Interlocked.Add(ref folder._filesAllocated, -file.Allocated);
        for (var a = folder; a != null; a = a.Parent)
        {
            Interlocked.Add(ref a._size, -file.Size);
            Interlocked.Add(ref a._allocated, -file.Allocated);
            Interlocked.Add(ref a._files, -1);
        }
        return true;
    }

    // =====================================================================
    // Zestawienia
    // =====================================================================

    /// <summary>Wszystkie foldery poddrzewa (łącznie z <paramref name="root"/>), bez rekurencji.</summary>
    public static IEnumerable<DiskNode> Walk(DiskNode root)
    {
        var stack = new Stack<DiskNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            foreach (var c in n.Children) stack.Push(c);
        }
    }

    /// <summary>Największe pliki poddrzewa, od największego.</summary>
    public static List<DiskFile> TopFiles(DiskNode root, int count = 100)
    {
        var heap = new PriorityQueue<DiskFile, long>();
        foreach (var n in Walk(root))
        {
            foreach (var f in n.FileList)
            {
                if (heap.Count < count) heap.Enqueue(f, f.Size);
                else if (f.Size > heap.Peek().Size) heap.EnqueueDequeue(f, f.Size);
            }
        }
        var list = new List<DiskFile>(heap.Count);
        while (heap.Count > 0) list.Add(heap.Dequeue());
        list.Reverse();
        return list;
    }

    public static string NoExtension => L.T("(bez rozszerzenia)");

    /// <summary>Rozszerzenia plików poddrzewa z sumami, od największej sumy.</summary>
    public static List<DiskExtensionStat> Extensions(DiskNode root)
    {
        var map = new Dictionary<string, (long Size, long Alloc, int Count)>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var n in Walk(root))
        {
            foreach (var f in n.FileList)
            {
                var ext = Path.GetExtension(f.Name);
                if (ext.Length <= 1) ext = NoExtension;
                map.TryGetValue(ext, out var v);
                map[ext] = (v.Size + f.Size, v.Alloc + f.Allocated, v.Count + 1);
                total += f.Size;
            }
        }
        return map
            .Select(kv => new DiskExtensionStat(kv.Key == NoExtension ? kv.Key : kv.Key.ToLowerInvariant(), kv.Value.Size, kv.Value.Alloc, kv.Value.Count,
                total > 0 ? (double)kv.Value.Size / total : 0))
            .OrderByDescending(s => s.Size)
            .ThenBy(s => s.Extension, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Jednorazowe policzenie folderu: zwraca korzeń z sumami (Size, Allocated, Files, Folders, LatestWrite, DeniedInside).
    /// Bez <paramref name="keepFiles"/> nie trzyma listy plików, więc nadaje się do kolumny „rozmiar folderu”.
    /// Przerwanie zwraca to, co policzono (IsComplete = false).
    /// </summary>
    public static async Task<DiskNode> MeasureAsync(string path, CancellationToken ct = default, bool keepFiles = false, int threads = 2)
    {
        var scanner = new DiskUsageScanner(path, new DiskUsageOptions { KeepFiles = keepFiles, Threads = threads });
        await scanner.StartAsync(ct).ConfigureAwait(false);
        return scanner.Root;
    }
}

/// <summary>Wywołania Windows: rozmiar klastra, rozmiar skompresowany, znacznik punktu ponownej analizy.</summary>
[SupportedOSPlatform("windows")]
static class WinNative
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetDiskFreeSpaceW(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSizeW(string fileName, out uint fileSizeHigh);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        // FILETIME to dwa DWORD-y (wyrównanie 4), więc nie long.
        public uint ftCreationLow, ftCreationHigh, ftAccessLow, ftAccessHigh, ftWriteLow, ftWriteHigh;
        public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr FindFirstFileW(string fileName, out WIN32_FIND_DATAW data);

    [DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr handle);

    /// <summary>Rozmiar klastra woluminu ścieżki; 0, gdy system nie odpowie (np. niektóre udziały sieciowe).</summary>
    public static long ClusterSize(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return 0;
            if (!root.EndsWith('\\')) root += "\\";
            return GetDiskFreeSpaceW(root, out var spc, out var bps, out _, out _) ? (long)spc * bps : 0;
        }
        catch
        {
            return 0;
        }
    }

    public static long? CompressedSize(string path)
    {
        uint low = GetCompressedFileSizeW(LongPath(path), out var high);
        if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return null;
        return ((long)high << 32) | low;
    }

    /// <summary>
    /// Czy punkt ponownej analizy to „zastępca nazwy” (junction, symlink, punkt montowania) - wtedy nie wchodzimy.
    /// Gdy nie da się sprawdzić: na wszelki wypadek tak.
    /// </summary>
    public static bool IsNameSurrogate(string path)
    {
        var h = FindFirstFileW(LongPath(path), out var data);
        if (h == new IntPtr(-1)) return true;
        FindClose(h);
        if ((data.dwFileAttributes & 0x400) == 0) return false;
        return (data.dwReserved0 & 0x20000000) != 0;
    }

    /// <summary>Junction (albo punkt montowania folderu) - w odróżnieniu od dowiązania symbolicznego.</summary>
    public static bool IsJunction(string path)
    {
        var h = FindFirstFileW(LongPath(path), out var data);
        if (h == new IntPtr(-1)) return true; // nie da się sprawdzić: ostrożnie, nie wchodzimy
        FindClose(h);
        return (data.dwFileAttributes & 0x400) != 0 && data.dwReserved0 == 0xA0000003; // IO_REPARSE_TAG_MOUNT_POINT
    }

    static string LongPath(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }
}

/// <summary>
/// <c>stat</c>/<c>lstat</c> z libc bez dodatkowych bibliotek. Układ struktury jest zgodny na x64 i arm64 w polach
/// st_dev 0, st_ino 8, st_size 48, st_blocks 64, st_atim 72, st_mtim 88; st_mode i st_nlink leżą inaczej (x64: nlink 16 (8 B),
/// mode 24; arm64: mode 16, nlink 20 (4 B)). Na innych architekturach albo bez glibc <see cref="Supported"/> = false
/// i „zajęte” to rozmiar plików.
/// </summary>
static class UnixNative
{
    public readonly record struct StatInfo(long Size, long Blocks, long MTimeTicks)
    {
        public ulong Dev { get; init; }
        public ulong Ino { get; init; }
        public ulong Links { get; init; }
        public uint Mode { get; init; }
        public uint Uid { get; init; }
        public uint Gid { get; init; }
        /// <summary>Ostatni dostęp (0 = nieznany).</summary>
        public long ATimeTicks { get; init; }
        /// <summary>Czas zmiany i-węzła (ctime) - programy nie potrafią go cofnąć, w przeciwieństwie do daty pliku.</summary>
        public long CTimeTicks { get; init; }

        const uint TypeMask = 0xF000, Regular = 0x8000, Directory = 0x4000, Link = 0xA000;
        public bool IsRegular => (Mode & TypeMask) == Regular;
        public bool IsDirectory => (Mode & TypeMask) == Directory;
        public bool IsSymlink => (Mode & TypeMask) == Link;
        /// <summary>FIFO, gniazdo, urządzenie znakowe lub blokowe.</summary>
        public bool IsSpecial => Mode != 0 && !IsRegular && !IsDirectory && !IsSymlink;
    }

    [ThreadStatic] static byte[]? _buf;
    [ThreadStatic] static ulong _lastDev;
    static int _mode = -1; // -1 nieznany, 0 brak, 1 stat/lstat, 2 __xstat/__lxstat

    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    static extern int stat_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] buf);

    [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
    static extern int lstat_([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] buf);

    [DllImport("libc", EntryPoint = "__xstat", SetLastError = true)]
    static extern int xstat_(int ver, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] buf);

    [DllImport("libc", EntryPoint = "__lxstat", SetLastError = true)]
    static extern int lxstat_(int ver, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] buf);

    public static bool Supported =>
        !OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    [StructLayout(LayoutKind.Sequential)]
    struct Timespec
    {
        public long Sec, Nsec;
    }

    [DllImport("libc", EntryPoint = "utimensat", SetLastError = true)]
    static extern int utimensat_(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [In] Timespec[] times, int flags);

    /// <summary>
    /// Czas modyfikacji samego dowiązania (<c>File.SetLastWriteTimeUtc</c> na części systemów ustawia czas celu);
    /// czas dostępu bez zmian. Niepowodzenie (system plików bez czasów dowiązań) jest pomijane.
    /// </summary>
    public static void SetLinkWriteTime(string path, DateTime utc)
    {
        if (!Supported) return;
        long ticks = (utc - DateTime.UnixEpoch).Ticks, sec = Math.DivRem(ticks, TimeSpan.TicksPerSecond, out long rest);
        if (rest < 0) { sec--; rest += TimeSpan.TicksPerSecond; }
        const long Omit = (1L << 30) - 2; // UTIME_OMIT
        const int CurrentDir = -100, NoFollow = 0x100; // AT_FDCWD, AT_SYMLINK_NOFOLLOW
        try { utimensat_(CurrentDir, path, new[] { new Timespec { Nsec = Omit }, new Timespec { Sec = sec, Nsec = rest * 100 } }, NoFollow); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>st_dev z ostatniego udanego wywołania na tym wątku.</summary>
    public static ulong LastDev => _lastDev;

    public static bool Stat(string path, bool follow, out StatInfo info)
    {
        info = default;
        if (!Supported || _mode == 0) return false;
        var buf = _buf ??= new byte[256];
        int r;
        try
        {
            if (_mode != 2)
            {
                try
                {
                    r = follow ? stat_(path, buf) : lstat_(path, buf);
                    _mode = 1;
                }
                catch (EntryPointNotFoundException)
                {
                    _mode = 2;
                    return Stat(path, follow, out info);
                }
            }
            else
            {
                // Starsze glibc (przed 2.33) eksportują tylko __xstat; wersja struktury: 1 na x64, 0 na arm64.
                int ver = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? 1 : 0;
                r = follow ? xstat_(ver, path, buf) : lxstat_(ver, path, buf);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _mode = 0;
            return false;
        }
        if (r != 0) return false;
        _lastDev = BitConverter.ToUInt64(buf, 0);
        long size = BitConverter.ToInt64(buf, 48);
        long blocks = BitConverter.ToInt64(buf, 64);
        long ticks = Ticks(buf, 88), accessed = Ticks(buf, 72), changed = Ticks(buf, 104);
        bool x64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        info = new StatInfo(size, blocks, ticks)
        {
            CTimeTicks = changed,
            Dev = _lastDev,
            Ino = BitConverter.ToUInt64(buf, 8),
            Links = x64 ? BitConverter.ToUInt64(buf, 16) : BitConverter.ToUInt32(buf, 20),
            Mode = BitConverter.ToUInt32(buf, x64 ? 24 : 16),
            Uid = BitConverter.ToUInt32(buf, x64 ? 28 : 24),
            Gid = BitConverter.ToUInt32(buf, x64 ? 32 : 28),
            ATimeTicks = accessed,
        };
        return true;
    }

    /// <summary>struct timespec (sekundy, nanosekundy) jako takty .NET; 0 dla daty spoza zakresu DateTime (uszkodzony wpis).</summary>
    static long Ticks(byte[] buf, int offset)
    {
        long sec = BitConverter.ToInt64(buf, offset);
        if (sec is < -62_135_596_800 or > 253_402_300_799) return 0;
        return DateTime.UnixEpoch.Ticks + sec * TimeSpan.TicksPerSecond + BitConverter.ToInt64(buf, offset + 8) / 100;
    }
}
