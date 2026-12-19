using System.Diagnostics;
using System.Security.Cryptography;
using Explorer3000.Models;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;

namespace Explorer3000.Services;

/// <summary>Plik albo folder wewnątrz archiwum. <see cref="Key"/> = ścieżka od korzenia archiwum, z „/”, bez „/” na końcu.</summary>
public sealed record ArchiveEntry(string Name, string Key, bool IsDirectory, long Size, DateTime Modified);

/// <summary>Archiwum wymaga hasła albo podane hasło jest złe - okno pyta i ponawia.</summary>
public sealed class ArchivePasswordException(string archive, bool wrong) : Exception(wrong
    ? L.T($"Złe hasło do archiwum {Path.GetFileName(archive)}.")
    : L.T($"Archiwum {Path.GetFileName(archive)} jest zaszyfrowane - podaj hasło."))
{
    public string Archive { get; } = archive;
    public bool Wrong { get; } = wrong;
}

/// <summary>
/// Archiwa jak foldery (faza 1.5): ścieżka <c>C:\dane\paczka.zip\folder\plik.txt</c> (jak w Total Commanderze) -
/// część do pliku archiwum to zwykły plik na dysku, reszta to ścieżka wewnątrz. Tylko odczyt (decyzja D1):
/// listowanie, wypakowanie, otwieranie pliku przez wypakowanie do folderu tymczasowego, nowe archiwa przez
/// <see cref="PackAsync"/>. Odczyt: SharpCompress (zip z hasłem także AES, 7z, rar, tar, tar.gz / .xz / .bz2);
/// czego nie przeczyta - 7-Zip, jeśli jest zainstalowany (<see cref="SevenZip"/>, np. .iso, .cab).
/// </summary>
public static class Archives
{
    static readonly string[] Compressed = [".tar.gz", ".tgz", ".tar.xz", ".txz", ".tar.bz2", ".tbz2", ".tbz", ".tar.zst", ".tzst"];
    static readonly string[] Random = [".zip", ".7z", ".rar", ".tar"];
    /// <summary>Tylko przez 7-Zip (SharpCompress ich nie czyta).</summary>
    static readonly string[] SevenZipOnly = [".iso", ".cab", ".wim", ".xar", ".lzh", ".arj"];

    static bool EndsWithAny(string name, string[] ext) => ext.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>Plik o tej nazwie da się otworzyć jak folder.</summary>
    public static bool CanBrowse(string fileName) =>
        EndsWithAny(fileName, Random) || EndsWithAny(fileName, Compressed) || EndsWithAny(fileName, SevenZipOnly) && SevenZip.Available;

    static bool IsStreamed(string file) => EndsWithAny(file, Compressed);

    /// <summary>Archiwum tar (także skompresowane) - na Linuksie całe wypakowuje je systemowy <c>tar</c>.</summary>
    public static bool IsTarFamily(string file) => EndsWithAny(file, Compressed) || file.EndsWith(".tar", StringComparison.OrdinalIgnoreCase);

    static readonly char[] Separators = OperatingSystem.IsWindows() ? ['\\', '/'] : ['/'];

    /// <summary>
    /// Rozdziela ścieżkę na plik archiwum i ścieżkę wewnątrz („” = korzeń archiwum). Sprawdza dysk tylko dla
    /// fragmentów, których nazwa wygląda na archiwum, więc zwykłe ścieżki kosztują samo przejrzenie tekstu.
    /// </summary>
    public static bool TrySplit(string path, out string archive, out string inner)
    {
        archive = inner = "";
        if (string.IsNullOrEmpty(path) || RemotePath.IsRemote(path)) return false;
        int i = 0;
        while (i <= path.Length)
        {
            int sep = path.IndexOfAny(Separators, i);
            int end = sep < 0 ? path.Length : sep;
            if (end > 0 && CanBrowse(path[..end]))
            {
                var candidate = path[..end];
                if (File.Exists(candidate))
                {
                    archive = candidate;
                    inner = sep < 0 ? "" : path[(sep + 1)..].Replace('\\', '/').Trim('/');
                    return true;
                }
            }
            if (sep < 0) break;
            i = sep + 1;
        }
        return false;
    }

