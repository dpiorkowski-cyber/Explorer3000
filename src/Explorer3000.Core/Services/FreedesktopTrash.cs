using System.Globalization;
using System.Runtime.InteropServices;

namespace Explorer3000.Services;

/// <summary>Element w koszu: plik w <c>files/</c>, jego opis w <c>info/</c> i miejsce, z którego go usunięto.</summary>
public sealed record TrashItem(string TrashedPath, string InfoPath, string OriginalPath, DateTime? DeletedAt, string TrashDir)
{
    public string Name => Path.GetFileName(OriginalPath);
    public bool IsDirectory => Directory.Exists(TrashedPath) && new DirectoryInfo(TrashedPath).LinkTarget == null;
}

/// <summary>
/// Kosz według specyfikacji freedesktop.org (Trash 1.0) - ten sam, którego używają Dolphin, Nautilus, Nemo i
/// <c>gio trash</c>. Pliki z dysku katalogu domowego trafiają do <c>$XDG_DATA_HOME/Trash</c>, z innych dysków do
/// <c>$topdir/.Trash/$uid</c> (przygotowanego przez administratora) albo <c>$topdir/.Trash-$uid</c>.
/// Wszystko, co zależy od systemu (katalog domowy, punkty montowania, UID), da się podmienić w testach.
/// </summary>
public sealed class FreedesktopTrash
{
    /// <summary>Kosz w katalogu domowym (<c>$XDG_DATA_HOME/Trash</c>).</summary>
    public string HomeTrash { get; init; } = DefaultHomeTrash();

    /// <summary>Punkty montowania lokalnych dysków (z <c>/proc/mounts</c>); najdłuższy pasujący to „topdir” ścieżki.</summary>
    public Func<IReadOnlyList<string>> MountRoots { get; init; } = DefaultMountRoots;

    public int Uid { get; init; } = CurrentUid();

    /// <summary>Data usunięcia zapisywana w <c>.trashinfo</c> (czas lokalny, jak w specyfikacji).</summary>
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;

    public static FreedesktopTrash System { get; } = new();

    // ------------------------------------------------------------------ gdzie

    string MountRootOf(string path)
    {
        string best = "/";
        foreach (var r in MountRoots())
        {
            var root = r.Length > 1 ? r.TrimEnd('/') : r;
            if ((root == "/" || path == root || path.StartsWith(root + "/", StringComparison.Ordinal)) && root.Length > best.Length)
                best = root;
        }
        return best;
    }

    string HomeTopDir => MountRootOf(RealPath(Path.GetDirectoryName(HomeTrash.TrimEnd('/')) ?? "/"));

    /// <summary>
    /// Kosz dla ścieżki i jej „topdir” (null dla kosza domowego). Liczy się dysk, na którym plik naprawdę leży:
    /// folder nadrzędny z rozwiniętymi dowiązaniami (sam plik może być dowiązaniem - do kosza trafia dowiązanie).
    /// </summary>
    public (string Dir, string? TopDir) TrashFor(string path)
    {
        var real = RealParent(path);
        var top = MountRootOf(real);
        if (top == HomeTopDir) return (HomeTrash, null);

        var shared = Path.Combine(top, ".Trash");
        try
        {
            var info = new DirectoryInfo(shared);
            if (info.Exists && info.LinkTarget == null && (info.UnixFileMode & UnixFileMode.StickyBit) != 0)
            {
                var mine = Path.Combine(shared, Uid.ToString(CultureInfo.InvariantCulture));
                Directory.CreateDirectory(mine);
                return (mine, top);
            }
        }
        catch { /* brak prawa zapisu w .Trash - zostaje .Trash-UID */ }
        return (Path.Combine(top, $".Trash-{Uid.ToString(CultureInfo.InvariantCulture)}"), top);
    }

    /// <summary>Ścieżka z folderem nadrzędnym po rozwinięciu dowiązań (sam element bez zmian).</summary>
    static string RealParent(string path)
    {
        var dir = Path.GetDirectoryName(path);
        return dir == null ? path : Path.Combine(RealPath(dir), Path.GetFileName(path));
    }

