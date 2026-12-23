using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Co skan jednej strony zobaczył poza zwykłymi wpisami. Ścieżki z <see cref="Unread"/> i <see cref="Links"/> (razem
/// z całą zawartością) są dla planu niewiadomą: niczego tam nie usuwa, nie zastępuje ani nie tworzy po żadnej stronie,
/// a folderów, w których leżą, nie usuwa w całości.
/// </summary>
internal sealed class SyncScanNotes
{
    /// <summary>Błędy odczytu: „ścieżka: komunikat”.</summary>
    public List<string> Errors { get; } = new();

    /// <summary>Pominięte pliki specjalne (FIFO, gniazda, urządzenia) - pełne ścieżki.</summary>
    public List<string> Skipped { get; } = new();

    /// <summary>Ścieżki względne, których nie udało się odczytać - nie wiadomo, co w nich jest.</summary>
    public HashSet<string> Unread { get; } = new(PathUtil.Comparer);

    /// <summary>Ścieżki względne dowiązań, junctionów i plików specjalnych - nie są synchronizowane ani ruszane.</summary>
    public HashSet<string> Links { get; } = new(PathUtil.Comparer);

    /// <summary>Dowiązania, o których warto napisać w raporcie (rclone ich nie pokazuje) - pełne adresy.</summary>
    public List<string> SkippedLinks { get; } = new();

    /// <summary>
    /// Jest po tej stronie, ale synchronizacja tego nie widzi (wykluczone albo poza „uwzględnij”): foldery i reszta
    /// (pliki, dowiązania). Pod taką nazwą nie da się utworzyć czegoś innego rodzaju.
    /// </summary>
    public HashSet<string> HiddenDirs { get; } = new(PathUtil.Comparer);
    public HashSet<string> HiddenFiles { get; } = new(PathUtil.Comparer);
    public void Hide(string relative, bool isDirectory) => (isDirectory ? HiddenDirs : HiddenFiles).Add(relative);

    /// <summary>Pliki z tej strony mogą trafić na ten komputer - nazwy z serwera muszą dać się tu zapisać.</summary>
    public bool ForLocal { get; set; }
}

/// <summary>
/// Jedna strona pary synchronizacji: folder na dysku (<see cref="LocalSide"/>) albo na serwerze SFTP / FTP / FTPS
/// (<see cref="RemoteSide"/>, adres <c>sftp://użytkownik@host:port/ścieżka</c>). Planowanie (lustrzana, obustronna…)
/// pracuje na liście wpisów i nie wie, która to strona; wykonanie woła operacje strony.
/// Ścieżki względne zawsze z <see cref="Path.DirectorySeparatorChar"/> (jak dotąd w silniku).
/// </summary>
internal abstract class SyncSide
{
    /// <summary>Pełna ścieżka folderu albo adres w jednej postaci (do stanu obustronnej, dziennika i porównań).</summary>
    public abstract string Root { get; }
    public abstract bool IsRemote { get; }

    /// <summary>Klucz „dysku”: strony o różnych kluczach skanujemy równolegle.</summary>
    public abstract string ScanKey { get; }

    /// <summary>Czy w nazwach liczy się wielkość liter (dysk FAT/exFAT, Windows - nie; serwer - tak).</summary>
    public abstract bool CaseInsensitive { get; }
    public abstract bool IsFat { get; }

    /// <summary>Czy daty są dokładne i da się je ustawić po kopii (bez tego para porównuje tylko rozmiar).</summary>
    public abstract bool PreservesTimes { get; }

    public abstract bool Exists();

    /// <summary>Czy da się utworzyć folder pary, gdy go nie ma (podłączony dysk; serwer - zawsze próbujemy).</summary>
    public abstract bool CanCreate();
    public abstract void EnsureRoot();

    /// <summary>Pełna ścieżka elementu (do dziennika).</summary>
    public abstract string PathOf(string relative);

    /// <summary>Lista elementów strony. Błąd odczytu samego folderu pary to wyjątek (pusta lista znaczyłaby „wszystko usunięte”).</summary>
    public abstract Dictionary<string, SyncEngine.Entry> Scan(SyncFilter filter, SyncScanNotes notes, CancellationToken ct,
        SyncEngine.ScanCounter? counter = null);

    public abstract void CreateDirectory(string relative, CancellationToken ct);

    /// <summary>Bieżąca zawartość jednego folderu („” - folder pary), bez filtrów. Null: nie ma go. Błąd odczytu - wyjątek.</summary>
    public abstract List<SyncListed>? List(string relativeDir, CancellationToken ct);

    public static SyncSide For(string path, CancellationToken ct = default, SyncJob? job = null) =>
        RclonePath.IsRclone(path) ? new RcloneSide(path, ct, job?.RcloneTpsLimit ?? SyncJob.DefaultRcloneTpsLimit, job?.RcloneCheckers ?? SyncJob.DefaultRcloneCheckers)
        : RemotePath.IsRemote(path) ? new RemoteSide(path, ct) : new LocalSide(path);

    /// <summary>Folder na serwerze albo remote rclone (nie na dysku tego komputera).</summary>
    public static bool IsServerPath(string? path) => path != null && (RclonePath.IsRclone(path) || RemotePath.IsRemote(path.Trim()));

    /// <summary>Folder (ścieżka albo adres) w jednej postaci; pusty napis, gdy niepoprawny.</summary>
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        if (RclonePath.IsRclone(path)) return RclonePath.Canonical(path);
        if (RemotePath.IsRemote(path.Trim())) return RemotePath.Canonical(path.Trim()) ?? "";
        try { return PathUtil.Normalize(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()))); }
        catch { return ""; }
    }

    /// <summary>Czy jedna strona leży w drugiej (ta sama ścieżka albo podfolder; serwer - ten sam adres).</summary>
    public static bool Nested(SyncSide a, SyncSide b)
    {
        if (a.IsRemote != b.IsRemote) return false;
        if (a is RcloneSide || b is RcloneSide) return RclonePath.IsSameOrInside(a.Root, b.Root) || RclonePath.IsSameOrInside(b.Root, a.Root);
        if (!a.IsRemote) return FsEntry.IsSameOrInside(a.Root, b.Root) || FsEntry.IsSameOrInside(b.Root, a.Root);
        static bool Inside(string x, string y) => x == y || x.StartsWith(y.TrimEnd('/') + "/", StringComparison.Ordinal);
        return Inside(a.Root, b.Root) || Inside(b.Root, a.Root);
    }
}