    /// <summary>Ścieżka jest wewnątrz archiwum (albo jest jego korzeniem otwartym jak folder).</summary>
    public static bool IsInside(string path) => TrySplit(path, out _, out _);

    /// <summary>Ścieżka do pokazania / nawigacji: plik archiwum + ścieżka wewnątrz z separatorem systemu.</summary>
    public static string Combine(string archive, string key) =>
        key.Length == 0 ? archive : archive + Path.DirectorySeparatorChar + key.Replace('/', Path.DirectorySeparatorChar);

    // ---- Hasła (tylko w pamięci, do zamknięcia programu)

    static readonly Dictionary<string, string> Passwords = new(PathUtil.Comparer);

    public static void SetPassword(string archive, string password)
    {
        lock (Passwords) Passwords[archive] = password;
    }

    static string? PasswordFor(string archive)
    {
        lock (Passwords) return Passwords.TryGetValue(archive, out var p) ? p : null;
    }

    static bool IsPasswordError(Exception ex) =>
        ex is System.Security.Cryptography.CryptographicException or SharpCompress.Common.CryptographicException || ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("encrypt", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Sprawdza zapamiętane hasło (<see cref="SetPassword"/>): lista (7z z szyfrowanymi nagłówkami) i odczyt
    /// najmniejszego pliku. Złe = <see cref="ArchivePasswordException"/>.
    /// </summary>
    public static async Task VerifyPasswordAsync(string archive, CancellationToken ct = default)
    {
        lock (Cache) Cache.Remove(archive);
        var index = await Task.Run(() => GetIndex(archive), ct).ConfigureAwait(false);
        var smallest = index.All.Values.Where(e => !e.IsDirectory).OrderBy(e => e.Size).FirstOrDefault();
        if (smallest == null) return;
        var temp = Path.Combine(TempRoot, "test-" + Guid.NewGuid().ToString("N")[..8]);
        try { await ExtractAsync([Combine(archive, smallest.Key)], temp, null, ct).ConfigureAwait(false); }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }

    // ---- Indeks (lista wpisów) z pamięcią podręczną

    sealed class Index
    {
        public required Dictionary<string, List<ArchiveEntry>> Children { get; init; }
        public required Dictionary<string, ArchiveEntry> All { get; init; }
        public bool Via7z { get; init; }
    }

    static readonly Dictionary<string, (DateTime Mtime, long Size, Index Index)> Cache = new(PathUtil.Comparer);

    static Index GetIndex(string archive)
    {
        var fi = new FileInfo(archive);
        lock (Cache)
        {
            if (Cache.TryGetValue(archive, out var c) && c.Mtime == fi.LastWriteTimeUtc && c.Size == fi.Length) return c.Index;
        }
        var index = BuildIndex(archive);
        lock (Cache)
        {
            if (Cache.Count > 20) Cache.Clear();
            Cache[archive] = (fi.LastWriteTimeUtc, fi.Length, index);
        }
        return index;
    }

    static Index BuildIndex(string archive)
    {
        var raw = new List<(string Key, bool Dir, long Size, DateTime Modified)>();
        bool via7z = false;
        var pw = PasswordFor(archive);
        try
        {
            if (EndsWithAny(archive, SevenZipOnly)) throw new NotSupportedException();
            if (IsStreamed(archive))
            {
                using var fs = File.OpenRead(archive);
                using var r = ReaderFactory.Open(fs, new ReaderOptions { Password = pw });
                while (r.MoveToNextEntry())
                    raw.Add((r.Entry.Key ?? "", r.Entry.IsDirectory, r.Entry.Size, r.Entry.LastModifiedTime ?? DateTime.MinValue));
            }
            else
            {
                using var a = ArchiveFactory.Open(archive, new ReaderOptions { Password = pw });
                foreach (var e in a.Entries)
                    raw.Add((e.Key ?? "", e.IsDirectory, e.Size, e.LastModifiedTime ?? DateTime.MinValue));
            }
        }
        catch (Exception ex) when (IsPasswordError(ex))
        {
            throw new ArchivePasswordException(archive, pw != null);
        }
        catch (Exception ex) when (SevenZip.Available)
        {
            // Format, którego SharpCompress nie zna (albo uszkodzony nagłówek): spróbuj 7-Zipem.
            try
            {
                raw = SevenZip.List(archive, pw);
                via7z = true;
            }
            catch (ArchivePasswordException) { throw; }
            catch
            {
                throw new IOException(L.T($"Nie udało się odczytać archiwum {Path.GetFileName(archive)}: {ex.Message}"), ex);
            }
        }
        catch (Exception ex)
        {
            throw new IOException(L.T($"Nie udało się odczytać archiwum {Path.GetFileName(archive)}: {ex.Message}"), ex);
        }

        var all = new Dictionary<string, ArchiveEntry>(StringComparer.Ordinal);
        void AddDir(string key)
        {
            if (key.Length == 0 || all.ContainsKey(key)) return;
            int slash = key.LastIndexOf('/');
            AddDir(slash < 0 ? "" : key[..slash]);
            all[key] = new ArchiveEntry(key[(slash + 1)..], key, true, 0, DateTime.MinValue);
        }
        foreach (var (k, dir, size, modified) in raw)
        {
            var key = Clean(k);
            if (key.Length == 0) continue;
            int slash = key.LastIndexOf('/');
            AddDir(slash < 0 ? "" : key[..slash]);
            if (dir)
            {
                // Jawny wpis folderu: zachowaj datę.
                all[key] = new ArchiveEntry(key[(slash + 1)..], key, true, 0, modified);
            }
            else
            {
                all[key] = new ArchiveEntry(key[(slash + 1)..], key, false, size, modified);
            }
        }
        var children = new Dictionary<string, List<ArchiveEntry>>(StringComparer.Ordinal) { [""] = [] };
        foreach (var e in all.Values)
        {
            int slash = e.Key.LastIndexOf('/');
            var parent = slash < 0 ? "" : e.Key[..slash];
            if (!children.TryGetValue(parent, out var list)) children[parent] = list = [];
            list.Add(e);
        }
        return new Index { Children = children, All = all, Via7z = via7z };
    }

    /// <summary>„./a/b/”, „a\b”, „/a/b” → „a/b”; „..” odrzucane (ochrona przed wyjściem poza folder przy wypakowaniu).</summary>
    internal static string Clean(string key)
    {
        var parts = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != ".").ToList();
        if (parts.Any(p => p == "..")) return "";
        // Nagłówki rozszerzone tar (bsdtar / GNU tar przy długich i polskich nazwach) - nie są plikami.
        if (parts.Any(p => p is "PaxHeader" or "@PaxHeader" or "@LongLink" || p.StartsWith("PaxHeaders.", StringComparison.Ordinal))) return "";
        return string.Join('/', parts);
    }

