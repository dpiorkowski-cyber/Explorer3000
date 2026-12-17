using System.Collections.Concurrent;
using System.ComponentModel;

namespace Explorer3000.Services;

/// <summary>Plik w grupie duplikatów. <see cref="IsMarked"/> = do usunięcia (pole wyboru w oknie).</summary>
public sealed class DuplicateFile : INotifyPropertyChanged
{
    bool _marked;

    public DuplicateFile(string path, long size, DateTime modified)
    {
        Path = path;
        Size = size;
        Modified = modified;
    }

    public string Path { get; }
    public long Size { get; }
    public DateTime Modified { get; }
    public DuplicateGroup Group { get; internal set; } = null!;

    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string ModifiedText => Modified == default ? "" : Modified.ToString("dd.MM.yyyy HH:mm");
    public string SizeText => Fmt.Size(Size);

    public bool IsMarked
    {
        get => _marked;
        set
        {
            if (_marked == value) return;
            _marked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarked)));
            Group?.Changed();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => Path;
}

/// <summary>Pliki o identycznej treści (ten sam rozmiar i SHA-256).</summary>
public sealed class DuplicateGroup : INotifyPropertyChanged
{
    public DuplicateGroup(long size, string hash, IEnumerable<DuplicateFile> files)
    {
        Size = size;
        Hash = hash;
        Files = files.OrderBy(f => f.Modified).ThenBy(f => f.Path, PathUtil.Comparer).ToList();
        foreach (var f in Files) f.Group = this;
    }

    public long Size { get; }
    public string Hash { get; }
    /// <summary>Od najstarszego.</summary>
    public List<DuplicateFile> Files { get; }
    public int Count => Files.Count;
    /// <summary>Ile miejsca zwolni zostawienie jednej kopii.</summary>
    public long Wasted => Size * Math.Max(0, Count - 1);
    public int MarkedCount => Files.Count(f => f.IsMarked);

    public string SizeText => Fmt.Size(Size);
    public string WastedText => Fmt.Size(Wasted);
    /// <summary>Nagłówek grupy: „3 kopie po 12,4 MB · do odzyskania 24,8 MB”.</summary>
    public string Header => L.T($"{Count} {L.Pl(Count, "kopia", "kopie", "kopii")} po {SizeText} · do odzyskania {WastedText}");

    internal void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarkedCount)));
    public event PropertyChangedEventHandler? PropertyChanged;
}

public enum DuplicateStage { Listing, Prefix, Full, Done }

/// <summary>Stan szukania do paska postępu.</summary>
public sealed record DuplicateProgress(DuplicateStage Stage, long Files, long Candidates, long Hashed, long BytesToHash, long BytesHashed,
    int Groups, int Errors, string CurrentPath, TimeSpan Elapsed, bool Running, bool Cancelled)
{
    /// <summary>Postęp liczenia skrótów 0..1 (null w trakcie listowania).</summary>
    public double? Fraction => Stage is DuplicateStage.Listing || BytesToHash <= 0 ? null : Math.Clamp((double)BytesHashed / BytesToHash, 0, 1);
}

public sealed class DuplicateOptions
{
    /// <summary>Pomija pliki mniejsze niż 1 KB (puste pomijane zawsze).</summary>
    public bool SkipSmall { get; init; } = true;
    public const long SmallLimit = 1024;
    /// <summary>
    /// Pomija ukryte pliki i foldery (Windows: atrybut ukryty albo systemowy, Linux: nazwa od kropki). W oknie duplikatów
    /// to pole „Uwzględnij pliki ukryte” (D17), niezależne od „Pokaż ukryte” listy plików.
    /// </summary>
    public bool SkipHidden { get; init; } = true;
    /// <summary>Ile plików czytać naraz przy liczeniu skrótów.</summary>
    public int Threads { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 4);
}

/// <summary>Reguła zaznaczania kopii do usunięcia (D7).</summary>
public enum DuplicateKeep { Oldest, Newest, InFolder }