/// <summary>Folder na dysku (także udział sieciowy \\serwer\udział i dyski zamontowane przez gvfs).</summary>
internal sealed class LocalSide(string root) : SyncSide
{
    /// <summary>Folder leży w migawce btrfs: zagnieżdżone podwolumeny i montowania są w niej puste.</summary>
    public SnapshotOrigin? Snapshot { get; init; }

    public override string Root { get; } = Normalize(root);
    public override bool IsRemote => false;
    public override string ScanKey => MountOf(Root);
    public override bool CaseInsensitive => OperatingSystem.IsWindows() || !FileSystems.IsCaseSensitive(ExistingDir(Root));
    public override bool IsFat => FileSystems.IsFat(Root);
    public override bool PreservesTimes => true;
    public override bool Exists() => Directory.Exists(Root);

    public override bool CanCreate()
    {
        var r = Path.GetPathRoot(Root);
        return !string.IsNullOrEmpty(r) && Directory.Exists(r);
    }

    public override void EnsureRoot() => Directory.CreateDirectory(Root);
    public override string PathOf(string relative) => Path.Combine(Root, relative);
    public override void CreateDirectory(string relative, CancellationToken ct) => Directory.CreateDirectory(PathOf(relative));

    public override List<SyncListed>? List(string relativeDir, CancellationToken ct)
    {
        var dir = new DirectoryInfo(relativeDir.Length == 0 ? Root : PathOf(relativeDir));
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        try
        {
            return dir.EnumerateFileSystemInfos("*", options).Select(i => new SyncListed(i.Name, SyncVersions.IsLink(i),
                i is FileInfo f && !SyncVersions.IsLink(f)
                    ? new SyncEngine.Entry(false, f.Length, FileDate.Utc(f))
                    : new SyncEngine.Entry(i is DirectoryInfo, 0, default))).ToList();
        }
        catch (DirectoryNotFoundException) { return null; }
    }

