using System.Collections.Concurrent;

namespace Explorer3000.Services;

/// <summary>Co porządkujemy i z czym porównujemy.</summary>
/// <param name="Source">Porządkowany folder.</param>
/// <param name="Places">Miejsca, w których szukamy tych samych plików.</param>
/// <param name="Lists">Gotowe listy sum SHA-256 (<c>sha256sum</c>): tych plików nie trzeba już czytać.</param>
public sealed record TidyRequest(string Source, IReadOnlyList<string> Places, IReadOnlyList<string> Lists);

public enum TidyStage { Source, Places, Starts, Contents, Done }

/// <param name="Files">Znalezione pliki, w obu miejscach.</param>
/// <param name="Known">Pliki, których suma była już znana.</param>
public sealed record TidyProgress(TidyStage Stage, long Files, long ToRead, long Read, long BytesToRead, long BytesRead, int Known, string Current)
{
    /// <summary>Ułamek całości; null, dopóki nie wiadomo, ile zostało.</summary>
    public double? Fraction => Stage is TidyStage.Starts or TidyStage.Contents && BytesToRead > 0 ? Math.Clamp((double)BytesRead / BytesToRead, 0, 1) : null;
}

/// <summary>
/// Przegląd do Porządków: drzewo folderu, rozpoznane śmieci, a dla reszty te same pliki w innych miejscach. Sumę liczy
/// tylko tam, gdzie zgadza się rozmiar, a nie ma jej na gotowej liście ani z poprzedniego przeglądu.
/// </summary>
public sealed class TidyScan(TidyRequest request)
{
    /// <summary>Tyle bajtów początku wystarcza, żeby odrzucić większość plików o przypadkiem równym rozmiarze.</summary>
    const int StartBytes = 64 * 1024;
    const long LargeSize = 100L << 20;
    const int LargeYears = 2, VideoYears = 3;

    /// <summary>Plik, którego rozmiar powtarza się gdzieś jeszcze.</summary>
    sealed class Candidate
    {
        public TidyFile? Here { get; init; }
        public TidyPlaceFile? There { get; init; }
        public long Size { get; init; }
        public Sum256? Sum { get; set; }
        public Sum256? Start { get; set; }
        public string Path => There?.Path ?? Here!.Value.Path;
        public long Ticks => There?.ModifiedTicks ?? FileDate.TicksOf(Here!.Value.File);
    }

    long _files, _toRead, _read, _bytesToRead, _bytesRead;
    int _known, _computed, _unreadable;
    volatile string _current = "";
    volatile TidyStage _stage;

    /// <summary>Plik z zapisanymi sumami (testy podmieniają).</summary>
    internal string? SumsPath { get; init; }
    internal DateTime Now { get; init; } = DateTime.Now;
    /// <summary>Czy dysk zapisuje daty otwarcia (testy podmieniają).</summary>
    internal AccessTimeInfo? Access { get; init; }
    LastUse _use = null!;

    public TidyProgress Progress => new(_stage, Interlocked.Read(ref _files), Interlocked.Read(ref _toRead), Interlocked.Read(ref _read),
        Interlocked.Read(ref _bytesToRead), Interlocked.Read(ref _bytesRead), Volatile.Read(ref _known), _current);

    /// <summary>Przerwanie rzuca <see cref="OperationCanceledException"/>; policzone już sumy zostają na następny raz.</summary>
    public Task<TidyIndex> RunAsync(CancellationToken ct) => Task.Run(() => Run(ct), CancellationToken.None);