    /// <summary>Zawartość folderu wewnątrz archiwum (<paramref name="inner"/> „” = korzeń). Brak folderu = DirectoryNotFoundException.</summary>
    public static IReadOnlyList<ArchiveEntry> List(string archive, string inner)
    {
        var index = GetIndex(archive);
        var key = Clean(inner);
        if (key.Length > 0 && !(index.All.TryGetValue(key, out var d) && d.IsDirectory))
            throw new DirectoryNotFoundException(L.T($"W archiwum nie ma folderu „{inner}”."));
        return index.Children.TryGetValue(key, out var list) ? list : [];
    }

    /// <summary>Lista dla panelu: <see cref="FileItem"/> ze ścieżkami wewnątrz archiwum.</summary>
    public static List<FileItem> ListItems(string path, bool showHidden)
    {
        if (!TrySplit(path, out var archive, out var inner)) throw new DirectoryNotFoundException(path);
        var result = new List<FileItem>();
        foreach (var e in List(archive, inner))
        {
            bool hidden = e.Name.StartsWith('.');
            if (hidden && !showHidden) continue;
            var attrs = (e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal) | FileAttributes.ReadOnly;
            if (hidden) attrs |= FileAttributes.Hidden;
            result.Add(new FileItem
            {
                Name = e.Name,
                FullPath = Combine(archive, e.Key),
                IsDirectory = e.IsDirectory,
                Modified = e.Modified == DateTime.MinValue ? File.GetLastWriteTime(archive) : e.Modified,
                Attributes = attrs,
                Size = e.IsDirectory ? null : e.Size,
            });
        }
        return result;
    }