    /// <summary>Element pod ścieżką (dowiązanie - ono samo) albo null, gdy nic tam nie ma. Brak dostępu - wyjątek.</summary>
    internal static SyncListed? Stat(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var file = new FileInfo(path);
        bool link = (attributes & FileAttributes.ReparsePoint) != 0 && file.LinkTarget != null;
        bool dir = (attributes & FileAttributes.Directory) != 0;
        return new SyncListed(Path.GetFileName(path), link, dir || link
            ? new SyncEngine.Entry(dir, 0, default)
            : new SyncEngine.Entry(false, file.Length, FileDate.Utc(file)));
    }

    /// <summary>Folder albo jego najbliższy istniejący przodek (folder docelowy może jeszcze nie istnieć).</summary>
    static string ExistingDir(string dir)
    {
        for (var d = dir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
        {
            if (Directory.Exists(d)) return d;
        }
        return dir;
    }

    /// <summary>Punkt montowania (dysk), na którym leży ścieżka: najdłuższy pasujący korzeń z listy dysków.</summary>
    static string MountOf(string path)
    {
        try
        {
            string best = Path.GetPathRoot(path) ?? "";
            foreach (var n in MountTable.Roots())
            {
                if (n.Length > best.Length && PathUtil.IsSameOrInside(path, n)) best = n;
            }
            return best;
        }
        catch
        {
            return Path.GetPathRoot(path) ?? "";
        }
    }

    public override Dictionary<string, SyncEngine.Entry> Scan(SyncFilter filter, SyncScanNotes notes, CancellationToken ct,
        SyncEngine.ScanCounter? counter = null)
    {
        var result = new Dictionary<string, SyncEngine.Entry>(PathUtil.Comparer);
        var protectedDirs = new HashSet<string>(PathUtil.Comparer);
        var opts = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false, ReturnSpecialDirectories = false };
        var stack = new Stack<(DirectoryInfo Dir, string Rel)>();
        stack.Push((new DirectoryInfo(Root), ""));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, prefix) = stack.Pop();
            if (counter != null) counter.Current = dir.FullName;
            IEnumerable<FileSystemInfo> items;
            try
            {
                items = dir.EnumerateFileSystemInfos("*", opts).ToList();
            }
            catch (Exception ex)
            {
                if (prefix.Length == 0) throw new IOException($"{dir.FullName}: {ex.Message}", ex);
                notes.Errors.Add($"{dir.FullName}: {ex.Message}");
                notes.Unread.Add(prefix);
                continue;
            }
            foreach (var item in items)
            {
                var rel = prefix.Length == 0 ? item.Name : prefix + Path.DirectorySeparatorChar + item.Name;
                try
                {
                    // Dowiązania i junctiony pomijamy (jak FFS „Symlinks: Exclude”). Pliki chmurowe (OneDrive, iCloud)
                    // też mają ReparsePoint, ale nie mają celu dowiązania - te kopiujemy.
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null)
                    {
                        if (filter.IsExcluded(rel, item is DirectoryInfo))
                        {
                            protectedDirs.Add(prefix);
                            notes.Hide(rel, isDirectory: false);
                        }
                        else notes.Links.Add(rel);
                        continue;
                    }
                    if (item.Name.EndsWith(SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                    bool isDir = item is DirectoryInfo;
                    // Kosz synchronizacji w folderze pary nie jest częścią synchronizowanych danych.
                    if (isDir && prefix.Length == 0 && SyncVersions.IsServiceFolder(item.Name)) continue;
                    // Znacznik celu należy do folderu, nie do danych: nie jest kopiowany ani usuwany.
                    if (!isDir && prefix.Length == 0 && item.Name.Equals(SyncTargets.MarkerName, StringComparison.OrdinalIgnoreCase)) continue;
                    // FIFO, gniazda i urządzenia (Linux) mają rozmiar 0 - tylko te sprawdzamy stat-em. Otwarcie FIFO
                    // przy kopiowaniu czekałoby w nieskończoność na drugą stronę potoku.
                    if (!isDir && UnixNative.Supported && ((FileInfo)item).Length == 0 &&
                        UnixNative.Stat(item.FullName, follow: false, out var st) && st.IsSpecial)
                    {
                        notes.Skipped.Add(item.FullName);
                        notes.Links.Add(rel);
                        continue;
                    }
                    if (filter.IsExcluded(rel, isDir))
                    {
                        if (prefix.Length > 0) protectedDirs.Add(prefix);
                        notes.Hide(rel, isDir);
                        continue;
                    }
                    // Windows widzi pod tą ścieżką inny plik: „nie wiadomo”, więc po żadnej stronie nic się z tym nie dzieje.
                    if (WinNames.Misread(item.Name))
                    {
                        notes.Unread.Add(rel);
                        notes.Errors.Add(WinNames.Refusal(item.FullName));
                        continue;
                    }
                    // Pusty folder w miejscu danych, których migawka nie ma: nie „pusto”, tylko „nie wiadomo”.
                    if (Snapshot is { } origin && (origin.Mounts.Contains(rel) || isDir && BtrfsSourceSnapshot.IsSubvolumeStub(item.FullName)))
                    {
                        if (isDir) result[rel] = new SyncEngine.Entry(true, 0, default);
                        notes.Unread.Add(rel);
                        notes.Errors.Add(L.T($"{Path.Combine(origin.LivePath, rel)}: osobny podwolumen btrfs albo punkt montowania - migawka go nie obejmuje, więc nie jest kopiowany (dodaj do wykluczeń albo wyłącz „źródło z migawki”)"));
                        continue;
                    }
                    if (isDir)
                    {
                        result[rel] = new SyncEngine.Entry(true, 0, default);
                        stack.Push(((DirectoryInfo)item, rel));
                    }
                    else
                    {
                        var fi = (FileInfo)item;
                        result[rel] = new SyncEngine.Entry(false, fi.Length, FileDate.Utc(fi));
                        counter?.Add(fi.Length);
                    }
                }
                catch (Exception ex)
                {
                    notes.Errors.Add($"{item.FullName}: {ex.Message}");
                    notes.Unread.Add(rel);
                }
            }
        }
        filter.ApplyIncludes(result, protectedDirs, notes);
        SyncEngine.MarkProtected(result, protectedDirs);
        return result;
    }
}