/// <summary>Co faktycznie zostanie usunięte (po zabezpieczeniach) i co pominięto.</summary>
public sealed record DuplicateDeletePlan(IReadOnlyList<DuplicateFile> Files, long Bytes, int GroupsAllMarked, int GroupsKeptMissing);

/// <summary>
/// Szukanie duplikatów w kilku folderach: (1) lista plików skanerem analizy zajętości (bez dowiązań, punktów montowania,
/// folderów chmury), pomija puste i opcjonalnie małe; (2) grupy po rozmiarze; (3) SHA-256 pierwszych 64 KB;
/// (4) pełny SHA-256 tylko dla plików większych niż 64 KB, których początek się zgadza. Kilka wątków, przerywalne.
/// </summary>
public sealed class DuplicateFinder
{
    public const int PrefixBytes = 64 * 1024;

    readonly List<string> _roots;
    readonly DuplicateOptions _opt;
    long _files, _candidates, _hashed, _bytesToHash, _bytesHashed;
    int _groups, _errors;
    volatile string _current = "";
    volatile bool _running, _cancelled;
    volatile DuplicateStage _stage = DuplicateStage.Listing;
    System.Diagnostics.Stopwatch _clock = new();

    public DuplicateFinder(IEnumerable<string> roots, DuplicateOptions? options = null)
    {
        _roots = roots.Select(PathUtil.Normalize).Distinct(PathUtil.Comparer).ToList();
        // Folder leżący w innym z listy i tak zostanie przejrzany - bez podwójnego skanowania.
        _roots = _roots.Where(r => !_roots.Any(o => !PathUtil.SamePath(o, r) && PathUtil.IsSameOrInside(r, o))).ToList();
        _opt = options ?? new DuplicateOptions();
    }

    public IReadOnlyList<string> Roots => _roots;

    public DuplicateProgress Progress => new(_stage, Interlocked.Read(ref _files), Interlocked.Read(ref _candidates), Interlocked.Read(ref _hashed),
        Interlocked.Read(ref _bytesToHash), Interlocked.Read(ref _bytesHashed), Volatile.Read(ref _groups), Volatile.Read(ref _errors),
        _current, _clock.Elapsed, _running, _cancelled);

    /// <summary>Szuka; przerwanie zwraca grupy znalezione do tej chwili (zwykle puste, bo grupy powstają na końcu etapów).</summary>
    public async Task<List<DuplicateGroup>> RunAsync(CancellationToken ct = default)
    {
        _running = true;
        _cancelled = false;
        _clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            return await Task.Run(() => Run(ct), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _cancelled = ct.IsCancellationRequested;
            _clock.Stop();
            _current = "";
            _stage = DuplicateStage.Done;
            _running = false;
        }
    }