    TidyIndex Run(CancellationToken ct)
    {
        _stage = TidyStage.Source;
        var source = PathUtil.Normalize(request.Source);
        _use = new LastUse(Access ?? AccessTimes.For(source));
        var scanner = new DiskUsageScanner(source, new DiskUsageOptions
        {
            FilesListed = (node, files) =>
            {
                _current = node.FullPath;
                Interlocked.Add(ref _files, files.Count);
            },
        });
        scanner.StartAsync(ct).GetAwaiter().GetResult();
        ct.ThrowIfCancellationRequested();
        TidyQuarantine.Hide(scanner.Root);

        var notes = TidyJunk.Find(scanner, ct);
        var folders = Build(scanner.Root, notes);

        // Rozmiary plików, które warto z czymś porównać (śmieci nie).
        var sizes = new Dictionary<long, List<Candidate>>();
        foreach (var folder in folders.Values)
        {
            ct.ThrowIfCancellationRequested();
            var files = folder.Node.FileList;
            for (int i = 0; i < files.Count; i++)
            {
                if (folder.Groups[i] == TidyGroup.Junk || files[i].Size == 0) continue;
                if (!sizes.TryGetValue(files[i].Size, out var same)) sizes[files[i].Size] = same = new List<Candidate>(1);
                same.Add(new Candidate { Here = new TidyFile(folder, i), Size = files[i].Size });
            }
        }

        _stage = TidyStage.Places;
        var places = PlacesToScan(source);
        foreach (var place in places) ScanPlace(place, source, sizes, ct);

        var groups = sizes.Values.Where(g => g.Count > 1).ToList();
        sizes = null!;
        var candidates = groups.SelectMany(g => g).ToList();
        var unusedLists = new List<string>();
        using (var sums = Known(candidates, source, places, unusedLists))
            Compare(groups, sums, ct);

        // Jedna treść: wszystkie jej miejsca, bez drugiej nazwy tego samego pliku (twarde dowiązanie, drugi montaż).
        var copies = new Dictionary<Sum256, TidyCopies>();
        foreach (var same in candidates.Where(c => c.Sum != null).GroupBy(c => c.Sum!.Value).Where(g => g.Count() > 1 && g.Any(c => c.Here != null)))
        {
            ct.ThrowIfCancellationRequested();
            var found = new TidyCopies();
            var seen = new HashSet<(ulong, ulong, ulong)>();
            foreach (var c in same.OrderBy(c => c.There != null))
            {
                if (FileIdentity.Of(c.Path, follow: false) is { } id && !seen.Add(id.Key)) continue;
                if (c.There != null) found.Places.Add(c.There);
                else found.Here.Add(c.Here!.Value);
            }
            if (found.Places.Count + found.Here.Count < 2) continue;
            copies[same.Key] = found;
            // Z kilku kopii w samym folderze jedna jest „tą właściwą”: najkrótsza ścieżka poza folderem z nazwą kopii.
            found.Here.Sort((a, b) => Order(a).CompareTo(Order(b)));
            foreach (var c in same.Where(c => c.Here != null))
            {
                var here = c.Here!.Value;
                (here.Folder.Sums ??= new Sum256?[here.Folder.Groups.Length])[here.Index] = same.Key;
            }
            bool elsewhere = found.Places.Count > 0;
            foreach (var extra in elsewhere ? found.Here : found.Here.Skip(1)) extra.Folder.Groups[extra.Index] = elsewhere ? TidyGroup.Same : TidyGroup.SameHere;
        }

        Total(folders[scanner.Root]);
        _stage = TidyStage.Done;
        return new TidyIndex(request, scanner, folders, copies, notes)
        {
            Unreadable = _unreadable,
            Use = _use,
            OtherDisk = places.Count > 0 && places.All(p => PhysicalDisks.AreDifferent(source, p)),
            KnownSums = _known,
            ComputedSums = _computed,
            UnusedLists = unusedLists,
        };
    }

    static (bool Backup, int Depth, string Path) Order(TidyFile f) =>
        (DiskPatterns.LooksLikeBackup(f.Folder.Node), f.Folder.Node.Depth, f.Path);

    /// <summary>Drzewo z grupami według nazwy i rozmiaru. „Masz tę samą kopię” dochodzi po porównaniu.</summary>
    Dictionary<DiskNode, TidyFolder> Build(DiskNode root, Dictionary<DiskNode, string> junk)
    {
        var folders = new Dictionary<DiskNode, TidyFolder>();
        var stack = new Stack<(DiskNode Node, TidyFolder? Parent, bool Junk)>();
        stack.Push((root, null, false));
        while (stack.TryPop(out var at))
        {
            bool isJunk = at.Junk || junk.ContainsKey(at.Node);
            var folder = new TidyFolder(at.Node);
            folders[at.Node] = folder;
            at.Parent?.Children.Add(folder);
            for (int i = 0; i < folder.Groups.Length; i++)
                folder.Groups[i] = isJunk || TidyJunk.IsJunk(at.Node.FileList[i]) ? TidyGroup.Junk : ByKind(at.Node.FileList[i]);
            foreach (var c in at.Node.Children)
                if (c.Files > 0) stack.Push((c, folder, isJunk));
        }
        return folders;
    }