/// <summary>
/// Folder na serwerze (SFTP, FTP, FTPS) przez <see cref="Remote"/>. Połączenie, hasło i klucz serwera jak w panelach;
/// w harmonogramie (bez okna) tylko zapamiętane hasło i zaufany klucz - inaczej para się nie uruchamia.
/// Usuwane i nadpisywane pliki trafiają do <c>.explorer3000-kosz/&lt;rrrr-mm-dd&gt;/</c> w folderze pary na serwerze
/// (decyzja właściciela), czyszczonego po <see cref="SyncBin.KeepDays"/> dniach.
/// </summary>
internal sealed class RemoteSide : SyncSide, IServerSide
{
    readonly CancellationToken _ct;
    bool? _preserves;
    readonly HashSet<string> _knownDirs = new(StringComparer.Ordinal);

    public List<(string Path, string Why)> DateProblems { get; } = new();

    public RemoteSide(string uri, CancellationToken ct)
    {
        Root = Normalize(uri);
        _ct = ct;
    }

    public override string Root { get; }
    public override bool IsRemote => true;
    public override string ScanKey => RemotePath.TryParse(Root, out var p) ? p.Authority : Root;
    public override bool CaseInsensitive => false;
    public override bool IsFat => false;

    public override bool PreservesTimes => _preserves ??= Wait(Remote.PreservesTimesAsync(Root, _ct));