    /// <summary>Wpis o tej ścieżce (plik albo folder), null gdy nie ma.</summary>
    public static ArchiveEntry? Find(string path)
    {
        if (!TrySplit(path, out var archive, out var inner)) return null;
        var key = Clean(inner);
        if (key.Length == 0) return null;
        return GetIndex(archive).All.TryGetValue(key, out var e) ? e : null;
    }

    /// <summary>Rozmiar do wypakowania (pliki i całe foldery).</summary>
    public static long TotalSize(IEnumerable<string> paths)
    {
        long total = 0;
        foreach (var group in paths.Select(p => TrySplit(p, out var a, out var i) ? (a, Clean(i)) : default).Where(x => x.a != null).GroupBy(x => x.a, PathUtil.Comparer))
        {
            var index = GetIndex(group.Key);
            foreach (var (_, key) in group)
                total += index.All.Values.Where(e => !e.IsDirectory && (e.Key == key || key.Length == 0 || e.Key.StartsWith(key + "/", StringComparison.Ordinal))).Sum(e => e.Size);
        }
        return total;
    }

    /// <summary>
    /// Wypakowuje elementy (pliki i foldery wewnątrz jednego archiwum) do <paramref name="targetDir"/>: każdy pod swoją
    /// nazwą, foldery z zawartością (jak kopiowanie). Istniejące pliki są zastępowane - konflikty rozstrzyga wcześniej
    /// zwykłe kopiowanie (wypakowanie idzie do folderu tymczasowego). Przerwanie: częściowy plik usuwany.
    /// </summary>
    public static async Task ExtractAsync(IReadOnlyList<string> paths, string targetDir,
        IProgress<(long Bytes, long Total, string Name)>? progress, CancellationToken ct)
    {
        if (paths.Count == 0) return;
        if (!TrySplit(paths[0], out var archive, out _)) throw new ArgumentException(paths[0]);
        var keys = paths.Select(p => TrySplit(p, out _, out var i) ? Clean(i) : "").ToList();
        var index = GetIndex(archive);
        long total = TotalSize(paths);
        Directory.CreateDirectory(targetDir);
        var targetFull = Path.GetFullPath(targetDir);

        // Wpis → ścieżka docelowa (względem folderu nadrzędnego wybranego elementu), null = nie wypakowujemy.
        string? Destination(string entryKey)
        {
            foreach (var key in keys)
            {
                if (key.Length != 0 && entryKey != key && !entryKey.StartsWith(key + "/", StringComparison.Ordinal)) continue;
                int slash = key.LastIndexOf('/');
                var relative = key.Length == 0 ? entryKey : slash < 0 ? entryKey : entryKey[(slash + 1)..];
                var dest = Path.GetFullPath(Path.Combine(targetFull, relative.Replace('/', Path.DirectorySeparatorChar)));
                // Ochrona przed „../” w nazwach (zip-slip): tylko wewnątrz folderu docelowego.
                return PathUtil.IsSameOrInside(dest, targetFull) ? dest : null;
            }
            return null;
        }

        // Puste foldery (i foldery wskazane wprost) też mają powstać.
        foreach (var e in index.All.Values.Where(e => e.IsDirectory))
            if (Destination(e.Key) is { } dir) Directory.CreateDirectory(dir);

        long done = 0;
        var pw = PasswordFor(archive);
        if (index.Via7z)
        {
            await Task.Run(() => SevenZip.Extract(archive, pw, keys, targetFull, Destination, ct), ct).ConfigureAwait(false);
            progress?.Report((total, total, ""));
            return;
        }

        async Task Write(string entryKey, DateTime? modified, Func<Stream> open, int? attrib = null, string? linkTarget = null)
        {
            // Nazwa z „..” (złośliwe archiwum) czyści się do „” - pomijamy wpis zamiast pisać w folder docelowy.
            var clean = Clean(entryKey);
            if (clean.Length == 0 || Destination(clean) is not { } dest) return;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var name = Path.GetFileName(dest);
            if (!string.IsNullOrEmpty(linkTarget))
            {
                WriteLink(dest, linkTarget, targetFull);
                return;
            }
            try
            {
                await using (var src = open())
                await using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                {
                    var buffer = new byte[1 << 16];
                    int n;
                    while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                        done += n;
                        progress?.Report((done, total, name));
                    }
                }
                if (UnixMode(attrib) is { } mode) File.SetUnixFileMode(dest, mode);
                if (modified is { } m && m > DateTime.MinValue) File.SetLastWriteTime(dest, m);
            }
            catch
            {
                try { File.Delete(dest); } catch { }
                throw;
            }
        }