    TidyGroup ByKind(DiskFile f)
    {
        var ext = Path.GetExtension(f.Name);
        if (TidyKinds.Videos.Contains(ext)) return _use.IsBefore(f, Now.AddYears(-VideoYears)) ? TidyGroup.OldVideos : TidyGroup.Media;
        if (TidyKinds.Media.Contains(ext)) return TidyGroup.Media;
        if (TidyKinds.Documents.Contains(ext)) return TidyGroup.Documents;
        return f.Size >= LargeSize && _use.IsBefore(f, Now.AddYears(-LargeYears)) ? TidyGroup.Large : TidyGroup.Other;
    }

    static void Total(TidyFolder folder)
    {
        for (int i = 0; i < folder.Groups.Length; i++)
        {
            folder.Counts[(int)folder.Groups[i]]++;
            folder.Sizes[(int)folder.Groups[i]] += folder.Node.FileList[i].Size;
        }
        foreach (var c in folder.Children)
        {
            Total(c);
            for (int g = 0; g < TidyFolder.GroupCount; g++)
            {
                folder.Counts[g] += c.Counts[g];
                folder.Sizes[g] += c.Sizes[g];
            }
        }
    }

    // ------------------------------------------------------------------ porównywane miejsca

    /// <summary>Bez miejsc w środku porządkowanego folderu (te kopie i tak widać) i bez powtórzeń.</summary>
    List<string> PlacesToScan(string source)
    {
        var all = request.Places.Select(PathUtil.Normalize).Where(p => !PathUtil.IsSameOrInside(p, source)).Distinct(PathUtil.Comparer).ToList();
        return all.Where(p => !all.Any(o => !PathUtil.SamePath(o, p) && PathUtil.IsSameOrInside(p, o))).ToList();
    }