    static T Wait<T>(Task<T> t) => t.GetAwaiter().GetResult();
    static void Wait(Task t) => t.GetAwaiter().GetResult();

    /// <summary>Adres elementu: ścieżka względna z ukośnikami po adresie folderu pary.</summary>
    public string UriOf(string relative) =>
        relative.Length == 0 ? Root : RemotePath.Combine(Root, relative.Replace(Path.DirectorySeparatorChar, '/'));

    public override string PathOf(string relative) => UriOf(relative);

    public override bool Exists()
    {
        var e = Wait(Remote.StatAsync(Root, _ct));
        return e is { IsDirectory: true };
    }

    public override bool CanCreate() => true;

    public override void EnsureRoot() => EnsureDir(RemotePath.ServerPath(Root));

    public override void CreateDirectory(string relative, CancellationToken ct) => EnsureDir(RemotePath.ServerPath(UriOf(relative)));

    public override List<SyncListed>? List(string relativeDir, CancellationToken ct)
    {
        var uri = UriOf(relativeDir);
        if (Wait(Remote.StatAsync(uri, ct)) is not { IsDirectory: true }) return null;
        return Wait(Remote.ListAsync(uri, ct)).Where(e => e.Name is not ("." or ".." or "")).Select(e => new SyncListed(e.Name, e.IsLink,
            new SyncEngine.Entry(e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.IsDirectory ? default : ToUtc(e.Modified)))).ToList();
    }

    /// <summary>Folder z brakującymi przodkami (jak <see cref="Directory.CreateDirectory(string)"/>).</summary>
    void EnsureDir(string serverPath)
    {
        if (serverPath == "/" || _knownDirs.Contains(serverPath)) return;
        // Nie sklejanie tekstu: nazwa z dosłownym „%20” albo „\” wskazałaby inny folder.
        var uri = RemotePath.At(Root, serverPath);
        var e = Wait(Remote.StatAsync(uri, _ct));
        if (e is { IsDirectory: true })
        {
            _knownDirs.Add(serverPath);
            return;
        }
        if (e != null) throw new IOException(L.T($"Na serwerze jest plik zamiast folderu: {serverPath}"));
        int slash = serverPath.LastIndexOf('/');
        EnsureDir(slash <= 0 ? "/" : serverPath[..slash]);
        Wait(Remote.CreateDirectoryAsync(uri, _ct));
        _knownDirs.Add(serverPath);
    }