    List<DuplicateGroup> Run(CancellationToken ct)
    {
        // 1. Lista plików.
        _stage = DuplicateStage.Listing;
        long min = _opt.SkipSmall ? DuplicateOptions.SmallLimit : 1;
        var all = new ConcurrentDictionary<string, DuplicateFile>(PathUtil.Comparer);
        foreach (var root in _roots)
        {
            if (ct.IsCancellationRequested) return new();
            var scanner = new DiskUsageScanner(root, new DiskUsageOptions
            {
                KeepFiles = false,
                SkipHidden = _opt.SkipHidden,
                FilesListed = (node, files) =>
                {
                    _current = node.FullPath;
                    foreach (var f in files)
                    {
                        Interlocked.Increment(ref _files);
                        if (f.Size < min) continue;
                        all.TryAdd(f.FullPath, new DuplicateFile(f.FullPath, f.Size, f.Modified));
                    }
                },
            });
            scanner.StartAsync(ct).GetAwaiter().GetResult();
        }
        if (ct.IsCancellationRequested) return new();

        // 2. Ten sam rozmiar, bez kolejnych nazw tego samego pliku (twarde dowiązania - D18).
        var bySize = all.Values.GroupBy(f => f.Size).Where(g => g.Count() > 1).Select(g => g.ToList()).ToList();
        var candidates = WithoutHardLinks(bySize.SelectMany(g => g).ToList(), ct);
        if (ct.IsCancellationRequested) return new();
        candidates = candidates.GroupBy(f => f.Size).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        Interlocked.Exchange(ref _candidates, candidates.Count);
        Interlocked.Exchange(ref _bytesToHash, candidates.Sum(f => Math.Min(f.Size, PrefixBytes)));

        // 3. Skrót początku.
        _stage = DuplicateStage.Prefix;
        var prefix = Hash(candidates, PrefixBytes, ct);
        if (ct.IsCancellationRequested) return new();

        var groups = new List<DuplicateGroup>();
        var needFull = new List<List<DuplicateFile>>();
        foreach (var g in candidates.Where(prefix.ContainsKey).GroupBy(f => (f.Size, prefix[f])).Where(g => g.Count() > 1))
        {
            // Plik nie większy niż 64 KB: skrót początku jest skrótem całości.
            if (g.Key.Size <= PrefixBytes) groups.Add(new DuplicateGroup(g.Key.Size, g.Key.Item2, g));
            else needFull.Add(g.ToList());
        }
        Volatile.Write(ref _groups, groups.Count);

        // 4. Pełny SHA-256.
        _stage = DuplicateStage.Full;
        var big = needFull.SelectMany(g => g).ToList();
        Interlocked.Exchange(ref _hashed, 0);
        Interlocked.Exchange(ref _bytesHashed, 0);
        Interlocked.Exchange(ref _bytesToHash, big.Sum(f => f.Size));
        var full = Hash(big, -1, ct);
        if (ct.IsCancellationRequested) return new();
        foreach (var g in big.Where(full.ContainsKey).GroupBy(f => (f.Size, full[f])).Where(g => g.Count() > 1))
            groups.Add(new DuplicateGroup(g.Key.Size, g.Key.Item2, g));

        Volatile.Write(ref _groups, groups.Count);
        return groups.OrderByDescending(g => g.Wasted).ThenBy(g => g.Files[0].Path, PathUtil.Comparer).ToList();
    }

    /// <summary>Ile nazw pominięto jako kolejne twarde dowiązanie do pliku, który już jest na liście (D18).</summary>
    public long HardLinks => Interlocked.Read(ref _hardLinks);
    long _hardLinks;

