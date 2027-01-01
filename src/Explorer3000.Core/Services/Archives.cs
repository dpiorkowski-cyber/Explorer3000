using System.Diagnostics;
using System.Security.Cryptography;
using Explorer3000.Models;
using Explorer3000.Services.Sync;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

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
/// <see cref="PackAsync"/>. Odczyt: tar (także .gz / .xz / .bz2 / .zst) przez .NET, zip (z hasłem, także AES), 7z i rar
/// przez SharpCompress;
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

    /// <summary>
    /// FOLDER (bieżący, docelowy) jest wewnątrz archiwum albo jest jego korzeniem otwartym jak folder. Dla elementów
    /// z listy (zaznaczenie, schowek, przeciąganie) - <see cref="IsEntry"/>: sam plik .zip to zwykły plik na dysku.
    /// </summary>
    public static bool IsInside(string path) => TrySplit(path, out _, out _);

    /// <summary>ELEMENT (plik albo folder) leży w środku archiwum, więc nie ma go na dysku. Sam plik archiwum - nie.</summary>
    public static bool IsEntry(string path) => TrySplit(path, out _, out var inner) && Clean(inner).Length > 0;

    /// <summary>Ścieżka do pokazania / nawigacji: plik archiwum + ścieżka wewnątrz z separatorem systemu.</summary>
    public static string Combine(string archive, string key) =>
        key.Length == 0 ? archive : archive + Path.DirectorySeparatorChar + key.Replace('/', Path.DirectorySeparatorChar);

    // ---- Hasła (tylko w pamięci, do zamknięcia programu)

    static readonly Dictionary<string, string> Passwords = new(PathUtil.Comparer);

    public static void SetPassword(string archive, string password)
    {
        lock (Passwords) Passwords[archive] = SecretMask.Remember(password);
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
        finally { TempFiles.Delete(temp); }
    }

    /// <summary>
    /// Zaszyfrowane archiwum bez podanego hasła = <see cref="ArchivePasswordException"/>. Woła się przed operacją: pytanie
    /// zadane dopiero w jej trakcie zostawało pod oknem postępu i wypakowywanie wyglądało na zawieszone.
    /// </summary>
    public static void RequirePassword(IEnumerable<string> paths)
    {
        foreach (var archive in paths.Select(p => TrySplit(p, out var a, out _) ? a : p).Distinct(PathUtil.Comparer))
            if (PasswordFor(archive) == null && GetIndex(archive).Encrypted) throw new ArchivePasswordException(archive, wrong: false);
    }

    // ---- Indeks (lista wpisów) z pamięcią podręczną

    sealed class Index
    {
        public required Dictionary<string, List<ArchiveEntry>> Children { get; init; }
        public required Dictionary<string, ArchiveEntry> All { get; init; }
        public bool Via7z { get; init; }
        /// <summary>Choć jeden plik jest zaszyfrowany (nazwy mogą być jawne).</summary>
        public bool Encrypted { get; init; }
    }

    static readonly Dictionary<string, (DateTime Mtime, long Size, Index Index)> Cache = new(PathUtil.Comparer);

    static Index GetIndex(string archive)
    {
        var fi = new FileInfo(archive);
        lock (Cache)
        {
            if (Cache.TryGetValue(archive, out var c) && c.Mtime == FileDate.Utc(fi) && c.Size == fi.Length) return c.Index;
        }
        var index = BuildIndex(archive);
        lock (Cache)
        {
            if (Cache.Count > 20) Cache.Clear();
            Cache[archive] = (FileDate.Utc(fi), fi.Length, index);
        }
        return index;
    }

    static Index BuildIndex(string archive)
    {
        var raw = new List<(string Key, bool Dir, long Size, DateTime Modified)>();
        bool via7z = false, encrypted = false;
        var pw = PasswordFor(archive);
        try
        {
            if (EndsWithAny(archive, SevenZipOnly)) throw new NotSupportedException();
            if (IsTarFamily(archive))
            {
                var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (var e in TarEntries(archive))
                {
                    bool dir = IsTarDirectory(e);
                    long size = e.EntryType == System.Formats.Tar.TarEntryType.HardLink ? sizes.GetValueOrDefault(Clean(e.LinkName)) : e.Length;
                    sizes[Clean(e.Name)] = size;
                    raw.Add((e.Name, dir, size, e.ModificationTime.LocalDateTime));
                }
            }
            else
            {
                using var a = ArchiveFactory.Open(archive, new ReaderOptions { Password = pw });
                foreach (var e in a.Entries)
                {
                    raw.Add((e.Key ?? "", e.IsDirectory, e.Size, e.LastModifiedTime ?? DateTime.MinValue));
                    encrypted |= !e.IsDirectory && e.IsEncrypted;
                }
            }
        }
        catch (Exception ex) when (IsPasswordError(ex))
        {
            throw new ArchivePasswordException(archive, pw != null);
        }
        catch (Exception ex) when (ex is not SparseTarException && SevenZip.Available)
        {
            // Format, którego SharpCompress nie zna (albo uszkodzony nagłówek): spróbuj 7-Zipem.
            try
            {
                (raw, encrypted) = SevenZip.List(archive, pw);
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
        return new Index { Children = children, All = all, Via7z = via7z, Encrypted = encrypted };
    }

    /// <summary>„./a/b/”, „a\b”, „/a/b” → „a/b”; „..” odrzucane (ochrona przed wyjściem poza folder przy wypakowaniu).</summary>
    internal static string Clean(string key)
    {
        var parts = key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != ".").ToList();
        if (parts.Any(p => p == "..")) return "";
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
                Modified = e.Modified == DateTime.MinValue ? FileDate.Local(archive) : e.Modified,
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

    /// <summary>Ile jest do wypakowania (pliki i całe foldery).</summary>
    public static (long Bytes, int Files) Measure(IEnumerable<string> paths)
    {
        long total = 0;
        int files = 0;
        foreach (var e in EntriesOf(paths).Where(e => !e.IsDirectory))
        {
            total += e.Size;
            files++;
        }
        return (total, files);
    }

    /// <summary>Wskazane elementy z archiwów razem z zawartością folderów.</summary>
    static IEnumerable<ArchiveEntry> EntriesOf(IEnumerable<string> paths)
    {
        foreach (var group in paths.Select(p => TrySplit(p, out var a, out var i) ? (a, Clean(i)) : default).Where(x => x.a != null).GroupBy(x => x.a, PathUtil.Comparer))
        {
            var index = GetIndex(group.Key);
            foreach (var (_, key) in group)
                foreach (var e in index.All.Values.Where(e => e.Key == key || key.Length == 0 || e.Key.StartsWith(key + "/", StringComparison.Ordinal)))
                    yield return e;
        }
    }

    /// <summary>
    /// Wypakowuje elementy (pliki i foldery wewnątrz jednego archiwum) do <paramref name="targetDir"/>: każdy pod swoją
    /// nazwą, foldery z zawartością (jak kopiowanie). Istniejące pliki są zastępowane - konflikty rozstrzyga wcześniej
    /// zwykłe kopiowanie (wypakowanie idzie do folderu tymczasowego). Przerwanie: częściowy plik usuwany.
    /// Zwraca dowiązania, których nie utworzono („nazwa: powód”).
    /// </summary>
    /// <param name="checkpoint">Wołane co kawałek danych (<see cref="QueuedOperation.Checkpoint"/>).</param>
    public static async Task<IReadOnlyList<string>> ExtractAsync(IReadOnlyList<string> paths, string targetDir,
        IProgress<SyncProgress>? progress, CancellationToken ct, Action? checkpoint = null)
    {
        var skipped = new List<string>();
        if (paths.Count == 0) return skipped;
        if (!TrySplit(paths[0], out var archive, out _)) throw new ArgumentException(L.T($"„{paths[0]}” nie leży w archiwum."));
        var keys = paths.Select(p => TrySplit(p, out _, out var i) ? Clean(i) : "").ToList();
        var index = GetIndex(archive);
        var (total, count) = Measure(paths);
        int unpacked = 0;
        Directory.CreateDirectory(targetDir);
        var targetFull = Path.GetFullPath(targetDir);
        var physical = OperatingSystem.IsWindows() ? null : Physical(targetFull);

        // Wpis → ścieżka docelowa (względem folderu nadrzędnego wybranego elementu), null = nie wypakowujemy.
        string? Destination(string entryKey)
        {
            foreach (var key in keys)
            {
                if (key.Length != 0 && entryKey != key && !entryKey.StartsWith(key + "/", StringComparison.Ordinal)) continue;
                int slash = key.LastIndexOf('/');
                var relative = key.Length == 0 ? entryKey : slash < 0 ? entryKey : entryKey[(slash + 1)..];
                var dest = Path.GetFullPath(Path.Combine(targetFull, relative.Replace('/', Path.DirectorySeparatorChar)));
                // Ochrona przed „../” w nazwach (zip-slip) i przed dowiązaniem, które już leży w folderze docelowym.
                return PathUtil.IsSameOrInside(dest, targetFull) && StaysIn(Path.GetDirectoryName(dest)!, physical) ? dest : null;
            }
            return null;
        }

        // Puste foldery (i foldery wskazane wprost) też mają powstać. Prawa dostają na końcu.
        var made = new List<(string Dir, string Key)>();
        foreach (var e in index.All.Values.Where(e => e.IsDirectory).OrderBy(e => e.Key.Length))
            if (Destination(e.Key) is { } dir && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
                made.Add((dir, e.Key));
            }

        long done = 0;
        var pw = PasswordFor(archive);
        // SharpCompress gubi prawa Uniksa z 7z - bierzemy je z listy 7-Zipa (bez 7-Zipa zostają domyślne).
        var sevenModes = !OperatingSystem.IsWindows() && SevenZip.Available && (index.Via7z || EndsWithAny(archive, [".7z"]))
            ? await Task.Run(() => SevenZip.UnixModes(archive, pw, ct), ct).ConfigureAwait(false)
            : [];
        var dirModes = new Dictionary<string, int>(sevenModes, StringComparer.Ordinal);
        // Prawa folderów z archiwum (prywatny zostaje prywatny); właściciel zawsze może w nich pracować.
        void ApplyDirModes()
        {
            foreach (var (dir, key) in Enumerable.Reverse(made))
                if (!OperatingSystem.IsWindows() && dirModes.TryGetValue(key, out var a) && UnixMode(a) is { } mode)
                    try { File.SetUnixFileMode(dir, mode | UnixFileMode.UserExecute); } catch { }
        }
        // Dowiązania powstają na końcu: żaden wpis nie jest pisany przez dowiązanie z tego samego archiwum.
        var links = new List<(string Dest, string Target)>();
        if (index.Via7z)
        {
            void Percent(double part) => progress?.Report(new SyncProgress((long)(total * part), total, 0, 0, archive, targetFull));
            await Task.Run(() => SevenZip.Extract(archive, pw, keys, targetFull, Destination, ct, links, Percent), ct).ConfigureAwait(false);
            WriteLinks(links, targetFull, physical, skipped);
            ApplyDirModes();
            progress?.Report(new SyncProgress(total, total, count, count, ""));
            return skipped;
        }

        async Task WriteFile(string dest, DateTime? modified, Func<Stream> open, int? attrib, SparseTar? sparse = null)
        {
            unpacked++;
            // Dowiązanie, które już tu jest, zastępujemy - nie piszemy przez nie.
            if (FsEntry.LinkTarget(dest) != null) File.Delete(dest);
            try
            {
                await using (var src = sparse == null ? open() : null)
                await using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                {
                    var buffer = new byte[1 << 16];
                    long start = done;
                    var (data, parts) = sparse?.Open() ?? (src!, [(0, long.MaxValue)]);
                    foreach (var (offset, length) in parts)
                    {
                        // Puste miejsca przeskakujemy: obraz 100 GB z 2 GB danych zajmie na dysku 2 GB, jak przed spakowaniem.
                        if (sparse != null) dst.Position = offset;
                        long left = length;
                        int n;
                        while (left > 0 && (n = await data.ReadAsync(buffer.AsMemory(0, (int)Math.Min(left, buffer.Length)), ct).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                            left -= n;
                            done += n;
                            progress?.Report(new SyncProgress(done, Math.Max(done, total), Math.Min(unpacked, count), count, archive, dest));
                            checkpoint?.Invoke();
                        }
                        if (sparse != null && left > 0) throw new EndOfStreamException(L.T($"{sparse.Name}: archiwum urywa się w środku pliku"));
                    }
                    if (sparse != null)
                    {
                        dst.SetLength(sparse.Size);
                        done = start + sparse.Size;
                    }
                }
                if (UnixMode(attrib) is { } mode)
                {
                    // FAT i NTFS praw nie przechowują: odmowa nie może przerwać wypakowania.
                    try { File.SetUnixFileMode(dest, mode); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                if (modified is { } m && m > DateTime.MinValue) File.SetLastWriteTime(dest, m);
            }
            catch
            {
                try { File.Delete(dest); } catch { }
                throw;
            }
        }

        var hard = new List<(string Dest, string Source)>();
        var written = new Dictionary<string, string>(StringComparer.Ordinal); // wpis → wypakowany plik
        if (IsTarFamily(archive))
        {
            foreach (var e in TarEntries(archive))
            {
                ct.ThrowIfCancellationRequested();
                // Nazwa z „..” (złośliwe archiwum) czyści się do „” - pomijamy wpis zamiast pisać w folder docelowy.
                var clean = Clean(e.Name);
                if (IsTarDirectory(e)) dirModes[clean] = (int)e.Mode << 16;
                if (IsTarDirectory(e) || clean.Length == 0 || Destination(clean) is not { } dest) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (e.EntryType == System.Formats.Tar.TarEntryType.SymbolicLink) links.Add((dest, e.LinkName));
                else if (e.EntryType == System.Formats.Tar.TarEntryType.HardLink) hard.Add((dest, Clean(e.LinkName)));
                else
                {
                    await WriteFile(dest, e.ModificationTime.LocalDateTime, () => e.Entry.DataStream ?? Stream.Null, (int)e.Mode, e.Sparse).ConfigureAwait(false);
                    written[clean] = dest;
                }
            }

            // Twarde dowiązanie: kopia pliku, na który wskazuje. Gdy tamtego nie wypakowywano - drugi przebieg.
            var missing = hard.Where(h => !written.ContainsKey(h.Source)).ToLookup(h => h.Source, h => h.Dest, StringComparer.Ordinal);
            if (missing.Count > 0)
                foreach (var e in TarEntries(archive))
                {
                    ct.ThrowIfCancellationRequested();
                    var clean = Clean(e.Name);
                    if (!missing.Contains(clean) || written.ContainsKey(clean) || e.EntryType == System.Formats.Tar.TarEntryType.HardLink) continue;
                    if (e.EntryType == System.Formats.Tar.TarEntryType.SymbolicLink)
                    {
                        foreach (var dest in missing[clean]) links.Add((dest, e.LinkName)); // twarde do dowiązania
                        continue;
                    }
                    var first = missing[clean].First();
                    await WriteFile(first, e.ModificationTime.LocalDateTime, () => e.Entry.DataStream ?? Stream.Null, (int)e.Mode, e.Sparse).ConfigureAwait(false);
                    written[clean] = first;
                }
            foreach (var (dest, source) in hard)
            {
                if (!written.TryGetValue(source, out var from) || from == dest) continue;
                if (FsEntry.LinkTarget(dest) != null) File.Delete(dest);
                File.Copy(from, dest, overwrite: true);
            }
            WriteLinks(links, targetFull, physical, skipped);
            ApplyDirModes();
            return skipped;
        }

        try
        {
            using var a = ArchiveFactory.Open(archive, new ReaderOptions { Password = pw });
            // 7z „solid”: wpisy po kolei, bo każdy osobno rozpakowuje blok od początku.
            foreach (var e in a.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var clean = Clean(e.Key ?? "");
                int? attrib = sevenModes.TryGetValue(clean, out var unix) ? unix : AttribOf(e);
                if (e.IsDirectory)
                {
                    if (attrib is { } bits) dirModes[clean] = bits;
                    continue;
                }
                if (clean.Length == 0 || Destination(clean) is not { } dest) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (LinkOf(e) is { Length: > 0 } linkTarget) links.Add((dest, linkTarget));
                else if (StoredLinkTarget(e) is { } stored) links.Add((dest, stored));
                else await WriteFile(dest, e.LastModifiedTime, e.OpenEntryStream, attrib).ConfigureAwait(false);
            }
            WriteLinks(links, targetFull, physical, skipped);
            ApplyDirModes();
        }
        catch (Exception ex) when (IsPasswordError(ex) && ex is not OperationCanceledException)
        {
            throw new ArchivePasswordException(archive, pw != null);
        }
        return skipped;
    }

    /// <summary>Komunikat o dowiązaniach, których nie utworzono przy wypakowaniu (okna obu systemów); null = wszystkie są.</summary>
    public static string? SkippedLinksText(IReadOnlyList<string> skipped) => skipped.Count == 0 ? null
        : L.T($"Nie wypakowano skrótów do innych plików ({skipped.Count}):") + "\n\n" + string.Join("\n", skipped.Take(15))
          + (skipped.Count > 15 ? "\n" + L.T($"...i {skipped.Count - 15} więcej") : "");

    /// <summary>
    /// Wpisy tar (także skompresowanego) czytane przez .NET: SharpCompress przycina spacje na brzegach nazw („a ” i
    /// „a” to był ten sam plik) i nie odróżnia twardych dowiązań od symbolicznych. <c>DataStream</c> wpisu jest ważny
    /// do pobrania następnego.
    /// </summary>
    static IEnumerable<TarItem> TarEntries(string archive)
    {
        using var file = File.OpenRead(archive);
        using var data = TarData(archive, file);
        using var tar = new System.Formats.Tar.TarReader(data);
        while (Next() is { } e)
        {
            // Starszy zapis pliku rzadkiego czyta 7-Zip - nie wolno go po cichu pominąć.
            if (e.EntryType == System.Formats.Tar.TarEntryType.SparseFile) throw new InvalidDataException(e.Name);
            if (IsTarDirectory(e) || e.EntryType is System.Formats.Tar.TarEntryType.RegularFile or System.Formats.Tar.TarEntryType.V7RegularFile
                or System.Formats.Tar.TarEntryType.ContiguousFile
                or System.Formats.Tar.TarEntryType.SymbolicLink or System.Formats.Tar.TarEntryType.HardLink)
                yield return new TarItem(e, SparseOf(e));
        }

        // Najstarszy zapis (0.0) powtarza te same klucze i .NET odrzuca nagłówek, a 7-Zip oddałby okrojony plik.
        System.Formats.Tar.TarEntry? Next()
        {
            try { return tar.GetNextEntry(); }
            catch (InvalidDataException) when (HasOldSparse(archive)) { throw new SparseTarException(Path.GetFileName(archive)); }
        }

        static SparseTar? SparseOf(System.Formats.Tar.TarEntry e)
        {
            try { return SparseTar.Of(e); }
            catch (InvalidDataException) { throw new SparseTarException(e.Name); }
        }
    }

    static Stream TarData(string archive, Stream file) =>
        EndsWithAny(archive, [".tar.gz", ".tgz"]) ? new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress)
        : EndsWithAny(archive, [".tar.xz", ".txz"]) ? new SharpCompress.Compressors.Xz.XZStream(file)
        : EndsWithAny(archive, [".tar.bz2", ".tbz2", ".tbz"]) ? new SharpCompress.Compressors.BZip2.BZip2Stream(file, SharpCompress.Compressors.CompressionMode.Decompress, true)
        : EndsWithAny(archive, [".tar.zst", ".tzst"]) ? new SharpCompress.Compressors.ZStandard.DecompressionStream(file)
        : file;

    /// <summary>Czy w tar jest plik rzadki w zapisie 0.0. Czyta całe archiwum, ale tylko takie, którego .NET nie przyjął.</summary>
    static bool HasOldSparse(string archive)
    {
        var key = System.Text.Encoding.ASCII.GetBytes(SparseTar.Prefix + "numblocks=");
        using var file = File.OpenRead(archive);
        using var data = TarData(archive, file);
        var buffer = new byte[1 << 20];
        int kept = 0;
        for (int n; (n = data.Read(buffer, kept, buffer.Length - kept)) > 0;)
        {
            var seen = buffer.AsSpan(0, kept + n);
            if (seen.IndexOf(key) >= 0) return true;
            kept = Math.Min(key.Length - 1, seen.Length);
            seen[^kept..].CopyTo(buffer);
        }
        return false;
    }

    /// <summary>Wpis tar. Plik rzadki ma prawdziwą nazwę i pełny rozmiar, choć w archiwum są tylko jego dane.</summary>
    sealed record TarItem(System.Formats.Tar.TarEntry Entry, SparseTar? Sparse)
    {
        public string Name => Sparse?.Name ?? Entry.Name;
        public long Length => Sparse?.Size ?? Entry.Length;
        public System.Formats.Tar.TarEntryType EntryType => Entry.EntryType;
        public string LinkName => Entry.LinkName;
        public DateTimeOffset ModificationTime => Entry.ModificationTime;
        public UnixFileMode Mode => Entry.Mode;
    }

    // „DirectoryList” to folder w kopiach przyrostowych GNU tar (-g).
    static bool IsTarDirectory(System.Formats.Tar.TarEntry e) =>
        e.EntryType is System.Formats.Tar.TarEntryType.Directory or System.Formats.Tar.TarEntryType.DirectoryList;
    static bool IsTarDirectory(TarItem e) => IsTarDirectory(e.Entry);

    /// <summary>Tar, którego nie odtworzymy wiernie - także 7-Zipem, więc bez drugiej próby.</summary>
    sealed class SparseTarException(string name)
        : IOException(L.T($"{name}: plik rzadki (tar --sparse) - wypakuj to archiwum poleceniem „tar -xf”"));

    /// <summary>
    /// Fizyczne miejsce ścieżki: dowiązania rozwijane po kolei, jak robi to jądro („a/..” to rodzic CELU „a”, nie
    /// folder, w którym „a” leży), brakujące elementy dosłownie. Null przy dowiązaniach w kółko.
    /// </summary>
    static string? Physical(string path)
    {
        var rest = new Stack<string>(path.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse());
        var real = "/";
        for (int hops = 0; rest.TryPop(out var part);)
        {
            if (part == ".") continue;
            if (part == "..") { real = Path.GetDirectoryName(real) ?? "/"; continue; }
            var next = Path.Combine(real, part);
            if (FsEntry.LinkTarget(next) is not { } target) { real = next; continue; }
            if (++hops > 40) return null;
            if (target.StartsWith('/')) real = "/";
            foreach (var p in target.Split('/', StringSplitOptions.RemoveEmptyEntries).Reverse()) rest.Push(p);
        }
        return real;
    }

    /// <summary>Czy ścieżka naprawdę leży w folderze <paramref name="root"/> (null = Windows, nie sprawdzamy).</summary>
    static bool StaysIn(string path, string? root) =>
        root == null || Physical(path) is { } real && PathUtil.IsSameOrInside(real, root);

    static void WriteLinks(IReadOnlyList<(string Dest, string Target)> links, string targetFull, string? physical, List<string> skipped)
    {
        string Label(string dest) => Path.GetRelativePath(targetFull, dest).Replace('\\', '/');
        var made = new List<string>();
        var queue = links.Select(l => (l.Dest, Target: OperatingSystem.IsWindows() ? l.Target.Replace('/', '\\') : l.Target)).ToList();
        while (queue.Count > 0)
        {
            // Windows ma osobne dowiązania do plików i do folderów: najpierw te, których cel już jest (dowiązanie do
            // dowiązania czeka na tamto), a na końcu te bez celu.
            var waiting = OperatingSystem.IsWindows()
                ? queue.Where(l => !Path.Exists(Path.Combine(Path.GetDirectoryName(l.Dest)!, l.Target))).ToList()
                : [];
            var now = waiting.Count == queue.Count ? queue : queue.Except(waiting).ToList();
            foreach (var (dest, target) in now)
            {
                var refusal = StaysIn(Path.GetDirectoryName(dest)!, physical) ? WriteLink(dest, target, targetFull) : OutsideText;
                if (refusal == null) made.Add(dest);
                else skipped.Add($"{Label(dest)}: {refusal}");
            }
            queue = now == queue ? [] : waiting;
        }
        // „b → a/..” obok „a → .” prowadzi na zewnątrz, choć w zapisie celu tego nie widać. Po jednym: usunięcie
        // jednego dowiązania zmienia to, dokąd prowadzą inne.
        var root = OperatingSystem.IsWindows() ? FsEntry.RealPath(targetFull) : physical;
        if (root == null) return;
        string? Real(string link) => OperatingSystem.IsWindows() ? FsEntry.RealPath(link) : Physical(link);
        while (made.FirstOrDefault(l => FsEntry.LinkTarget(l) != null && Real(l) is { } real && !PathUtil.IsSameOrInside(real, root)) is { } escaping)
        {
            TreeCopy.DeleteEntry(escaping);
            made.Remove(escaping);
            skipped.Add($"{Label(escaping)}: {OutsideText}");
        }
    }

    static string OutsideText => L.T("dowiązanie prowadzi poza wypakowane pliki");

    /// <summary>
    /// Cel dowiązania zapisanego w zip albo 7z jak plik; null = zwykły plik. Z Uniksa: rodzaj w prawach (S_IFLNK),
    /// treścią jest cel. 7-Zip na Windows: atrybut punktu ponownej analizy, treścią są jego dane.
    /// </summary>
    private static string? StoredLinkTarget(IArchiveEntry e)
    {
        int? unix = e switch
        {
            SharpCompress.Common.Zip.ZipEntry => AttribOf(e),
            SharpCompress.Common.SevenZip.SevenZipEntry s when (s.ExtendedAttrib & 0x8000) != 0 => s.ExtendedAttrib,
            _ => null,
        };
        if (unix is { } a && ((a >> 16) & 0xF000) == 0xA000) return ReadLinkTarget(e.OpenEntryStream);
        if (e is not SharpCompress.Common.SevenZip.SevenZipEntry || (AttribOf(e) & (int)FileAttributes.ReparsePoint) is null or 0) return null;
        return ReadLinkBytes(e.OpenEntryStream) is { } data ? ReparseTarget(data) : null;
    }

    /// <summary>
    /// Dane punktu ponownej analizy (REPARSE_DATA_BUFFER): cel dowiązania symbolicznego Windows z „/”. Cel bezwzględny
    /// zaczyna się od „/”, więc ochrona go odrzuci. Null = to nie dowiązanie symboliczne (junction, coś innego).
    /// </summary>
    internal static string? ReparseTarget(byte[] data)
    {
        const uint Symlink = 0xA000000C;
        if (data.Length < 20 || BitConverter.ToUInt32(data, 0) != Symlink) return null;
        int substitute = BitConverter.ToUInt16(data, 8), substituteLength = BitConverter.ToUInt16(data, 10);
        int print = BitConverter.ToUInt16(data, 12), printLength = BitConverter.ToUInt16(data, 14);
        bool relative = (BitConverter.ToUInt32(data, 16) & 1) != 0;
        var (offset, length) = printLength > 0 ? (print, printLength) : (substitute, substituteLength);
        if (length == 0 || length % 2 != 0 || 20 + offset + length > data.Length) return null;
        var target = System.Text.Encoding.Unicode.GetString(data, 20 + offset, length).Replace('\\', '/');
        return relative ? target : "/" + target;
    }

    /// <summary>Treść małego wpisu (cel dowiązania); null = pusta albo za duża.</summary>
    static byte[]? ReadLinkBytes(Func<Stream> open)
    {
        using var stream = open();
        var buffer = new byte[4097];
        int n = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return n is 0 or > 4096 ? null : buffer[..n];
    }

    /// <summary>Cel z treści wpisu; null = to nie wygląda na ścieżkę (zostaje zwykłym plikiem).</summary>
    static string? ReadLinkTarget(Func<Stream> open)
    {
        if (ReadLinkBytes(open) is not { } bytes) return null;
        try
        {
            var target = new System.Text.UTF8Encoding(false, true).GetString(bytes);
            return target.Contains('\0') ? null : target;
        }
        catch (System.Text.DecoderFallbackException) { return null; }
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

    // Nie każdy format ma atrybuty.
    private static int? AttribOf(SharpCompress.Common.IEntry e)
    {
        try { return e.Attrib; }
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
    /// Dowiązanie symboliczne z archiwum: tylko gdy cel jest względny i zostaje w folderze docelowym (ochrona przed
    /// archiwum, które przez dowiązanie pisze poza folder). Zwraca null, gdy powstało, albo powód pominięcia.
    /// </summary>
    private static string? WriteLink(string dest, string linkTarget, string targetFull)
    {
        if (Path.IsPathRooted(linkTarget)) return OutsideText;
        var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dest)!, linkTarget));
        if (!PathUtil.IsSameOrInside(resolved, targetFull)) return OutsideText;
        // Prawdziwy folder z archiwum zostaje.
        if (FsEntry.LinkTarget(dest) == null && Directory.Exists(dest)) return L.T("w tym miejscu jest folder");
        try
        {
            if (FsEntry.LinkTarget(dest) != null) TreeCopy.DeleteEntry(dest);
            else if (File.Exists(dest)) File.Delete(dest);
            if (OperatingSystem.IsWindows() && Directory.Exists(resolved)) Directory.CreateSymbolicLink(dest, linkTarget);
            else File.CreateSymbolicLink(dest, linkTarget);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperatingSystem.IsWindows()
                ? L.T($"nie udało się utworzyć dowiązania ({ex.Message}). Windows wymaga trybu dewelopera albo praw administratora.")
                : L.T($"nie udało się utworzyć dowiązania ({ex.Message})");
        }
        return null;
    }

    /// <summary>
    /// Plik z archiwum do otwarcia programem: wypakowany do folderu tymczasowego (jeden folder na archiwum i jego
    /// wersję, więc ponowne otwarcie nie wypakowuje jeszcze raz). Zwraca pełną ścieżkę wypakowanego pliku / folderu.
    /// </summary>
    public static async Task<string> ExtractForOpenAsync(string path, CancellationToken ct)
    {
        if (!TrySplit(path, out var archive, out var inner)) return path;
        var key = Clean(inner);
        // Dowiązanie: otwieramy to, na co wskazuje w archiwum (samo nie ma treści).
        for (int hop = 0; await Task.Run(() => LinkInArchive(archive, key), ct).ConfigureAwait(false) is { } link; hop++)
        {
            int cut = key.LastIndexOf('/');
            if (hop >= 16 || !LinkStaysInArchive(key, link)) throw new IOException($"{key}: {OutsideText}");
            var parts = new List<string>(cut < 0 ? [] : key[..cut].Split('/'));
            foreach (var part in link.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
                if (part == "..") parts.RemoveAt(parts.Count - 1);
                else if (part != ".") parts.Add(part);
            key = string.Join('/', parts);
            path = Combine(archive, key);
        }
        var fi = new FileInfo(archive);
        // Osobny folder na wpis: „a/x.txt” i „b/x.txt” tej samej wielkości to nie ten sam plik.
        var id = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{fi.FullName}|{fi.Length}|{FileDate.Utc(fi).Ticks}|{key}")))[..16];
        var dir = Path.Combine(TempRoot, id);
        int slash = key.LastIndexOf('/');
        var target = Path.Combine(dir, slash < 0 ? key : key[(slash + 1)..]);
        if (File.Exists(target) && new FileInfo(target).Length == (Find(path)?.Size ?? -1)) return target;
        await ExtractAsync([path], dir, null, ct).ConfigureAwait(false);
        return target;
    }

    /// <summary>Cel dowiązania zapisanego w archiwum pod tym wpisem; null = to nie dowiązanie.</summary>
    static string? LinkInArchive(string archive, string key)
    {
        var index = GetIndex(archive);
        // Treść dowiązania to sama ścieżka: większych plików nie ma po co czytać drugi raz.
        if (index.Via7z || !index.All.TryGetValue(key, out var found) || found.IsDirectory || found.Size > 4096) return null;
        if (IsTarFamily(archive))
        {
            foreach (var e in TarEntries(archive))
                if (Clean(e.Name) == key)
                    return e.EntryType == System.Formats.Tar.TarEntryType.SymbolicLink ? e.LinkName : null;
            return null;
        }
        var pw = PasswordFor(archive);
        try
        {
            using var a = ArchiveFactory.Open(archive, new ReaderOptions { Password = pw });
            var entry = a.Entries.FirstOrDefault(e => !e.IsDirectory && Clean(e.Key ?? "") == key);
            if (entry == null) return null;
            return LinkOf(entry) is { Length: > 0 } target ? target : StoredLinkTarget(entry);
        }
        catch (Exception ex) when (IsPasswordError(ex))
        {
            throw new ArchivePasswordException(archive, pw != null);
        }
    }

    /// <summary>Folder na wypakowane pliki do otwarcia i małe elementy w drodze do celu (stare usuwa <see cref="TempFiles.CleanUp"/>).</summary>
    public static string TempRoot => TempFiles.Cache("archiwa"); // i18n: bez tłumaczenia (nazwa folderu)

    /// <summary>
    /// Gdzie wypakować elementy, zanim trafią na swoje miejsce. Duże od razu w folderze docelowym (<c>Beside</c>): potem
    /// tylko zmieniają miejsce, zamiast zapisywać się na dysku drugi raz. Małe osobno, żeby w folderze nic nie mignęło.
    /// </summary>
    public static (string Folder, bool Beside) NewTemp(IReadOnlyList<string> paths, string targetDir, long bytes) =>
        bytes >= LargeTemp && Directory.Exists(targetDir) && TreeDelete.CanWriteTo(targetDir) && FitsOn(FileSystems.TypeOf(targetDir), paths)
            ? (TempFiles.Beside(targetDir, "archiwum"), true) // i18n: bez tłumaczenia (nazwa folderu)
            : (Path.Combine(TempRoot, "kopia-" + Guid.NewGuid().ToString("N")[..8]), false);

    internal static long LargeTemp { get; set; } = 256L << 20;

    /// <summary>
    /// Postęp wypakowywania z miejscem, w którym plik na końcu się znajdzie, zamiast folderu roboczego
    /// (<see cref="NewTemp"/>): dla użytkownika jest to szczegół, o którym nie musi wiedzieć.
    /// </summary>
    public static IProgress<SyncProgress> ShowTarget(IProgress<SyncProgress> progress, string temp, string targetDir) => new TargetProgress(progress, temp, targetDir);

    sealed class TargetProgress(IProgress<SyncProgress> progress, string temp, string targetDir) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress p) => progress.Report(p with { Target = PathUtil.Rebase(p.Target, temp, targetDir) });
    }

    static readonly HashSet<string> UnixTypes = new(StringComparer.Ordinal) { "ext2", "ext3", "ext4", "btrfs", "xfs", "f2fs", "zfs", "bcachefs", "jfs", "tmpfs", "overlay" };

    /// <summary>
    /// Czy dysk przyjmie wszystkie nazwy i rozmiary. FAT, NTFS i serwery odrzucają część nazw albo mieszają „Dok” z „dok”:
    /// wtedy decyduje o tym zwykłe kopiowanie, plik po pliku, a nie jeden błąd dla całego archiwum.
    /// </summary>
    internal static bool FitsOn(string? type, IReadOnlyList<string> paths)
    {
        if (type != null && UnixTypes.Contains(type)) return true;
        bool fat32 = type is "vfat" or "msdos" || type?.StartsWith("FAT", StringComparison.OrdinalIgnoreCase) == true;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in EntriesOf(paths))
            if (fat32 && e.Size > uint.MaxValue || !seen.Add(e.Key) || WinNames.EndsBadly(e.Key) || e.Key.Any(c => c < ' ' || "<>:\"\\|?*".Contains(c))) return false;
        return true;
    }

    // ---- Tworzenie archiwów

    public enum PackFormat { Zip, TarGz, SevenZip }

    public static string Extension(PackFormat f) => f switch
    {
        PackFormat.Zip => ".zip",
        PackFormat.TarGz => ".tar.gz",
        _ => ".7z",
    };

    /// <summary>Czy pracę wykona 7-Zip. To osobny program: nie da się go wstrzymać.</summary>
    public static bool Uses7Zip(PackFormat format, bool encrypted) => format == PackFormat.SevenZip || encrypted;

    /// <summary>Element wskazany do spakowania i nazwa, pod którą trafi do archiwum.</summary>
    internal sealed record PackSource(string Path, string Name, bool IsDirectory);

    /// <summary>Co trafi do archiwum, a co zostaje poza nim.</summary>
    sealed class PackContent
    {
        public List<PackSource> Sources { get; } = new();
        public List<(string Full, string Name)> Files { get; } = new();
        public List<(string Full, string Name)> Dirs { get; } = new();
        /// <summary>Dowiązania, potoki i gniazda wewnątrz folderów - ścieżki względem folderu źródła (dla 7-Zip).</summary>
        public List<(string Parent, string Relative)> Excluded { get; } = new();
        /// <summary>Dowiązania pominięte.</summary>
        public int Links { get; set; }
        /// <summary>Dowiązania zapisywane jako dowiązania („Spakuj…” z tą opcją): cel tak, jak stoi w dowiązaniu.</summary>
        public List<(string Full, string Name, string Target)> LinkEntries { get; } = new();
    }

    /// <summary>
    /// Czy ten format umie zapisać dowiązanie jako dowiązanie. zip i tar.gz - tak; 7z - gdy zainstalowany 7-Zip to
    /// potrafi (<see cref="SevenZip.StoresLinks"/>).
    /// </summary>
    public static bool CanStoreLinks(PackFormat format) => format != PackFormat.SevenZip || SevenZip.StoresLinks;

    /// <summary>Wyjaśnienie pod nieaktywną opcją dowiązań w „Spakuj…” (<see cref="CanStoreLinks"/> = fałsz).</summary>
    public static string LinksUnavailableText => L.T("Zainstalowany 7-Zip jest za stary, żeby zapisać skróty. Jeśli mają trafić do archiwum, wybierz zip albo tar.gz.");

    /// <summary>Dowiązanie symboliczne (na Windows: nie junction ani punkt montowania).</summary>
    static bool IsSymlink(string path, FileAttributes attributes) =>
        (attributes & FileAttributes.ReparsePoint) != 0 && FsEntry.LinkTarget(path) != null
        && !(OperatingSystem.IsWindows() && WinNative.IsJunction(path));

    /// <summary>Cel w zapisie archiwum: separatorem jest „/”, także z Windows.</summary>
    static string StoredTarget(string target) => OperatingSystem.IsWindows() ? target.Replace('\\', '/') : target;

    /// <summary>
    /// Czy po wypakowaniu całego archiwum dowiązanie <paramref name="name"/> → <paramref name="target"/> zostaje
    /// wśród wypakowanych plików. Inne (ścieżka bezwzględna, „..” ponad korzeń) wypakowanie odrzuca.
    /// </summary>
    internal static bool LinkStaysInArchive(string name, string target)
    {
        if (Path.IsPathRooted(target)) return false;
        int depth = name.Count(c => c == '/');
        foreach (var part in target.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..") { if (--depth < 0) return false; }
            else if (part != ".") depth++;
        }
        return true;
    }

    /// <summary>Komunikat po spakowaniu (okna obu systemów); null = nie ma o czym mówić.</summary>
    public static string? PackReport(string archive, IReadOnlyList<string> warnings, IReadOnlyList<string> unrestorable)
    {
        static string Head(IReadOnlyList<string> lines) => string.Join("\n", lines.Take(15))
            + (lines.Count > 15 ? "\n" + L.T($"...i {lines.Count - 15} więcej") : "");
        var parts = new List<string>();
        if (warnings.Count > 0) parts.Add(L.T($"Utworzono {archive}, ale nie wszystko do niego trafiło:") + "\n\n" + Head(warnings));
        else if (unrestorable.Count > 0) parts.Add(L.T($"Utworzono {archive}."));
        if (unrestorable.Count > 0)
            parts.Add(L.T("Te skróty są w archiwum, ale Explorer3000 ich nie wypakuje, bo prowadzą do plików spoza archiwum:") + "\n\n" + Head(unrestorable));
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>
    /// Nazwy w archiwum: każdy element pod swoją nazwą, a drugi i kolejny o tej samej (pliki z różnych folderów,
    /// np. z wyników wyszukiwania) - „nazwa (2)”. Inaczej w archiwum byłyby dwa takie same wpisy i po wypakowaniu
    /// zostawałby jeden.
    /// </summary>
    static List<PackSource> Named(IReadOnlyList<string> sources, List<string> warnings)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(PathUtil.Comparer);
        foreach (var raw in sources)
        {
            var path = Path.TrimEndingDirectorySeparator(raw);
            if (!seen.Add(path)) continue;
            if (Path.GetFileName(path).Length == 0) throw new IOException(L.T($"Nie można spakować całego dysku ({raw})."));
            if (!FsEntry.Exists(path)) warnings.Add(L.T($"{Path.GetFileName(path)}: już nie istnieje"));
            else paths.Add(path);
        }
        var original = paths.Select(p => Path.GetFileName(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<PackSource>();
        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);
            bool dir = Directory.Exists(path);
            if (!used.Add(name))
            {
                for (int i = 2; ; i++)
                {
                    var candidate = PathUtil.NumberedName(name, dir, i);
                    if (original.Contains(candidate) || !used.Add(candidate)) continue;
                    name = candidate;
                    break;
                }
            }
            result.Add(new PackSource(path, name, dir));
        }
        return result;
    }

    static bool LeadsNowhere(string link)
    {
        try { return new FileInfo(link).ResolveLinkTarget(returnFinalTarget: true) is { Exists: false }; }
        catch (IOException) { return true; } // dowiązanie w kółko
    }

    static PackContent ListForPack(IReadOnlyList<string> sources, List<string> warnings, CancellationToken ct, bool keepLinks)
    {
        var content = new PackContent();
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };

        void Walk(DirectoryInfo dir, string name, string parent, string relative)
        {
            content.Dirs.Add((dir.FullName, name));
            List<FileSystemInfo> children;
            try { children = dir.EnumerateFileSystemInfos("*", options).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{name}: {ex.Message}");
                return;
            }
            foreach (var child in children)
            {
                ct.ThrowIfCancellationRequested();
                var childName = name + "/" + child.Name;
                var childRelative = relative + Path.DirectorySeparatorChar + child.Name;
                if (WinNames.Misread(child.FullName))
                {
                    content.Excluded.Add((parent, childRelative));
                    warnings.Add(WinNames.Refusal(child.FullName));
                    continue;
                }
                try
                {
                    var kind = TreeCopy.KindOf(child);
                    // Dowiązania (także plikowe na Windows) nie są treścią folderu; chmurowe pliki „na żądanie” - są.
                    if ((child.Attributes & FileAttributes.ReparsePoint) != 0 && child.LinkTarget != null)
                    {
                        if (keepLinks && IsSymlink(child.FullName, child.Attributes))
                            content.LinkEntries.Add((child.FullName, childName, StoredTarget(child.LinkTarget)));
                        else
                        {
                            if (kind != EntryKind.Shim) content.Links++;
                            content.Excluded.Add((parent, childRelative));
                        }
                    }
                    else if (kind == EntryKind.Special)
                    {
                        content.Excluded.Add((parent, childRelative));
                        warnings.Add($"{childName}: " + L.T("to potok, gniazdo albo urządzenie - pominięto"));
                    }
                    else if (child is DirectoryInfo sub)
                    {
                        if (!sub.Name.Equals(TreeCopy.DeletedStaging, StringComparison.OrdinalIgnoreCase)) Walk(sub, childName, parent, childRelative);
                    }
                    else content.Files.Add((child.FullName, childName));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"{childName}: {ex.Message}");
                }
            }
        }

        foreach (var s in Named(sources, warnings))
        {
            var parent = Path.GetDirectoryName(s.Path) ?? "";
            if (WinNames.Misread(s.Path)) warnings.Add(WinNames.Refusal(s.Path));
            else if (keepLinks && FsEntry.LinkTarget(s.Path) is { } target && IsSymlink(s.Path, File.GetAttributes(s.Path)))
            {
                // Wskazane wprost: też samo dowiązanie, nigdy to, na co wskazuje (także gdy nigdzie nie prowadzi).
                content.Sources.Add(s with { IsDirectory = false });
                content.LinkEntries.Add((s.Path, s.Name, StoredTarget(target)));
            }
            else if (s.IsDirectory)
            {
                content.Sources.Add(s);
                // Folder wskazany wprost (także przez dowiązanie) pakuje się z zawartością.
                Walk(new DirectoryInfo(s.Path), s.Name, parent, Path.GetFileName(s.Path));
            }
            else if (UnixNative.Supported && UnixNative.Stat(s.Path, follow: true, out var st) && st.IsSpecial)
                warnings.Add(FileCopy.SpecialFileText(s.Path));
            else if (!File.Exists(s.Path) || LeadsNowhere(s.Path))
                warnings.Add(L.T($"{Path.GetFileName(s.Path)}: dowiązanie nigdzie nie prowadzi"));
            else
            {
                content.Sources.Add(s);
                content.Files.Add((s.Path, s.Name));
            }
        }
        if (content.Sources.Count == 0)
            throw new IOException(warnings.Count > 0 ? string.Join("\n", warnings) : L.T("Nie ma czego spakować."));
        return content;
    }

    /// <summary>
    /// Nowe archiwum z plików i folderów (każdy pod swoją nazwą, foldery z zawartością). zip i tar.gz zapisuje program
    /// (UTF-8 w nazwach, prawa plików), 7z i wszystko z hasłem - zainstalowany 7-Zip. Przerwanie albo błąd: niedokończony plik usuwany.
    /// Potoki i pliki czekające na usunięcie (<c>.e3000-kosz</c>) nie trafiają do archiwum. Dowiązania: domyślnie
    /// pomijane; z <paramref name="keepLinks"/> zapisywane jako dowiązania (nigdy treść celu), o ile format to umie.
    /// Zwraca to, o czym użytkownik powinien wiedzieć (np. nieczytelny folder) - pusta lista, gdy spakowano wszystko.
    /// Do <paramref name="unrestorable"/> trafiają zapisane dowiązania, których program nie wypakuje.
    /// </summary>
    /// <param name="checkpoint">Wołane co kawałek danych (<see cref="QueuedOperation.Checkpoint"/>). 7-Zip go nie zna.</param>
    public static async Task<IReadOnlyList<string>> PackAsync(IReadOnlyList<string> sources, string dest, PackFormat format,
        IProgress<SyncProgress>? progress, CancellationToken ct,
        bool keepLinks = false, List<string>? unrestorable = null, Action? checkpoint = null, PackLevel level = PackLevel.Normal, string? password = null)
    {
        if (string.IsNullOrEmpty(password)) password = null;
        else if ((PackPassword.Unavailable(format) ?? PackPassword.Problem(format, password, password)) is { } problem) throw new IOException(problem);
        if (File.Exists(dest)) throw new IOException(L.T($"Plik {Path.GetFileName(dest)} już istnieje."));
        var warnings = new List<string>();
        keepLinks = keepLinks && CanStoreLinks(format);
        var content = await Task.Run(() => ListForPack(sources, warnings, ct, keepLinks), ct).ConfigureAwait(false);
        unrestorable?.AddRange(content.LinkEntries.Where(l => !LinkStaysInArchive(l.Name, l.Target)).Select(l => $"{l.Name} → {l.Target}"));
        var files = content.Files;
        long total = files.Sum(f => new FileInfo(f.Full).Length), done = 0;
        int packed = 0;

        if (Uses7Zip(format, password != null))
        {
            var name = Path.GetFileName(dest);
            // 7-Zip podaje sam procent całości.
            void Percent(double part) => progress?.Report(new SyncProgress((long)(total * part), total, 0, 0, name));
            await Task.Run(() => SevenZip.Pack(content.Sources, content.Excluded, dest, warnings, ct, keepLinks, Percent, zip: format == PackFormat.Zip, level, password), ct).ConfigureAwait(false);
            progress?.Report(new SyncProgress(total, total, files.Count, files.Count, ""));
        }
        else
        {
            try
            {
                await Task.Run(() =>
                {
                    ProgressStream Counting(Stream source, string full)
                    {
                        packed++;
                        return new(source, n =>
                        {
                            done += n;
                            progress?.Report(new SyncProgress(done, Math.Max(done, total), packed, files.Count, full, dest));
                            checkpoint?.Invoke();
                            ct.ThrowIfCancellationRequested();
                        });
                    }
                    using var fs = new FileStream(dest, FileMode.CreateNew, FileAccess.Write);
                    // Własne zapisujące z .NET: SharpCompress ucinał z nazwy wszystko do „:” („10:30.txt” → „30.txt”,
                    // także razem z folderami, więc pliki się nadpisywały) i zamieniał „\” na folder.
                    var zlib = PackCompression.ToZlib(level);
                    if (format == PackFormat.Zip) WriteZip(fs, files, content.Dirs, content.LinkEntries, zlib, Counting, ct);
                    else WriteTarGz(fs, files, content.Dirs, content.LinkEntries, zlib, Counting, ct);
                }, ct).ConfigureAwait(false);
            }
            catch
            {
                try { File.Delete(dest); } catch { }
                throw;
            }
        }
        if (content.Links > 0) warnings.Add(L.T($"Pominięto skróty do innych plików ({content.Links}). Żeby je dodać, zaznacz „Dodaj też skróty” w oknie „Spakuj”."));
        return warnings;
    }

    /// <param name="dirs">Wszystkie foldery (także puste): własny wpis niesie ich prawa.</param>
    static void WriteZip(Stream output, List<(string Full, string Name)> files, List<(string Full, string Name)> dirs,
        List<(string Full, string Name, string Target)> links, System.IO.Compression.CompressionLevel level, Func<Stream, string, ProgressStream> counting, CancellationToken ct)
    {
        bool unix = !OperatingSystem.IsWindows();
        var zip = new PackZip(output);
        // Foldery przed plikami: „unzip” nie zmienia praw folderu, który już istnieje.
        foreach (var (full, name) in dirs)
            zip.Add(name + "/", FileDate.Local(full), unix ? unchecked(((0x4000 | (int)PackMode(full)) << 16) | 0x10) : 0x10, unix, null, level);
        foreach (var (full, name) in files)
        {
            ct.ThrowIfCancellationRequested();
            using var source = File.OpenRead(full);
            // Zwykły plik z prawami Uniksa (skrypt zostaje wykonywalny, prywatny plik prywatny).
            zip.Add(name, FileDate.Local(full), unix ? unchecked((0x8000 | (int)PackMode(full)) << 16) : 0, unix, counting(source, full), PackCompression.LevelFor(source, level));
        }
        // Dowiązania jak w Info-ZIP: typ w prawach Uniksa (S_IFLNK), treścią jest cel. Na końcu, po plikach.
        foreach (var (full, name, linkTarget) in links)
            zip.Add(name, FileDate.Local(full), unchecked((int)0xA1FF0000), true, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(linkTarget)), System.IO.Compression.CompressionLevel.NoCompression);
        zip.Finish();
    }

    static void WriteTarGz(Stream output, List<(string Full, string Name)> files, List<(string Full, string Name)> dirs,
        List<(string Full, string Name, string Target)> links, System.IO.Compression.CompressionLevel level, Func<Stream, string, ProgressStream> counting, CancellationToken ct)
    {
        static DateTimeOffset TarTime(DateTime utc) => utc < DateTime.UnixEpoch ? DateTimeOffset.UnixEpoch : new DateTimeOffset(utc, TimeSpan.Zero);
        using var gz = new PackGzip(output);
        gz.Use(level);
        using var tar = new System.Formats.Tar.TarWriter(gz, System.Formats.Tar.TarEntryFormat.Pax);
        foreach (var (full, name) in dirs)
        {
            var entry = TarEntryFor(System.Formats.Tar.TarEntryType.Directory, name + "/");
            entry.ModificationTime = TarTime(FileDate.Utc(full));
            entry.Mode = OperatingSystem.IsWindows() ? (UnixFileMode)0x1ED : PackMode(full); // 0755
            tar.WriteEntry(entry);
        }
        foreach (var (full, name) in files)
        {
            ct.ThrowIfCancellationRequested();
            using var source = File.OpenRead(full);
            gz.Use(PackCompression.LevelFor(source, level));
            var entry = TarEntryFor(System.Formats.Tar.TarEntryType.RegularFile, name);
            entry.ModificationTime = TarTime(FileDate.Utc(full));
            var data = counting(source, full);
            entry.DataStream = data;
            entry.Mode = PackMode(full);
            tar.WriteEntry(entry);
            // Rozmiar w tar jest przed treścią: plik skrócony w trakcie zepsułby resztę archiwum.
            if (data.Position < data.Length) throw new IOException(L.T($"Plik {Path.GetFileName(full)} zmienił się w trakcie pakowania."));
        }
        foreach (var (full, name, target) in links)
        {
            var entry = TarEntryFor(System.Formats.Tar.TarEntryType.SymbolicLink, name, target);
            entry.ModificationTime = TarTime(FileDate.Utc(full));
            entry.LinkName = target;
            entry.Mode = (UnixFileMode)0x1FF;
            tar.WriteEntry(entry);
        }

        // Nowa linia w nazwie psuje nagłówek pax (.NET sam go potem nie przeczyta) - wtedy zapis GNU.
        static System.Formats.Tar.TarEntry TarEntryFor(System.Formats.Tar.TarEntryType type, string name, string link = "") => name.Contains('\n') || link.Contains('\n')
            ? new System.Formats.Tar.GnuTarEntry(type, name)
            : new System.Formats.Tar.PaxTarEntry(type, name);
    }

    /// <summary>Prawa pliku do zapisania w archiwum (bez setuid / setgid / sticky); na Windows zwykłe 0644.</summary>
    static UnixFileMode PackMode(string file) =>
        OperatingSystem.IsWindows() ? (UnixFileMode)0x1A4 : File.GetUnixFileMode(file) & (UnixFileMode)0x1FF;

    /// <summary>
    /// Strumień tylko do odczytu, który zgłasza przeczytane bajty (postęp pakowania). Długość ustalona na początku:
    /// plik dopisywany w trakcie (dziennik) nie wychodzi poza rozmiar zapisany w nagłówku tar.
    /// </summary>
    sealed class ProgressStream(Stream inner, Action<int> onRead) : Stream
    {
        readonly long _length = inner.Length;
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek; // tar bierze rozmiar wpisu z Length - Position
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            count = (int)Math.Min(count, Math.Max(0, _length - inner.Position));
            int n = inner.Read(buffer, offset, count);
            if (n > 0) onRead(n);
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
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
    public static void Refresh() => (_searched, _modern) = (false, null);

    static bool? _modern;

    /// <summary>Oficjalny 7-Zip (21 i nowszy), nie p7zip 16/17.</summary>
    static bool Modern => _modern ??= System.Text.RegularExpressions.Regex.Match(Run([], null, CancellationToken.None).Out,
        @"7-Zip(?: \([a-z]\))?(?: \[\d+\])? (\d+)\.") is { Success: true } m && int.Parse(m.Groups[1].Value) >= 21;

    /// <summary>
    /// Czy zapisze dowiązania jako dowiązania (<c>-snl</c>; na Windows jako dane punktu ponownej analizy, które
    /// <see cref="Archives.ReparseTarget"/> czyta przy wypakowaniu). p7zip 16 nie: dowiązanie do folderu wskazane wprost
    /// pakuje z zawartością celu, a ta opcja obiecuje, że treść celu nigdy nie trafi do archiwum.
    /// </summary>
    public static bool StoresLinks => Available && Modern;

    /// <summary>
    /// Czy zapytany o hasło 7-Zip czyta je ze standardowego wejścia: oficjalny (21+) tak, na obu systemach i w kodowaniu
    /// z <c>-scc</c>. p7zip 16/17 pyta przez terminal (uruchomiony z niego - czekałby bez końca).
    /// </summary>
    static bool PromptReadsInput => Modern;

    /// <summary>Hasło przy pakowaniu tylko tą drogą: z argumentu odczytałby je każdy program na tym koncie.</summary>
    public static bool CanEncrypt => Available && PromptReadsInput;

    static IEnumerable<string> PathDirs() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

    /// <param name="percent">Procent całości z wyjścia 7-Zipa (potrzebuje <c>-bsp1</c> w argumentach), od 0 do 1.</param>
    static (int Code, string Out, string Err) Run(IEnumerable<string> args, string? workDir, CancellationToken ct, string? input = null,
        Action<double>? percent = null)
    {
        var psi = new ProcessStartInfo(Exe ?? throw new InvalidOperationException(L.T("7-Zip nie jest zainstalowany.")))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
        };
        if (workDir != null) psi.WorkingDirectory = workDir;
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        try
        {
            if (input != null) p.StandardInput.Write(input + "\n");
            p.StandardInput.Close(); // pytanie o hasło ponad to = koniec wejścia, nie zawieszenie
        }
        catch (IOException) { } // 7-Zip skończył, zanim zapytał
        var outTask = percent == null ? p.StandardOutput.ReadToEndAsync() : FollowAsync(p.StandardOutput, percent);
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

    /// <summary>Czyta wyjście do końca. Postęp to „ 12% 3 + nazwa” nadpisywane w miejscu znakami cofania albo powrotu karetki.</summary>
    static async Task<string> FollowAsync(StreamReader output, Action<double> percent)
    {
        var all = new System.Text.StringBuilder();
        var buffer = new char[4096];
        int n, last = -1;
        while ((n = await output.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (all.Length < 1 << 20) all.Append(buffer, 0, n);
            var found = PercentIn(new string(buffer, 0, n));
            if (found == null || found == last) continue;
            last = found.Value;
            percent(Math.Min(last, 100) / 100.0);
        }
        return all.ToString();
    }

    /// <summary>Ostatni procent postępu w kawałku wyjścia 7-Zipa. Procent w nazwie pliku („100% bawełny”) nim nie jest.</summary>
    internal static int? PercentIn(string output) =>
        System.Text.RegularExpressions.Regex.Matches(output, @"(?:^|[\r\n\b])\s*(\d{1,3})%") is { Count: > 0 } m ? int.Parse(m[^1].Groups[1].Value) : null;

    /// <summary>
    /// Uruchomienie z hasłem: na standardowe wejście (w argumencie widać je na liście procesów), a gdy się nie da -
    /// <c>-p…</c>. Bez hasła puste <c>-p</c>: 7-Zip nie pyta.
    /// </summary>
    static (int Code, string Out, string Err) RunWithPassword(List<string> args, int at, string? pw, CancellationToken ct, Action<double>? percent = null)
    {
        bool input = !string.IsNullOrEmpty(pw) && pw.IndexOfAny(['\n', '\r']) < 0 && PromptReadsInput;
        if (!input) args.Insert(at, "-p" + (pw ?? ""));
        return Run(args, null, ct, input ? pw : null, percent);
    }

    static Exception Error(string archive, string? pw, (int Code, string Out, string Err) r)
    {
        var text = r.Err + r.Out;
        if (text.Contains("Wrong password", StringComparison.OrdinalIgnoreCase) || text.Contains("Can not open encrypted", StringComparison.OrdinalIgnoreCase))
            return new ArchivePasswordException(archive, pw != null);
        var line = r.Err.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? L.T($"7-Zip zgłosił błąd i nie podał przyczyny (kod {r.Code})");
        return new IOException(line);
    }

    /// <summary>Lista wpisów (<c>7z l -slt</c>).</summary>
    internal static (List<(string Key, bool Dir, long Size, DateTime Modified)> Entries, bool Encrypted) List(string archive, string? pw)
    {
        var r = RunWithPassword(["l", "-slt", "-sccUTF-8", "--", archive], 3, pw, CancellationToken.None);
        if (r.Code != 0) throw Error(archive, pw, r);
        var result = new List<(string, bool, long, DateTime)>();
        // Bloki „Path = …” po linii „----------”; pierwszy blok (przed nią) opisuje samo archiwum.
        var body = r.Out;
        int start = body.IndexOf("\n----------", StringComparison.Ordinal);
        bool encrypted = false;
        if (start < 0) return (result, encrypted);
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
                    case "Encrypted": encrypted |= v == "+"; break;
                }
            }
            if (path != null) result.Add((path, dir, size, modified));
        }
        return (result, encrypted);
    }

    /// <summary>
    /// Prawa Uniksa wpisów z listy 7-Zipa („Attributes = D drwx------”) w górnych 16 bitach, jak w zip.
    /// Archiwum z Windows albo błąd listy - nic (zostają domyślne).
    /// </summary>
    internal static Dictionary<string, int> UnixModes(string archive, string? pw, CancellationToken ct)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        var r = RunWithPassword(["l", "-slt", "-sccUTF-8", "--", archive], 3, pw, ct);
        int start = r.Code != 0 ? -1 : r.Out.IndexOf("\n----------", StringComparison.Ordinal);
        if (start < 0) return result;
        string? path = null;
        foreach (var line in r.Out[start..].Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (text.StartsWith("Path = ", StringComparison.Ordinal)) path = text[7..];
            else if (path != null && text.StartsWith("Attributes = ", StringComparison.Ordinal)
                     && text[13..].Split(' ')[^1] is { Length: 10 } flags && flags[0] is '-' or 'd')
            {
                int mode = 0;
                for (int i = 1; i < 10; i++) mode = mode << 1 | (flags[i] is '-' or 'S' or 'T' ? 0 : 1);
                if (mode != 0) result[Archives.Clean(path)] = mode << 16;
            }
        }
        return result;
    }

    /// <summary>
    /// Wypakowanie wybranych wpisów: 7-Zip wypakowuje z pełnymi ścieżkami do folderu tymczasowego obok celu,
    /// potem pliki trafiają tam, gdzie wskazuje <paramref name="destination"/> (jak przy SharpCompress).
    /// </summary>
    internal static void Extract(string archive, string? pw, List<string> keys, string target,
        Func<string, string?> destination, CancellationToken ct, List<(string Dest, string Target)>? links = null, Action<double>? percent = null)
    {
        var temp = Path.Combine(target, ".e3k-7z-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            // -spd: nazwy dosłownie („*” i „?” nie są wzorcem). Sam klucz folderu obejmuje jego zawartość.
            var args = new List<string> { "x", "-y", "-spd", "-sccUTF-8", "-bsp1", "-o" + temp, "--", archive };
            if (!keys.Contains("")) args.AddRange(keys);
            var r = RunWithPassword(args, 4, pw, ct, percent);
            if (r.Code > 1) throw Error(archive, pw, r);
            foreach (var file in FilesAndLinks(temp))
            {
                var key = Archives.Clean(Path.GetRelativePath(temp, file));
                if (destination(key) is not { } dest) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                // Dowiązania (także na Windows) idą przez te same sprawdzenia co z innych formatów.
                if (links != null && FsEntry.LinkTarget(file) is { } linkTarget) links.Add((dest, linkTarget));
                else FileCopy.MoveOver(file, dest);
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    /// <summary>
    /// Pliki i dowiązania z folderu. W dowiązania do folderów nie wchodzimy: to, co za nimi, nie jest z archiwum
    /// (przeniesienie zabierałoby pliki użytkownika z miejsca, na które wskazują).
    /// </summary>
    static IEnumerable<string> FilesAndLinks(string folder)
    {
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        foreach (var e in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            if (e is DirectoryInfo && e.LinkTarget == null)
                foreach (var f in FilesAndLinks(e.FullName)) yield return f;
            else yield return e.FullName;
        }
    }

    /// <summary>
    /// Nowe archiwum 7z (albo zip, gdy ma mieć hasło), elementy pod nazwami z <paramref name="sources"/> (praca w folderze
    /// nadrzędnym). 7-Zip nie umie dodać pliku pod inną nazwą, więc element z dopiskiem „(2)” jest dodawany pod
    /// swoją i od razu przemianowany - zanim dojdzie właściciel tej nazwy, który inaczej by go zastąpił.
    /// </summary>
    internal static void Pack(IReadOnlyList<Archives.PackSource> sources, IReadOnlyList<(string Parent, string Relative)> excluded,
        string dest, List<string> warnings, CancellationToken ct, bool keepLinks = false, Action<double>? percent = null,
        bool zip = false, PackLevel level = PackLevel.Normal, string? password = null)
    {
        if (password != null && !CanEncrypt) throw new InvalidOperationException(PackPassword.TooOldText);
        // Pyta raz przy otwieraniu tego, co już zapisał, i raz przy zapisie, a nadmiar nie przeszkadza.
        var input = password == null ? null : string.Join('\n', Enumerable.Repeat(password, 3));
        int parts = sources.Where(s => s.Name != Path.GetFileName(s.Path)).Count()
            + sources.Where(s => s.Name == Path.GetFileName(s.Path)).GroupBy(ParentOf, PathUtil.Comparer).Count(), part = 0;
        var listFile = Path.Combine(Path.GetTempPath(), "e3k-7z-" + Guid.NewGuid().ToString("N")[..12] + ".txt");
        void Add(string parent, IReadOnlyList<string> names)
        {
            // -spd: nazwy dosłownie (gwiazdka w nazwie pliku to nie wzorzec).
            var args = new List<string> { "a", zip ? "-tzip" : "-t7z", "-y", "-sccUTF-8", "-scsUTF-8", "-spd", "-bsp1", "-xr!" + TreeCopy.DeletedStaging, Effort(level) };
            if (zip) args.Add("-mcu=on"); // nazwy w UTF-8
            // Samo „-p”: 7-Zip pyta i czyta hasło ze standardowego wejścia. Oba formaty dostają AES-256, a 7z ukrywa też nazwy.
            if (password != null) args.AddRange(["-p", zip ? "-mem=AES256" : "-mhe=on"]);
            if (keepLinks) args.Add("-snl"); // dowiązanie jako dowiązanie; te spoza „skip” nie są rozwijane
            var skip = excluded.Where(e => PathUtil.SamePath(e.Parent, parent)).Select(e => e.Relative).ToList();
            // Plik z listą 7-Zip czyta po swojemu (obcina spacje i cudzysłowy, łamie na nowej linii): wyjątek by nie
            // zadziałał i 7-Zip poszedłby za dowiązaniem - na zewnątrz folderu albo w kółko bez końca.
            static bool Plain(string name) => name.IndexOfAny(['\n', '\r', '"']) < 0 && name.Trim() == name;
            args.AddRange(skip.Where(n => !Plain(n)).Select(n => "-x!" + n));
            if (skip.Any(Plain))
            {
                File.WriteAllLines(listFile, skip.Where(Plain));
                args.Add("-x@" + listFile);
            }
            args.AddRange([dest, "--"]);
            args.AddRange(names);
            int before = part++;
            var r = Run(args, parent, ct, input, p => percent?.Invoke((before + p) / parts));
            if (r.Code > 1) throw Error(dest, null, r);
            if (r.Code == 1) warnings.AddRange(Warnings(r.Err));
        }
        static string ParentOf(Archives.PackSource s) => Path.GetDirectoryName(s.Path) ?? "";
        static string Effort(PackLevel level) => level switch { PackLevel.Fast => "-mx=1", PackLevel.Small => "-mx=9", _ => "-mx=5" };

        try
        {
            foreach (var s in sources.Where(s => s.Name != Path.GetFileName(s.Path)))
            {
                Add(ParentOf(s), [Path.GetFileName(s.Path)]);
                var r = Run(["rn", "-spd", "-y", "-sccUTF-8", "--", dest, Path.GetFileName(s.Path), s.Name], null, ct, input);
                if (r.Code != 0) throw Error(dest, null, r);
            }
            foreach (var g in sources.Where(s => s.Name == Path.GetFileName(s.Path)).GroupBy(ParentOf, PathUtil.Comparer))
                Add(g.Key, g.Select(s => s.Name).ToList());
        }
        catch
        {
            try { File.Delete(dest); } catch { }
            throw;
        }
        finally
        {
            try { File.Delete(listFile); } catch { }
        }
    }

    /// <summary>Ostrzeżenia 7-Zip (kod 1): para linii „WARNING: powód” i ścieżka.</summary>
    static List<string> Warnings(string stderr)
    {
        const string mark = "WARNING:";
        var lines = stderr.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var result = new List<string>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith(mark, StringComparison.Ordinal)) result.Add(lines[i]);
            else if (i + 1 < lines.Count && !lines[i + 1].StartsWith(mark, StringComparison.Ordinal))
                result.Add($"{lines[i + 1]}: {lines[i++][mark.Length..].Trim()}");
            else result.Add(lines[i][mark.Length..].Trim());
        }
        if (result.Count == 0) result.Add(L.T("7-Zip zgłosił ostrzeżenia - archiwum może być niepełne"));
        return result;
    }
}