    /// <summary>
    /// Czy plik z tego folderu trafi do kosza zwykłą zmianą nazwy (kosz na tym samym dysku, z prawem zapisu) i ile jest
    /// miejsca. Na dysku sieciowym kosz oznaczałby skopiowanie całej treści do katalogu domowego, więc odpowiedź brzmi „nie”.
    /// </summary>
    public TrashRoom RoomFor(string folder)
    {
        try
        {
            var real = RealPath(folder);
            var trash = TrashFor(Path.Combine(real, "x")).Dir;
            while (!Directory.Exists(trash)) trash = Path.GetDirectoryName(trash) ?? "/";
            if (FileIdentity.Of(real, follow: true)?.Volume is not { } disk || FileIdentity.Of(trash, follow: true)?.Volume != disk || !TreeDelete.CanWriteTo(trash))
                return TrashRoom.None;
            var drive = new DriveInfo(real);
            return new TrashRoom(true, drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return TrashRoom.None; }
    }

    /// <summary>Kosz na pliki zastępowane przy kopiowaniu i przenoszeniu.</summary>
    public ReplacedTrash ForReplaced() => new(MoveToTrash, Restore, item => Exists(item.TrashedPath));

    // ------------------------------------------------------------------ do kosza

    /// <summary>Przenosi do kosza. Plik <c>.trashinfo</c> powstaje atomowo przed przeniesieniem (rezerwuje nazwę).</summary>
    public TrashItem MoveToTrash(string path)
    {
        path = Path.GetFullPath(path).TrimEnd('/');
        if (path.Length == 0) throw new IOException("/");
        TreeDelete.RefuseMounted(path); // folder trafiłby do kosza razem z dyskiem, a opróżnienie skasowałoby jego pliki
        var real = RealParent(path);
        var (trash, top) = TrashFor(path);
        var files = Path.Combine(trash, "files");
        var info = Path.Combine(trash, "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(trash, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
        }

        // W koszu na innym dysku ścieżka względem jego katalogu głównego - dysk zamontowany następnym razem
        // gdzie indziej przywróci plik we właściwe miejsce (zalecenie specyfikacji; tak samo robi KIO).
        var stored = top == null ? path : RelativeTo(top, real);
        var deleted = Now();
        var baseName = Path.GetFileName(path);
        for (int i = 1; i < 100_000; i++)
        {
            var name = TrashName(baseName, i);
            var infoPath = Path.Combine(info, name + InfoSuffix);
            var target = Path.Combine(files, name);
            if (Exists(target)) continue;

            FileStream fs;
            try { fs = new FileStream(infoPath, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (Exists(infoPath)) { continue; } // zajęta nazwa; brak miejsca i błąd dysku idą dalej
            bool moved = false;
            try
            {
                using (fs)
                using (var w = new StreamWriter(fs))
                    w.Write($"[Trash Info]\nPath={Encode(stored)}\nDeletionDate={deleted.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n");
                moved = TryMove(path, target);
            }
            finally
            {
                if (!moved) try { File.Delete(infoPath); } catch { }
            }
            if (!moved) continue;
            return new TrashItem(target, infoPath, path, deleted, trash);
        }
        throw new IOException(L.T("Kosz jest przepełniony nazwami tego pliku."));
    }

    const string InfoSuffix = ".trashinfo";

    /// <summary>
    /// Nazwa w koszu: kolejna z dopiskiem „.2”, „.3”…; długa jest skracana (z zachowaniem rozszerzenia), żeby
    /// „nazwa.trashinfo” zmieściła się w 255 bajtach. Prawdziwą nazwę i tak pamięta <c>Path=</c>.
    /// </summary>
    static string TrashName(string file, int number)
    {
        static int Bytes(string s) => global::System.Text.Encoding.UTF8.GetByteCount(s);
        var tail = number == 1 ? "" : $".{number}";
        int room = 255 - InfoSuffix.Length - tail.Length;
        if (Bytes(file) <= room) return file + tail;
        var ext = Path.GetExtension(file);
        if (ext.Length == file.Length || Bytes(ext) > 32) ext = "";
        var stem = file[..^ext.Length];
        while (stem.Length > 1 && Bytes(stem + ext) > room)
            stem = stem[..^(char.IsLowSurrogate(stem[^1]) && stem.Length > 2 ? 2 : 1)];
        return stem + ext + tail;
    }

    static string RelativeTo(string top, string path) =>
        top == "/" ? path.TrimStart('/') : path[(top.Length + 1)..];

    // ------------------------------------------------------------------ lista

    /// <summary>Wszystkie kosze, które istnieją: domowy i na lokalnych dyskach (bez tworzenia brakujących).</summary>
    public IEnumerable<(string Dir, string? TopDir)> TrashDirs()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(HomeTrash) && seen.Add(HomeTrash)) yield return (HomeTrash, null);
        var uid = Uid.ToString(CultureInfo.InvariantCulture);
        foreach (var r in MountRoots())
        {
            var top = r.Length > 1 ? r.TrimEnd('/') : r;
            foreach (var dir in new[] { Path.Combine(top, ".Trash", uid), Path.Combine(top, $".Trash-{uid}") })
            {
                bool ok;
                try { ok = Directory.Exists(Path.Combine(dir, "info")) && dir != HomeTrash; }
                catch { ok = false; }
                if (ok && seen.Add(dir)) yield return (dir, top);
            }
        }
    }

    /// <summary>Elementy kosza (wszystkich dysków). Opisy bez pliku i pliki bez opisu są pomijane, jak w Dolphinie.</summary>
    public List<TrashItem> List()
    {
        var list = new List<TrashItem>();
        foreach (var (dir, top) in TrashDirs())
        {
            IEnumerable<string> infos;
            try { infos = Directory.EnumerateFiles(Path.Combine(dir, "info"), "*.trashinfo").ToList(); }
            catch { continue; }
            foreach (var infoPath in infos)
            {
                var name = Path.GetFileName(infoPath)[..^".trashinfo".Length];
                var trashed = Path.Combine(dir, "files", name);
                if (!Exists(trashed)) continue;
                if (ReadInfo(infoPath, top) is not { } meta) continue;
                list.Add(new TrashItem(trashed, infoPath, meta.Path, meta.Deleted, dir));
            }
        }
        return list;
    }

    public bool IsEmpty()
    {
        foreach (var (dir, _) in TrashDirs())
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(Path.Combine(dir, "files")).Any()) return false;
            }
            catch { }
        }
        return true;
    }

    internal static (string Path, DateTime? Deleted)? ReadInfo(string infoPath, string? topDir)
    {
        string? path = null;
        DateTime? deleted = null;
        bool section = false;
        try
        {
            foreach (var raw in File.ReadLines(infoPath))
            {
                var line = raw.Trim();
                if (line.StartsWith('['))
                {
                    section = line == "[Trash Info]";
                    continue;
                }
                if (!section) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                if (key == "Path" && path == null) path = Decode(value);
                else if (key == "DeletionDate" && deleted == null
                         && DateTime.TryParseExact(value, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d))
                    deleted = d;
            }
        }
        catch { return null; }
        if (string.IsNullOrEmpty(path)) return null;
        // Ścieżka względna: od katalogu głównego dysku (w koszu domowym specyfikacja jej nie dopuszcza).
        if (!path.StartsWith('/'))
        {
            if (topDir == null || path.Split('/').Contains("..")) return null;
            path = topDir == "/" ? "/" + path : topDir + "/" + path;
        }
        return (path, deleted);
    }

    // ------------------------------------------------------------------ z kosza

    /// <summary>
    /// Przywraca na pierwotne miejsce (brakujące foldery nadrzędne tworzy). Gdy tam już coś jest - pod wolną nazwą
    /// „plik (2).txt”. Zwraca ścieżkę, pod którą element wrócił.
    /// </summary>
    public string Restore(TrashItem item)
    {
        var dir = Path.GetDirectoryName(item.OriginalPath)!;
        Directory.CreateDirectory(dir);
        var dest = item.OriginalPath;
        var folder = Directory.Exists(item.TrashedPath);
        // Zajęte (także w tej samej chwili, przez drugie okno albo inny program) - następna wolna nazwa.
        for (int i = 2; Exists(dest) || !TryMove(item.TrashedPath, dest); i++)
        {
            if (i > 10_000) throw new IOException(L.T($"Plik „{Path.GetFileName(item.OriginalPath)}” już istnieje."));
            dest = Path.Combine(dir, PathUtil.NumberedName(Path.GetFileName(item.OriginalPath), folder, i));
        }
        try { File.Delete(item.InfoPath); } catch { }
        ForgetDirectorySize(item);
        return dest;
    }

    /// <summary>Usuwa element z kosza na zawsze (plik, opis i wpis w <c>directorysizes</c>).</summary>
    public void Delete(TrashItem item)
    {
        DeleteTree(item.TrashedPath);
        try { File.Delete(item.InfoPath); } catch { }
        ForgetDirectorySize(item);
    }

    /// <summary>Opróżnia wszystkie kosze. Zwraca błędy („nazwa: komunikat”), reszta zostaje usunięta.</summary>
    public List<string> Empty()
    {
        var errors = new List<string>();
        var kept = new HashSet<string>(StringComparer.Ordinal); // nie dało się usunąć: zostaje z opisem, więc dalej go widać
        foreach (var item in List())
        {
            try { Delete(item); }
            catch (Exception ex)
            {
                errors.Add($"{item.Name}: {ex.Message}");
                kept.Add(item.TrashedPath);
                kept.Add(item.InfoPath);
            }
        }
        // Pliki bez opisu (np. przerwane przenoszenie innego programu) też znikają - kosz ma być pusty.
        foreach (var (dir, _) in TrashDirs())
        {
            try
            {
                foreach (var orphan in Directory.EnumerateFileSystemEntries(Path.Combine(dir, "files")).Where(f => !kept.Contains(f)).ToList())
                    try { DeleteTree(orphan); }
                    catch (Exception ex) { errors.Add($"{Path.GetFileName(orphan)}: {ex.Message}"); }
                foreach (var info in Directory.EnumerateFiles(Path.Combine(dir, "info"), "*.trashinfo").Where(f => !kept.Contains(f)).ToList())
                    try { File.Delete(info); } catch { }
                File.Delete(Path.Combine(dir, "directorysizes"));
            }
            catch { }
        }
        return errors;
    }

    /// <summary>Wiersz folderu w pamięci podręcznej rozmiarów (Trash 1.0: „rozmiar czas nazwa”) jest już nieaktualny.</summary>
    static void ForgetDirectorySize(TrashItem item)
    {
        var file = Path.Combine(item.TrashDir, "directorysizes");
        try
        {
            if (!File.Exists(file)) return;
            var name = Encode(Path.GetFileName(item.TrashedPath));
            var lines = File.ReadAllLines(file);
            var keep = lines.Where(l => l.Split(' ', 3) is not [_, _, var n] || n != name).ToArray();
            if (keep.Length == lines.Length) return;
            var tmp = file + ".tmp";
            File.WriteAllLines(tmp, keep);
            File.Move(tmp, file, overwrite: true);
        }
        catch { }
    }

    // ------------------------------------------------------------------ pomocnicze

    internal static string Encode(string path) => string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

    internal static string Decode(string value)
    {
        try { return Uri.UnescapeDataString(value); }
        catch { return value; }
    }

    /// <summary>Istnieje - także dowiązanie, które nikąd nie prowadzi.</summary>
    static bool Exists(string path)
    {
        if (File.Exists(path) || Directory.Exists(path)) return true;
        try { return new FileInfo(path).LinkTarget != null; }
        catch { return false; }
    }

    /// <summary>
    /// Do kosza i z kosza: nigdy nie zastępuje celu (z tego samego kosza korzysta Dolphin i inne programy), dowiązanie
    /// zostaje dowiązaniem, a niedokończona kopia na inny dysk znika. false = cel jest zajęty i nic się nie stało.
    /// </summary>
    static bool TryMove(string src, string dst)
    {
        int error = FsEntry.RenameNew(src, dst);
        if (error == 0) return true;
        if (error == FsEntry.EEXIST) return false;
        if (error != FsEntry.EXDEV)
        {
            // System plików bez „nie zastępuj” albo zwykły błąd (brak praw) - ten ma wyjść od razu, nie po skopiowaniu całości.
            try { PathUtil.Move(src, dst); }
            catch (IOException) when (Exists(dst) && Exists(src)) { return false; }
            return true;
        }
        // Inny system plików (udział sieciowy, podwolumin): kopia i usunięcie.
        if (Exists(dst)) return false;
        if (FsEntry.LinkTarget(src) is { } link)
        {
            File.CreateSymbolicLink(dst, link);
            UnixNative.SetLinkWriteTime(dst, FileDate.Utc(src));
            DeleteSource(src, dst);
        }
        else if (Directory.Exists(src))
        {
            throw new IOException(L.T("nie można przenieść folderu na inny dysk"));
        }
        else
        {
            FileCopy.CopySafe(src, dst, overwrite: false, _ => { }, default, clone: true);
            DeleteSource(src, dst, confirm: true);
        }
        return true;
    }

    /// <summary>Po kopii: gdy nie da się jej zapisać na dysk albo usunąć źródła, kopia znika - element zostaje w jednym miejscu.</summary>
    static void DeleteSource(string src, string copy, bool confirm = false)
    {
        try
        {
            if (confirm) WriteOut.Sync(copy);
            File.Delete(src);
        }
        catch
        {
            try { File.Delete(copy); } catch { }
            throw;
        }
    }

    static void DeleteTree(string path)
    {
        try { TreeDelete.Delete(path); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException and not MountedInsideException)
        {
            // Folder bez prawa zapisu (np. skopiowany z płyty): dodać prawo i spróbować jeszcze raz. Gdy leży w głębi,
            // .NET zgłasza IOException.
            if (!OperatingSystem.IsWindows()) MakeWritable(path);
            TreeDelete.Delete(path);
        }
    }

    /// <summary>Własne przejście po folderach: wyliczanie .NET wchodzi w dowiązania i zmieniłoby prawa poza koszem.</summary>
    [global::System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    static void MakeWritable(string folder)
    {
        try { File.SetUnixFileMode(folder, File.GetUnixFileMode(folder) | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.UserRead); } catch { }
        try
        {
            foreach (var sub in new DirectoryInfo(folder).EnumerateDirectories())
                if (sub.LinkTarget == null) MakeWritable(sub.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // zgłosi to samo usuwanie
    }

    static string DefaultHomeTrash()
    {
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME"); // i18n: bez tłumaczenia
        if (string.IsNullOrEmpty(dataHome) || !dataHome.StartsWith('/'))
            dataHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share");
        return Path.Combine(dataHome, "Trash");
    }

    /// <summary>Lokalne dyski (urządzenia <c>/dev/…</c>) i tmpfs - bez sieci i FUSE, żeby lista kosza nie czekała na serwer.</summary>
    static IReadOnlyList<string> DefaultMountRoots() =>
        MountTable.Read().Where(m => m.Source.StartsWith("/dev/", StringComparison.Ordinal) || m.FsType == "tmpfs")
            .Select(m => m.Root).Prepend("/").Distinct(StringComparer.Ordinal).ToList();

    static int CurrentUid()
    {
        if (OperatingSystem.IsWindows()) return 0;
        try
        {
            foreach (var line in File.ReadLines("/proc/self/status"))
            {
                if (!line.StartsWith("Uid:", StringComparison.Ordinal)) continue;
                var parts = line[4..].Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)) return id;
            }
        }
        catch { }
        return 1000;
    }

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    static extern IntPtr realpath(string path, IntPtr resolved);

    [DllImport("libc", EntryPoint = "free")]
    static extern void free(IntPtr ptr);

    /// <summary>Ścieżka bez dowiązań (<c>realpath</c>); gdy się nie da - bez zmian.</summary>
    internal static string RealPath(string path)
    {
        if (OperatingSystem.IsWindows()) return path;
        try
        {
            var p = realpath(path, IntPtr.Zero);
            if (p == IntPtr.Zero) return path;
            try { return Marshal.PtrToStringUTF8(p) ?? path; }
            finally { free(p); }
        }
        catch { return path; }
    }
}