    void ScanPlace(string place, string source, Dictionary<long, List<Candidate>> sizes, CancellationToken ct)
    {
        new DiskUsageScanner(place, new DiskUsageOptions
        {
            KeepFiles = false,
            FilesListed = (node, files) =>
            {
                _current = node.FullPath;
                if (PathUtil.IsSameOrInside(node.FullPath, source) || IsFleeting(node, place)) return;
                Interlocked.Add(ref _files, files.Count);
                foreach (var f in files)
                    if (sizes.TryGetValue(f.Size, out var same)) // sam słownik się już nie zmienia
                        lock (same) same.Add(new Candidate { There = new TidyPlaceFile(f.FullPath, f.Size, FileDate.TicksOf(f)), Size = f.Size });
            },
        }).StartAsync(ct).GetAwaiter().GetResult();
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Kosz, pamięć podręczna, kwarantanna i migawki systemu to nie kopia, na której można polegać: zaraz mogą zniknąć.</summary>
    static bool IsFleeting(DiskNode node, string place)
    {
        for (var n = node; n != null; n = n.Parent)
        {
            var name = DiskPatterns.NameOf(n);
            if (name is ".cache" or ".Trash" or TreeCopy.DeletedStaging or TidyQuarantine.FolderName or ".snapshots" or "timeshift" || name.StartsWith(".Trash-", StringComparison.Ordinal)
                || name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
                || name == "Trash" && n.FullPath.EndsWith("/.local/share/Trash", StringComparison.Ordinal)
                || name.Equals("Temp", StringComparison.OrdinalIgnoreCase) && n.FullPath.EndsWith(@"\AppData\Local\Temp", StringComparison.OrdinalIgnoreCase)
                || name.Equals("INetCache", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ sumy

    /// <summary>Wpisuje sumy, które już ktoś policzył: gotowe listy i poprzednie przeglądy.</summary>
    TidySums Known(List<Candidate> candidates, string source, List<string> places, List<string> unusedLists)
    {
        var byPath = new Dictionary<string, Candidate>(candidates.Count, PathUtil.Comparer);
        foreach (var c in candidates) byPath.TryAdd(c.Path, c);

        foreach (var list in request.Lists)
        {
            _current = list;
            var entries = Checksums.Load(list);
            // Lista bez ścieżek bezwzględnych mówi o folderze, w którym ją zrobiono: jej własnym albo którymś z przeglądanych.
            var bases = places.Prepend(source).Prepend(Path.GetDirectoryName(Path.GetFullPath(list))!);
            var sample = entries.Where((_, i) => i % Math.Max(1, entries.Count / 200) == 0).ToList();
            var (root, hits) = bases.Select(b => (b, sample.Count(e => File.Exists(Path.Join(b, e.Name))))).MaxBy(b => b.Item2);
            if (hits == 0 && !sample.Any(e => Path.IsPathRooted(e.Name) && File.Exists(e.Name)))
            {
                unusedLists.Add(list);
                continue;
            }
            // Plik zmieniony po zrobieniu listy ma już inną sumę.
            long made = File.GetLastWriteTimeUtc(list).AddSeconds(2).Ticks;
            foreach (var e in entries)
                if (byPath.TryGetValue(Path.IsPathRooted(e.Name) ? e.Name : Path.Join(root, e.Name), out var c) && c.Sum == null && c.Ticks <= made
                    && Sum256.Parse(e.Hash) is { } sum) Take(c, sum);
        }

        return TidySums.Open((folder, name, size, ticks, changed, sum) =>
        {
            // Czas zmiany wpisu: są programy, które po zapisie przywracają datę pliku. Windows przesuwa go przy samym czytaniu.
            if (byPath.TryGetValue(Path.Join(folder, name), out var c) && c.Sum == null && c.Size == size && c.Ticks == ticks
                && (OperatingSystem.IsWindows() || FileStamp.Of(c.Path)?.Changed == changed)) Take(c, sum);
        }, SumsPath);

        void Take(Candidate c, Sum256 sum)
        {
            c.Sum = sum;
            _known++;
        }
    }

    void Compare(List<List<Candidate>> groups, TidySums sums, CancellationToken ct)
    {
        // Najpierw początki: w grupie bez brakujących sum nie ma czego czytać, a w pozostałych czytamy też początki znanych.
        var open = groups.Where(g => g.Any(c => c.Sum == null)).ToList();
        _stage = TidyStage.Starts;
        var starts = open.Where(g => g[0].Size > StartBytes).SelectMany(g => g).ToList();
        Interlocked.Exchange(ref _toRead, starts.Count);
        Interlocked.Exchange(ref _bytesToRead, (long)starts.Count * StartBytes);
        Read(starts, c => c.Start = Sum256.Parse(Hasher.Sha256(c.Path, ct, StartBytes, Count)), ct);

        var missing = open.Where(g => g[0].Size <= StartBytes).SelectMany(g => g).Where(c => c.Sum == null).ToList();
        foreach (var g in open.Where(g => g[0].Size > StartBytes))
            missing.AddRange(g.Where(c => c.Start != null).GroupBy(c => c.Start!.Value).Where(s => s.Count() > 1).SelectMany(s => s).Where(c => c.Sum == null));
        _stage = TidyStage.Contents;
        Interlocked.Exchange(ref _read, 0);
        Interlocked.Exchange(ref _bytesRead, 0);
        Interlocked.Exchange(ref _toRead, missing.Count);
        Interlocked.Exchange(ref _bytesToRead, missing.Sum(c => c.Size));
        Read(missing, c =>
        {
            var before = FileStamp.Of(c.Path);
            var sum = Sum256.Parse(Hasher.Sha256(c.Path, ct, c.Size <= StartBytes ? StartBytes + 1 : -1, Count));
            // Zmieniony w trakcie albo od czasu przeglądu: nie wiemy, co w nim teraz jest.
            if (before is not { } b || b.Size != c.Size || b.Modified != c.Ticks || !Unchanged(b, FileStamp.Of(c.Path))) return;
            c.Sum = sum;
            Interlocked.Increment(ref _computed);
            sums.Add(c.Path, c.Size, c.Ticks, b.Changed, sum!.Value);
        }, ct);

        void Count(int bytes) => Interlocked.Add(ref _bytesRead, bytes);
    }

    /// <summary>W Windows czas zmiany wpisu może przesunąć samo otwarcie z „nie zmieniaj daty dostępu”.</summary>
    static bool Unchanged(FileStamp was, FileStamp? now) =>
        now is { } n && n.Size == was.Size && n.Modified == was.Modified && (n.Changed == was.Changed || OperatingSystem.IsWindows());

    /// <summary>Kilka plików naraz z szybkiego dysku, po kolei z talerzowego i USB. Różne dyski czytamy równocześnie.</summary>
    void Read(List<Candidate> files, Action<Candidate> read, CancellationToken ct)
    {
        var disks = new Dictionary<string, (string Key, bool Slow)>(StringComparer.Ordinal);
        (string Key, bool Slow) DiskOf(Candidate c)
        {
            var root = c.Here != null ? request.Source : request.Places.FirstOrDefault(p => PathUtil.IsSameOrInside(c.Path, PathUtil.Normalize(p))) ?? "";
            if (!disks.TryGetValue(root, out var disk))
            {
                bool slow = PhysicalDisks.IsSlow(root, out var names);
                disks[root] = disk = (string.Join('|', names.Order(StringComparer.Ordinal)), slow);
            }
            return disk;
        }
        var work = files.GroupBy(DiskOf).ToList();
        Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, work.Count), CancellationToken = ct }, disk =>
        {
            var ordered = disk.OrderBy(c => c.Path, StringComparer.Ordinal).ToList(); // sąsiedzi z folderu leżą zwykle obok siebie
            var options = new ParallelOptions { MaxDegreeOfParallelism = disk.Key.Slow ? 1 : Math.Clamp(Environment.ProcessorCount, 2, 4), CancellationToken = ct };
            Parallel.ForEach(Partitioner.Create(ordered, EnumerablePartitionerOptions.NoBuffering), options, c =>
            {
                _current = c.Path;
                try { read(c); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Interlocked.Increment(ref _unreadable); }
                Interlocked.Increment(ref _read);
            });
        });
    }
}

/// <summary>Rodzaje plików do grup „zdjęcia, filmy i muzyka” oraz „dokumenty”.</summary>
static class TidyKinds
{
    public static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".avi", ".mkv", ".webm", ".wmv", ".mpg", ".mpeg", ".mts", ".m2ts", ".vob", ".3gp", ".flv", ".ogv", ".mod",
    };

    /// <summary>Zdjęcia i dźwięk; filmy są osobno.</summary>
    public static readonly HashSet<string> Media = new(Preview.ImageExtensions, StringComparer.OrdinalIgnoreCase)
    {
        ".heic", ".heif", ".avif", ".jxl", ".tif", ".tiff", ".cr2", ".cr3", ".crw", ".nef", ".nrw", ".arw", ".orf", ".rw2", ".raf", ".dng", ".pef", ".srw",
        ".psd", ".xcf", ".kra",
        ".mp3", ".flac", ".wav", ".ogg", ".oga", ".opus", ".m4a", ".aac", ".wma", ".aiff", ".ape", ".mid", ".midi",
    };

    public static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".docm", ".dot", ".dotx", ".odt", ".ott", ".rtf", ".txt", ".md", ".tex", ".pages", ".wpd", ".djvu", ".epub", ".mobi", ".azw3",
        ".xls", ".xlsx", ".xlsm", ".ods", ".csv", ".numbers", ".ppt", ".pptx", ".pps", ".ppsx", ".odp", ".key", ".vsd", ".vsdx", ".odg", ".one", ".xps",
        ".eml", ".msg", ".pst", ".ost", ".mbox", ".vcf", ".ics", ".kdbx",
    };
}