    public override Dictionary<string, SyncEngine.Entry> Scan(SyncFilter filter, SyncScanNotes notes, CancellationToken ct,
        SyncEngine.ScanCounter? counter = null)
    {
        // Klucze jak po stronie lokalnej (PathUtil.Comparer - na Windows bez wielkości liter); dwie nazwy różniące się
        // tylko wielkością liter na serwerze trafiłyby na Windows do jednego pliku - takie pomijamy z błędem.
        var result = new Dictionary<string, SyncEngine.Entry>(PathUtil.Comparer);
        var protectedDirs = new HashSet<string>(PathUtil.Comparer);
        var stack = new Stack<(string Uri, string Rel)>();
        stack.Push((Root, ""));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (uri, prefix) = stack.Pop();
            if (counter != null) counter.Current = uri;
            List<RemoteEntry> items;
            try
            {
                items = Wait(Remote.ListAsync(uri, ct));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (prefix.Length == 0) throw; // folder pary: nie ma sensu planować na pustej liście
                notes.Errors.Add($"{uri}: {ex.Message}");
                notes.Unread.Add(prefix);
                continue;
            }
            foreach (var item in items)
            {
                if (item.Name is "." or ".." or "") continue;
                var rel = prefix.Length == 0 ? item.Name : prefix + Path.DirectorySeparatorChar + item.Name;
                if (item.IsLink) // dowiązania pomijamy jak lokalnie
                {
                    if (filter.IsExcluded(rel, item.IsDirectory))
                    {
                        protectedDirs.Add(prefix);
                        notes.Hide(rel, isDirectory: false);
                    }
                    else notes.Links.Add(rel);
                    continue;
                }
                if (item.Name.EndsWith(SyncEngine.TempSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                if (item.IsDirectory && prefix.Length == 0 && SyncVersions.IsServiceFolder(item.Name)) continue;
                if (!item.IsDirectory && prefix.Length == 0 && item.Name.Equals(SyncTargets.MarkerName, StringComparison.OrdinalIgnoreCase)) continue;
                if (filter.IsExcluded(rel, item.IsDirectory))
                {
                    if (prefix.Length > 0) protectedDirs.Add(prefix);
                    notes.Hide(rel, item.IsDirectory);
                    continue;
                }
                // „\” z „..” (na Windows także „:” czy „CON”) zapisałoby się gdzie indziej - także poza folderem pary.
                if (item.Name.Contains('/') || notes.ForLocal && !RemotePath.IsSafeLocalName(item.Name))
                {
                    notes.Errors.Add(SyncEngine.UnsafeName(uri, item.Name));
                    if (item.Name.IndexOfAny([Path.DirectorySeparatorChar, '/']) < 0) notes.Unread.Add(rel);
                    else protectedDirs.Add(prefix);
                    continue;
                }
                if (result.ContainsKey(rel))
                {
                    notes.Errors.Add(L.T($"{RemotePath.Combine(uri, item.Name)}: nazwa różni się od innej tylko wielkością liter - pominięto"));
                    notes.Unread.Add(rel);
                    continue;
                }
                if (item.IsDirectory)
                {
                    result[rel] = new SyncEngine.Entry(true, 0, default);
                    stack.Push((RemotePath.Combine(uri, item.Name), rel));
                }
                else
                {
                    result[rel] = new SyncEngine.Entry(false, item.Length, ToUtc(item.Modified));
                    counter?.Add(item.Length);
                }
            }
        }
        filter.ApplyIncludes(result, protectedDirs, notes);
        SyncEngine.MarkProtected(result, protectedDirs);
        return result;
    }

    static DateTime ToUtc(DateTime t) =>
        t == DateTime.MinValue ? default : t.Kind == DateTimeKind.Utc ? t : t.ToUniversalTime();

    // ---------------------------------------------------------------- kopie i kosz

    /// <summary>Pobiera plik do pliku lokalnego (bez podmiany - to robi wołający).</summary>
    public void Download(string relative, string localFile, Action<long>? progress, CancellationToken ct)
    {
        using (var fs = new FileStream(localFile, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            Wait(Remote.DownloadAsync(UriOf(relative), fs, progress == null ? null : new SyncProgressSink(progress), ct));
        }
    }

    /// <summary>
    /// Wysyła plik lokalny na miejsce <paramref name="relative"/>: najpierw pod nazwę tymczasową, potem stara wersja
    /// do kosza synchronizacji, zmiana nazwy i data modyfikacji ze źródła. Zwraca true, gdy stara wersja trafiła do kosza.
    /// </summary>
    public bool Upload(string localFile, string relative, DateTime? modifiedUtc, Action<long>? progress, CancellationToken ct)
    {
        var dst = UriOf(relative);
        var tmp = SyncEngine.TempFor(dst);
        var parent = RemotePath.Parent(dst);
        if (parent != null) EnsureDir(RemotePath.ServerPath(parent));
        using (var fs = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
        {
            Wait(Remote.UploadAsync(fs, tmp, overwrite: true, progress == null ? null : new SyncProgressSink(progress), ct));
        }
        bool replaced = false;
        try
        {
            // SFTP nie nadpisuje przy zmianie nazwy: stara wersja najpierw do kosza (i tak tam trafia).
            if (Wait(Remote.StatAsync(dst, ct)) is { IsDirectory: false })
            {
                MoveToBin(relative, ct);
                replaced = true;
            }
            Wait(Remote.RenameAsync(tmp, dst, ct));
        }
        catch
        {
            try { Wait(Remote.DeleteAsync(tmp, CancellationToken.None)); } catch { }
            throw;
        }
        if (modifiedUtc is { } m && m != default)
        {
            try { Wait(Remote.SetModifiedAsync(dst, m, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { DateProblems.Add((relative, ex.Message)); } // sam plik jest na miejscu
        }
        return replaced;
    }

    /// <summary>Przenosi element do <c>.explorer3000-kosz/&lt;dzień&gt;/&lt;ścieżka&gt;</c> w folderze pary. Zwraca nowy adres.</summary>
    public string MoveToBin(string relative, CancellationToken ct, DateTime? now = null)
    {
        var day = (now ?? DateTime.Now).ToString("yyyy-MM-dd");
        var rel = relative.Replace(Path.DirectorySeparatorChar, '/');
        var target = RemotePath.Combine(Root, $"{SyncBin.Name}/{day}/{rel}");
        var parent = RemotePath.Parent(target)!;
        EnsureDir(RemotePath.ServerPath(parent));
        target = Unique(target, ct);
        Wait(Remote.RenameAsync(UriOf(relative), target, ct));
        return target;
    }

    string Unique(string uri, CancellationToken ct)
    {
        if (!Wait(Remote.ExistsAsync(uri, ct))) return uri;
        var parent = RemotePath.Parent(uri)!;
        var name = RemotePath.Name(uri);
        var ext = Path.GetExtension(name);
        var stem = name[..^ext.Length];
        for (int i = 2; ; i++)
        {
            var candidate = RemotePath.Combine(parent, $"{stem} ({i}){ext}");
            if (!Wait(Remote.ExistsAsync(candidate, ct))) return candidate;
        }
    }

    /// <summary>Usuwa dni kosza starsze niż <see cref="SyncBin.KeepDays"/> (i pusty kosz). Błędy pomija.</summary>
    public void CleanBin(DateTime? now = null)
    {
        try
        {
            var bin = RemotePath.Combine(Root, SyncBin.Name);
            if (Wait(Remote.StatAsync(bin, _ct)) is not { IsDirectory: true }) return;
            var limit = (now ?? DateTime.Now).Date.AddDays(-SyncBin.KeepDays);
            var days = Wait(Remote.ListAsync(bin, _ct)).Where(e => e.IsDirectory && e.Name is not ("." or "..")).ToList();
            int left = days.Count;
            foreach (var d in days)
            {
                if (DateTime.TryParseExact(d.Name, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var day) && day < limit)
                {
                    try
                    {
                        Wait(Remote.DeleteAsync(RemotePath.Combine(bin, d.Name), _ct));
                        left--;
                    }
                    catch { }
                }
            }
            if (left == 0 && Wait(Remote.ListAsync(bin, _ct)).All(e => e.Name is "." or ".."))
                Wait(Remote.DeleteAsync(bin, _ct));
        }
        catch { }
    }

    sealed class SyncProgressSink(Action<long> report) : IProgress<ulong>
    {
        public void Report(ulong value) => report((long)value);
    }
}