        try
        {
            if (IsStreamed(archive))
            {
                await using var fs = File.OpenRead(archive);
                using var r = ReaderFactory.Open(fs, new ReaderOptions { Password = pw });
                while (r.MoveToNextEntry())
                {
                    ct.ThrowIfCancellationRequested();
                    if (r.Entry.IsDirectory) continue;
                    await Write(r.Entry.Key ?? "", r.Entry.LastModifiedTime, () => r.OpenEntryStream(),
                        AttribOf(r.Entry), LinkOf(r.Entry)).ConfigureAwait(false);
                }
            }
            else
            {
                using var a = ArchiveFactory.Open(archive, new ReaderOptions { Password = pw });
                // 7z „solid”: wpisy po kolei, bo każdy osobno rozpakowuje blok od początku.
                foreach (var e in a.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (e.IsDirectory) continue;
                    var entry = e;
                    await Write(entry.Key ?? "", entry.LastModifiedTime, () => entry.OpenEntryStream(),
                        AttribOf(entry), LinkOf(entry)).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (IsPasswordError(ex) && ex is not OperationCanceledException)
        {
            throw new ArchivePasswordException(archive, pw != null);
        }
    }

    /// <summary>
    /// Prawa Uniksa z wpisu archiwum (Linux / macOS): tar trzyma tryb wprost, zip z Uniksa w górnych 16 bitach
    /// atrybutów. Bez setuid / setgid / sticky; właściciel zawsze może czytać i zapisywać. Null = zostaw domyślne.
    /// </summary>
    internal static UnixFileMode? UnixMode(int? attrib)
    {
        if (OperatingSystem.IsWindows() || attrib is not { } a || a == 0) return null;
        int mode = (a >> 16) != 0 ? (a >> 16) & 0x1FF : a & 0x1FF;
        // Same atrybuty DOS (zip z Windows, np. 0x20 = „archiwalny”) to nie tryb Uniksa.
        if ((a >> 16) == 0 && a <= 0x3F && (a & 0x1C0) == 0) return null;
        if (mode == 0) return null;
        return (UnixFileMode)(mode | 0x180);
    }

    // Tar ma tryb w osobnym polu (Attrib rzuca NotImplementedException); inne formaty mogą nie mieć żadnego.
    private static int? AttribOf(SharpCompress.Common.IEntry e)
    {
        try { return e is SharpCompress.Common.Tar.TarEntry t ? (int)(t.Mode & 0xFFF) : e.Attrib; }
        catch (NotImplementedException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static string? LinkOf(SharpCompress.Common.IEntry e)
    {
        try { return e.LinkTarget; }
        catch (NotImplementedException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    /// <summary>
    /// Dowiązanie symboliczne z archiwum: tylko na Linuksie / macOS i tylko gdy cel zostaje w folderze docelowym
    /// (ochrona przed archiwum, które przez dowiązanie pisze poza folder). Inaczej wpis pominięty.
    /// </summary>
    private static void WriteLink(string dest, string linkTarget, string targetFull)
    {
        if (OperatingSystem.IsWindows() || Path.IsPathRooted(linkTarget)) return;
        var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dest)!, linkTarget));
        if (!PathUtil.IsSameOrInside(resolved, targetFull)) return;
        if (File.Exists(dest) || Directory.Exists(dest) || new FileInfo(dest).LinkTarget != null) File.Delete(dest);
        File.CreateSymbolicLink(dest, linkTarget);
    }

    /// <summary>
    /// Plik z archiwum do otwarcia programem: wypakowany do folderu tymczasowego (jeden folder na archiwum i jego
    /// wersję, więc ponowne otwarcie nie wypakowuje jeszcze raz). Zwraca pełną ścieżkę wypakowanego pliku / folderu.
    /// </summary>
    public static async Task<string> ExtractForOpenAsync(string path, CancellationToken ct)
    {
        if (!TrySplit(path, out var archive, out var inner)) return path;
        var fi = new FileInfo(archive);
        var id = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")))[..16];
        var dir = Path.Combine(TempRoot, id);
        var key = Clean(inner);
        int slash = key.LastIndexOf('/');
        var target = Path.Combine(dir, slash < 0 ? key : key[(slash + 1)..]);
        if (File.Exists(target) && new FileInfo(target).Length == (Find(path)?.Size ?? -1)) return target;
        await ExtractAsync([path], dir, null, ct).ConfigureAwait(false);
        return target;
    }

    /// <summary>Folder tymczasowy wypakowanych plików (czyszczony przy starcie z plików starszych niż 2 dni).</summary>
    public static string TempRoot => Path.Combine(Path.GetTempPath(), "Explorer3000", "archiwa");

    public static void CleanupTemp()
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            foreach (var d in Directory.GetDirectories(TempRoot))
                if (Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-2))
                    try { Directory.Delete(d, true); } catch { }
        }
        catch { }
    }