    /// <summary>
    /// Twarde dowiązania (D18): kilka nazw tego samego pliku to jeden plik, nie duplikat - zostaje jedna nazwa
    /// (pierwsza według ścieżki). Sprawdzane tylko pliki z więcej niż jednym dowiązaniem. Skaner zajętości na Linuxie
    /// odrzuca je już w obrębie jednego folderu startowego; tu - także między kilkoma folderami i na Windows.
    /// </summary>
    List<DuplicateFile> WithoutHardLinks(List<DuplicateFile> files, CancellationToken ct)
    {
        var ids = new ConcurrentDictionary<DuplicateFile, FileIdentity.Id>();
        try
        {
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _opt.Threads), CancellationToken = ct }, f =>
            {
                if (FileIdentity.Get(f.Path) is { Links: > 1 } id) ids[f] = id;
            });
        }
        catch (OperationCanceledException) { return files; }
        if (ids.IsEmpty) return files;

        var drop = new HashSet<DuplicateFile>();
        foreach (var g in ids.GroupBy(kv => kv.Value.Key).Where(g => g.Count() > 1))
            foreach (var kv in g.OrderBy(kv => kv.Key.Path, PathUtil.Comparer).Skip(1))
                drop.Add(kv.Key);
        Interlocked.Add(ref _hardLinks, drop.Count);
        return drop.Count == 0 ? files : files.Where(f => !drop.Contains(f)).ToList();
    }

    /// <summary>SHA-256 plików (pierwszych <paramref name="limit"/> bajtów albo całych); pliki z błędem odczytu odpadają.</summary>
    ConcurrentDictionary<DuplicateFile, string> Hash(List<DuplicateFile> files, long limit, CancellationToken ct)
    {
        var result = new ConcurrentDictionary<DuplicateFile, string>();
        try
        {
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _opt.Threads), CancellationToken = ct }, f =>
            {
                _current = f.Path;
                try
                {
                    result[f] = Hasher.Sha256(f.Path, ct, limit, n => Interlocked.Add(ref _bytesHashed, n));
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    Interlocked.Increment(ref _errors);
                }
                Interlocked.Increment(ref _hashed);
            });
        }
        catch (OperationCanceledException) { }
        return result;
    }

    // =====================================================================
    // Zaznaczanie i usuwanie
    // =====================================================================

    /// <summary>
    /// Zaznacza kopie według reguły (D7): zostaje najstarsza / najnowsza (jedna na grupę), albo wszystkie leżące
    /// w <paramref name="folder"/>. Grupa bez kopii w tym folderze albo cała w nim - bez zaznaczeń. Zwraca liczbę grup
    /// z czymś zaznaczonym.
    /// </summary>
    public static int Mark(IEnumerable<DuplicateGroup> groups, DuplicateKeep rule, string? folder = null)
    {
        int touched = 0;
        foreach (var g in groups)
        {
            HashSet<DuplicateFile> keep;
            switch (rule)
            {
                case DuplicateKeep.Newest:
                    keep = new() { g.Files.OrderByDescending(f => f.Modified).ThenBy(f => f.Path, PathUtil.Comparer).First() };
                    break;
                case DuplicateKeep.InFolder when folder != null:
                    keep = g.Files.Where(f => PathUtil.IsSameOrInside(f.Path, folder)).ToHashSet();
                    if (keep.Count == 0 || keep.Count == g.Count) keep = g.Files.ToHashSet(); // nic do zaznaczenia
                    break;
                default:
                    keep = new() { g.Files.OrderBy(f => f.Modified).ThenBy(f => f.Path, PathUtil.Comparer).First() };
                    break;
            }
            foreach (var f in g.Files) f.IsMarked = !keep.Contains(f);
            if (keep.Count < g.Count) touched++;
        }
        return touched;
    }

    public static void ClearMarks(IEnumerable<DuplicateGroup> groups)
    {
        foreach (var g in groups)
            foreach (var f in g.Files) f.IsMarked = false;
    }

    /// <summary>
    /// Zabezpieczenie przed utratą danych: z grupy, w której zaznaczono wszystkie kopie, nie usuwa nic; nie usuwa też,
    /// gdy żadna z zostawianych kopii nie leży już na dysku z tym samym rozmiarem (np. usunięta w międzyczasie).
    /// </summary>
    public static DuplicateDeletePlan PlanDelete(IEnumerable<DuplicateGroup> groups)
    {
        var files = new List<DuplicateFile>();
        long bytes = 0;
        int allMarked = 0, keptMissing = 0;
        foreach (var g in groups)
        {
            var marked = g.Files.Where(f => f.IsMarked).ToList();
            if (marked.Count == 0) continue;
            var kept = g.Files.Where(f => !f.IsMarked).ToList();
            if (kept.Count == 0)
            {
                allMarked++;
                continue;
            }
            if (!kept.Any(StillThere))
            {
                keptMissing++;
                continue;
            }
            files.AddRange(marked);
            bytes += marked.Sum(f => f.Size);
        }
        return new DuplicateDeletePlan(files, bytes, allMarked, keptMissing);
    }

    static bool StillThere(DuplicateFile f)
    {
        try
        {
            var fi = new FileInfo(f.Path);
            return fi.Exists && fi.Length == f.Size;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Po usunięciu: wyrzuca pliki, których już nie ma, i grupy z mniej niż dwiema kopiami. Zwraca nową listę grup.</summary>
    public static List<DuplicateGroup> Forget(IEnumerable<DuplicateGroup> groups, IEnumerable<string> removed)
    {
        var gone = removed.ToHashSet(PathUtil.Comparer);
        var list = new List<DuplicateGroup>();
        foreach (var g in groups)
        {
            var left = g.Files.Where(f => !gone.Contains(f.Path)).ToList();
            if (left.Count < 2) continue;
            if (left.Count == g.Count)
            {
                list.Add(g);
                continue;
            }
            var ng = new DuplicateGroup(g.Size, g.Hash, left.Select(f => new DuplicateFile(f.Path, f.Size, f.Modified) { IsMarked = f.IsMarked }));
            list.Add(ng);
        }
        return list;
    }
}

/// <summary>
/// Tożsamość pliku niezależna od nazwy: Windows - numer seryjny woluminu i identyfikator pliku NTFS
/// (GetFileInformationByHandle), Linux - urządzenie i i-węzeł (<c>lstat</c>). Do rozpoznawania twardych dowiązań.
/// </summary>
public static class FileIdentity
{
    /// <summary>Tożsamość i liczba dowiązań (nazw) pliku.</summary>
    public readonly record struct Id(ulong Volume, ulong IndexHigh, ulong IndexLow, ulong Links)
    {
        public (ulong, ulong, ulong) Key => (Volume, IndexHigh, IndexLow);
    }

    /// <summary>Null, gdy system nie odpowie (brak dostępu, plik zniknął, nieobsługiwany system plików).</summary>
    public static Id? Get(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WinFileId.Get(path);
            if (UnixNative.Stat(path, follow: false, out var st) && st.IsRegular)
                return new Id(st.Dev, 0, st.Ino, st.Links);
        }
        catch { }
        return null;
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
static class WinFileId
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

    const uint FileReadAttributes = 0x80;
    const uint ShareAll = 0x1 | 0x2 | 0x4;
    const uint OpenExisting = 3;
    const uint FlagBackupSemantics = 0x02000000, FlagOpenReparsePoint = 0x00200000;

    public static FileIdentity.Id? Get(string path)
    {
        // Same atrybuty (bez prawa odczytu treści) - działa też na plikach otwartych przez inne programy.
        using var h = CreateFileW(LongPath(path), FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting,
            FlagBackupSemantics | FlagOpenReparsePoint, IntPtr.Zero);
        if (h.IsInvalid) return null;
        if (!GetFileInformationByHandle(h, out var i)) return null;
        return new FileIdentity.Id(i.VolumeSerialNumber, i.FileIndexHigh, i.FileIndexLow, i.NumberOfLinks);
    }

    static string LongPath(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }
}

/// <summary>Wiersz płaskiej listy w oknie duplikatów: nagłówek grupy albo plik.</summary>
public sealed class DuplicateRow : INotifyPropertyChanged
{
    DuplicateRow(DuplicateGroup group, DuplicateFile? file)
    {
        Group = group;
        File = file;
        if (file != null) file.PropertyChanged += (_, e) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarked)));
    }

    public static IEnumerable<DuplicateRow> For(DuplicateGroup g)
    {
        yield return new DuplicateRow(g, null);
        foreach (var f in g.Files) yield return new DuplicateRow(g, f);
    }

    public DuplicateGroup Group { get; }
    public DuplicateFile? File { get; }
    public bool IsGroup => File == null;
    public bool IsFile => File != null;

    public bool IsMarked
    {
        get => File?.IsMarked ?? false;
        set
        {
            if (File != null) File.IsMarked = value;
        }
    }

    /// <summary>Kolumna nazwy: nagłówek grupy albo nazwa pliku.</summary>
    public string Name => File?.Name ?? Group.Header;
    public string FolderText => File?.Folder ?? "";
    public string ModifiedText => File?.ModifiedText ?? "";
    public string SizeText => File?.SizeText ?? "";
    public string Path => File?.Path ?? "";

    public event PropertyChangedEventHandler? PropertyChanged;
}