    // ---- Tworzenie archiwów

    public enum PackFormat { Zip, TarGz, SevenZip }

    public static string Extension(PackFormat f) => f switch
    {
        PackFormat.Zip => ".zip",
        PackFormat.TarGz => ".tar.gz",
        _ => ".7z",
    };

    /// <summary>
    /// Nowe archiwum z plików i folderów (każdy pod swoją nazwą, foldery z zawartością). zip i tar.gz -
    /// SharpCompress (UTF-8 w nazwach), 7z - zainstalowany 7-Zip. Przerwanie albo błąd: niedokończony plik usuwany.
    /// </summary>
    public static async Task PackAsync(IReadOnlyList<string> sources, string dest, PackFormat format,
        IProgress<(long Bytes, long Total, string Name)>? progress, CancellationToken ct)
    {
        if (File.Exists(dest)) throw new IOException(L.T($"Plik {Path.GetFileName(dest)} już istnieje."));
        var files = new List<(string Full, string Name)>();
        var dirs = new List<string>();
        foreach (var s in sources)
        {
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)) ?? "";
            if (Directory.Exists(s))
            {
                dirs.Add(Path.GetRelativePath(parent, s).Replace('\\', '/'));
                foreach (var d in Directory.EnumerateDirectories(s, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                    dirs.Add(Path.GetRelativePath(parent, d).Replace('\\', '/'));
                foreach (var f in Directory.EnumerateFiles(s, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                    files.Add((f, Path.GetRelativePath(parent, f).Replace('\\', '/')));
            }
            else if (File.Exists(s))
            {
                files.Add((s, Path.GetFileName(s)));
            }
        }
        long total = files.Sum(f => new FileInfo(f.Full).Length), done = 0;

        if (format == PackFormat.SevenZip)
        {
            await Task.Run(() => SevenZip.Pack(sources, dest, ct), ct).ConfigureAwait(false);
            progress?.Report((total, total, ""));
            return;
        }

        try
        {
            await Task.Run(async () =>
            {
                await using var fs = new FileStream(dest, FileMode.CreateNew, FileAccess.Write);
                var options = new WriterOptions(format == PackFormat.Zip ? CompressionType.Deflate : CompressionType.GZip)
                {
                    ArchiveEncoding = new ArchiveEncoding { Default = System.Text.Encoding.UTF8 },
                };
                using var w = WriterFactory.Open(fs, format == PackFormat.Zip ? ArchiveType.Zip : ArchiveType.Tar, options);
                foreach (var (full, name) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    await using var src = File.OpenRead(full);
                    var counting = new ProgressStream(src, n =>
                    {
                        done += n;
                        progress?.Report((done, total, Path.GetFileName(full)));
                        ct.ThrowIfCancellationRequested();
                    });
                    // tar potrzebuje rozmiaru z góry (strumień z postępem nie pozwala przewijać).
                    if (w is SharpCompress.Writers.Tar.TarWriter tw) tw.Write(name, counting, File.GetLastWriteTime(full), src.Length);
                    else w.Write(name, counting, File.GetLastWriteTime(full));
                }
                // Puste foldery: wpis folderu tylko w zip (tar bez nich i tak odtworzy foldery z plikami).
                if (format == PackFormat.Zip && w is SharpCompress.Writers.Zip.ZipWriter zw)
                    foreach (var d in dirs.Where(d => !files.Any(f => f.Name.StartsWith(d + "/", StringComparison.Ordinal))))
                        zw.WriteDirectory(d, null);
            }, ct).ConfigureAwait(false);
        }
        catch
        {
            try { File.Delete(dest); } catch { }
            throw;
        }
    }

    /// <summary>Strumień tylko do odczytu, który zgłasza przeczytane bajty (postęp pakowania).</summary>
    sealed class ProgressStream(Stream inner, Action<int> onRead) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = inner.Read(buffer, offset, count);
            if (n > 0) onRead(n);
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// Zainstalowany 7-Zip (decyzja D2): Windows <c>7z.exe</c> z Program Files albo PATH, Linux <c>7zz</c> / <c>7z</c> / <c>7za</c>
/// (pakiety <c>7zip</c>, <c>p7zip-full</c>). Tworzy archiwa 7z i czyta formaty, których nie zna SharpCompress.
/// </summary>
public static class SevenZip
{
    static string? _exe;
    static bool _searched;

    public static string? Exe
    {
        get
        {
            if (_searched) return _exe;
            _searched = true;
            var candidates = new List<string>();
            if (OperatingSystem.IsWindows())
            {
                foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
                    if (pf.Length > 0) candidates.Add(Path.Combine(pf, "7-Zip", "7z.exe"));
                candidates.AddRange(PathDirs().Select(d => Path.Combine(d, "7z.exe")));
            }
            else
            {
                foreach (var name in new[] { "7zz", "7z", "7za" })
                    candidates.AddRange(PathDirs().Select(d => Path.Combine(d, name)));
            }
            _exe = candidates.FirstOrDefault(File.Exists);
            return _exe;
        }
    }

    public static bool Available => Exe != null;

    /// <summary>Po instalacji 7-Zip w trakcie działania programu.</summary>
    public static void Refresh() => _searched = false;

    static IEnumerable<string> PathDirs() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

    static (int Code, string Out, string Err) Run(IEnumerable<string> args, string? workDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Exe ?? throw new InvalidOperationException(L.T("7-Zip nie jest zainstalowany.")))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        if (workDir != null) psi.WorkingDirectory = workDir;
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close(); // pytanie o hasło = koniec wejścia, nie zawieszenie
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        while (!p.WaitForExit(200))
        {
            if (ct.IsCancellationRequested)
            {
                try { p.Kill(true); } catch { }
                ct.ThrowIfCancellationRequested();
            }
        }
        return (p.ExitCode, outTask.Result, errTask.Result);
    }

    static string PasswordArg(string? pw) => "-p" + (pw ?? "");

    static Exception Error(string archive, string? pw, (int Code, string Out, string Err) r)
    {
        var text = r.Err + r.Out;
        if (text.Contains("Wrong password", StringComparison.OrdinalIgnoreCase) || text.Contains("Can not open encrypted", StringComparison.OrdinalIgnoreCase))
            return new ArchivePasswordException(archive, pw != null);
        var line = r.Err.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? L.T($"7-Zip zakończył się kodem {r.Code}");
        return new IOException(line);
    }

    /// <summary>Lista wpisów (<c>7z l -slt</c>).</summary>
    internal static List<(string Key, bool Dir, long Size, DateTime Modified)> List(string archive, string? pw)
    {
        var r = Run(["l", "-slt", "-sccUTF-8", PasswordArg(pw), "--", archive], null, CancellationToken.None);
        if (r.Code != 0) throw Error(archive, pw, r);
        var result = new List<(string, bool, long, DateTime)>();
        // Bloki „Path = …” po linii „----------”; pierwszy blok (przed nią) opisuje samo archiwum.
        var body = r.Out;
        int start = body.IndexOf("\n----------", StringComparison.Ordinal);
        if (start < 0) return result;
        foreach (var block in body[start..].Split(["\r\n\r\n", "\n\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            string? path = null; bool dir = false; long size = 0; DateTime modified = DateTime.MinValue;
            foreach (var line in block.Split('\n'))
            {
                int eq = line.IndexOf(" = ", StringComparison.Ordinal);
                if (eq < 0) continue;
                var k = line[..eq].Trim();
                var v = line[(eq + 3)..].Trim();
                switch (k)
                {
                    case "Path": path = v; break;
                    case "Folder": dir |= v == "+"; break;
                    case "Attributes": dir |= v.StartsWith('D'); break;
                    case "Size": long.TryParse(v, out size); break;
                    case "Modified": DateTime.TryParse(v.Length > 19 ? v[..19] : v, out modified); break;
                }
            }
            if (path != null) result.Add((path, dir, size, modified));
        }
        return result;
    }

    /// <summary>
    /// Wypakowanie wybranych wpisów: 7-Zip wypakowuje z pełnymi ścieżkami do folderu tymczasowego obok celu,
    /// potem pliki trafiają tam, gdzie wskazuje <paramref name="destination"/> (jak przy SharpCompress).
    /// </summary>
    internal static void Extract(string archive, string? pw, List<string> keys, string target,
        Func<string, string?> destination, CancellationToken ct)
    {
        var temp = Path.Combine(target, ".e3k-7z-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            var args = new List<string> { "x", "-y", "-sccUTF-8", PasswordArg(pw), "-o" + temp, "--", archive };
            if (!keys.Contains("")) args.AddRange(keys.SelectMany(k => new[] { k, k + "/*" }));
            var r = Run(args, null, ct);
            if (r.Code > 1) throw Error(archive, pw, r);
            foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
            {
                var key = Archives.Clean(Path.GetRelativePath(temp, file));
                if (destination(key) is not { } dest) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(file, dest, overwrite: true);
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    /// <summary>Nowe archiwum 7z (<c>7z a -t7z</c>), elementy pod swoimi nazwami (praca w folderze nadrzędnym).</summary>
    internal static void Pack(IReadOnlyList<string> sources, string dest, CancellationToken ct)
    {
        var groups = sources.GroupBy(s => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)) ?? "", PathUtil.Comparer).ToList();
        try
        {
            foreach (var g in groups)
            {
                var args = new List<string> { "a", "-t7z", "-y", "-sccUTF-8", dest, "--" };
                args.AddRange(g.Select(s => Path.GetFileName(Path.TrimEndingDirectorySeparator(s))));
                var r = Run(args, g.Key, ct);
                if (r.Code > 1) throw Error(dest, null, r);
            }
        }
        catch
        {
            try { File.Delete(dest); } catch { }
            throw;
        }
    }
}
