using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Wiersz listy sum: nazwa względem folderu listy (z „/”) i suma szesnastkowo.</summary>
public sealed record ChecksumEntry(string Name, string Hash);

public enum ChecksumState
{
    Different,
    Error,
    Missing,
    /// <summary>Plik w folderze, którego lista nie wymienia.</summary>
    Unlisted,
    Ok,
}

/// <summary>Wynik dla jednego pliku.</summary>
public sealed record ChecksumRow(string Name, string FullPath, ChecksumState State, long Size, string? Problem = null)
{
    public string NameText => PathUtil.Printable(Name);
    public string SizeText => State == ChecksumState.Missing ? "" : Fmt.Size(Size);
    public string StateText => State switch
    {
        ChecksumState.Ok => L.T("zgodny"),
        ChecksumState.Different => L.T("zmieniony"),
        ChecksumState.Missing => L.T("brak pliku"),
        ChecksumState.Unlisted => L.T("poza listą"),
        _ => L.T("błąd odczytu"),
    };
    /// <summary>Kolejność w oknie: najpierw to, co wymaga uwagi.</summary>
    public int Order => (int)State;
}

public sealed record ChecksumProgress(long BytesDone, long BytesTotal, int Files, int FilesTotal, string Current);

/// <summary>Zapisana lista i pliki, których nie udało się do niej policzyć.</summary>
public sealed record ChecksumsCreated(string ListPath, int Files, long Bytes, IReadOnlyList<string> Errors);

/// <summary>
/// Listy sum kontrolnych (<c>SHA256SUMS</c>, <c>plik.iso.sha256</c>): sprawdzanie folderu i tworzenie nowej listy
/// w formacie <c>sha256sum</c>. Czyta też zapis BSD (<c>SHA256 (plik) = …</c>), sumy MD5, SHA-1, SHA-384 i SHA-512 oraz
/// listy podpisane PGP (samego podpisu nie sprawdza).
/// </summary>
public static partial class Checksums
{
    /// <summary>Domyślna nazwa listy całego folderu.</summary>
    public const string FolderListName = "SHA256SUMS";
    const long MaxListSize = 256L * 1024 * 1024; // ok. 2 mln plików

    static readonly string[] Extensions =
        [".sha256", ".sha256sum", ".sha512", ".sha512sum", ".sha384", ".sha384sum", ".sha1", ".sha1sum", ".md5", ".md5sum"];

    [GeneratedRegex(@"^(md5|sha1|sha256|sha384|sha512|check)sums?( \(\d+\))?(\.txt|\.asc)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListName();

    // sha256sum: „suma  nazwa” albo „suma *nazwa”; ukośnik na początku wiersza = w nazwie są znaki zapisane jako \n, \r, \\.
    [GeneratedRegex(@"^(\\?)([0-9a-fA-F]+) [ *](.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Gnu();

    [GeneratedRegex(@"^(\\?)([0-9a-fA-F]+)[ \t]+\*?(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Loose();

    [GeneratedRegex(@"^(\\?)(?:MD5|SHA1|SHA256|SHA384|SHA512) ?\((.+)\) ?= ?([0-9a-fA-F]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Bsd();

    /// <summary>Czy nazwa wygląda na listę sum. O treści mówi dopiero <see cref="Load"/>.</summary>
    public static bool IsList(string name) =>
        Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) || ListName().IsMatch(Path.GetFileName(name));

    /// <summary>Lista z pliku. Pusta, gdy to nie jest lista sum (np. inny plik o takiej nazwie).</summary>
    public static List<ChecksumEntry> Load(string listPath)
    {
        if (PathUtil.IsSpecialFile(listPath)) throw new IOException(FileCopy.SpecialFileText(listPath));
        if (new FileInfo(listPath).Length > MaxListSize) return [];
        return Parse(File.ReadLines(listPath), Path.GetFileName(listPath));
    }

    public static List<ChecksumEntry> Parse(IEnumerable<string> lines, string listName)
    {
        var result = new List<ChecksumEntry>();
        string? alone = null;
        bool signature = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("-----", StringComparison.Ordinal))
            {
                signature = line.StartsWith("-----BEGIN PGP SIGNATURE", StringComparison.Ordinal);
                continue;
            }
            if (signature || line.Length == 0 || line[0] == '#') continue;
            string escape, hash, name;
            if (Gnu().Match(line) is { Success: true } g && Algorithm(g.Groups[2].Value) != null) (escape, hash, name) = (g.Groups[1].Value, g.Groups[2].Value, g.Groups[3].Value);
            else if (Bsd().Match(line) is { Success: true } b) (escape, hash, name) = (b.Groups[1].Value, b.Groups[3].Value, b.Groups[2].Value);
            else if (Loose().Match(line) is { Success: true } l) (escape, hash, name) = (l.Groups[1].Value, l.Groups[2].Value, l.Groups[3].Value);
            else
            {
                // Sama suma, bez nazwy: dotyczy pliku o nazwie listy bez rozszerzenia.
                var only = line.Trim();
                if (only.Length > 0 && only.All(char.IsAsciiHexDigit) && Algorithm(only) != null) alone ??= only;
                continue;
            }
            if (Algorithm(hash) == null) continue;
            if (escape.Length > 0) name = Unescape(name);
            if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
            result.Add(new ChecksumEntry(name, hash.ToLowerInvariant()));
        }
        if (result.Count == 0 && alone != null && Path.GetFileNameWithoutExtension(listName) is { Length: > 0 } single && single != listName)
            result.Add(new ChecksumEntry(single, alone.ToLowerInvariant()));
        return result;
    }

    /// <summary>Algorytm po długości sumy, jak robi to większość programów.</summary>
    static HashAlgorithmName? Algorithm(string hash) => hash.Length switch
    {
        32 => HashAlgorithmName.MD5,
        40 => HashAlgorithmName.SHA1,
        64 => HashAlgorithmName.SHA256,
        96 => HashAlgorithmName.SHA384,
        128 => HashAlgorithmName.SHA512,
        _ => null,
    };

    static string Unescape(string name)
    {
        var sb = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] != '\\' || i + 1 == name.Length) sb.Append(name[i]);
            else sb.Append(name[++i] switch { 'n' => '\n', 'r' => '\r', var c => c });
        }
        return sb.ToString();
    }

    /// <summary>Wiersz jak z <c>sha256sum</c>.</summary>
    public static string Line(string name, string hash)
    {
        if (name.IndexOfAny(['\\', '\n', '\r']) < 0) return $"{hash}  {name}";
        return $"\\{hash}  {name.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r")}";
    }

    // ------------------------------------------------------------------ sprawdzanie

    /// <summary>
    /// Sprawdza pliki z listy i wymienia te z jej folderu, których na niej nie ma. Plik zmieniony, nieczytelny albo brakujący
    /// nie przerywa sprawdzania.
    /// </summary>
    public static List<ChecksumRow> Verify(string listPath, IReadOnlyList<ChecksumEntry> entries, IProgress<ChecksumProgress>? progress, CancellationToken ct)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(listPath))!;
        var files = entries.Select(e => (Entry: e, Info: new FileInfo(Locate(folder, e.Name)))).ToList();
        long total = files.Sum(f => Length(f.Info)), before = 0;
        var rows = new List<ChecksumRow>(files.Count);
        var listed = new HashSet<string>(PathUtil.Comparer) { Path.GetFullPath(listPath) };
        foreach (var (entry, info) in files)
        {
            ct.ThrowIfCancellationRequested();
            listed.Add(info.FullName);
            progress?.Report(new ChecksumProgress(before, total, rows.Count, files.Count, entry.Name));
            if (!info.Exists)
            {
                rows.Add(new ChecksumRow(entry.Name, info.FullName, ChecksumState.Missing, 0));
                continue;
            }
            long size = Length(info);
            try
            {
                var actual = Hash(info.FullName, Algorithm(entry.Hash)!.Value,
                    n => progress?.Report(new ChecksumProgress(before + n, total, rows.Count, files.Count, entry.Name)), ct);
                rows.Add(new ChecksumRow(entry.Name, info.FullName, actual == entry.Hash ? ChecksumState.Ok : ChecksumState.Different, size));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                rows.Add(new ChecksumRow(entry.Name, info.FullName, ChecksumState.Error, size, ex.Message));
            }
            before += size;
        }
        foreach (var info in Files(folder, _ => { }, ct))
            if (!listed.Contains(info.FullName) && !IsList(info.Name))
                rows.Add(new ChecksumRow(Relative(folder, info.FullName), info.FullName, ChecksumState.Unlisted, Length(info)));
        progress?.Report(new ChecksumProgress(total, total, files.Count, files.Count, ""));
        return rows;

        static long Length(FileInfo f)
        {
            try { return f.Exists ? f.Length : 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
        }
    }

    /// <summary>Lista z Windows bywa z „\” zamiast „/”.</summary>
    static string Locate(string folder, string name)
    {
        var path = Path.GetFullPath(Path.Combine(folder, name));
        if (Path.DirectorySeparatorChar == '/' && name.Contains('\\') && !File.Exists(path)
            && Path.GetFullPath(Path.Combine(folder, name.Replace('\\', '/'))) is var other && File.Exists(other)) return other;
        return path;
    }

    /// <summary>Podsumowanie: „412 zgodnych, 1 zmieniony, 2 brakujące”.</summary>
    public static string Summary(IReadOnlyCollection<ChecksumRow> rows)
    {
        int Count(ChecksumState s) => rows.Count(r => r.State == s);
        int ok = Count(ChecksumState.Ok);
        if (Count(ChecksumState.Different) + Count(ChecksumState.Missing) + Count(ChecksumState.Error) == 0) return L.T($"Wszystko się zgadza: {ok:N0} {L.Pl(ok, "plik", "pliki", "plików")}.");
        return L.T("Nie wszystko się zgadza."); // ile czego, mówią przyciski nad listą
    }

    /// <summary>Co zrobić z kłopotami z listy; null, gdy wszystko się zgadza.</summary>
    public static string? Advice(IReadOnlyCollection<ChecksumRow> rows)
    {
        if (rows.Any(r => r.State == ChecksumState.Different)) return L.T("Zmieniony plik ma inną treść niż przy tworzeniu listy: może być uszkodzony. Pobierz go albo skopiuj jeszcze raz.");
        if (rows.Any(r => r.State == ChecksumState.Error)) return L.T("Dlaczego pliku nie da się odczytać, mówi dymek przy nim.");
        return rows.Any(r => r.State == ChecksumState.Missing) ? L.T("Brakujących plików nie ma tam, gdzie wskazuje lista: sprawdź, czy lista leży w tym samym folderze co one.") : null;
    }

    // ------------------------------------------------------------------ tworzenie

    /// <summary>
    /// Gdzie zapisać listę: jeden plik - „plik.sha256” obok, jeden folder - w nim, kilka elementów - w ich folderze.
    /// Istniejącej listy nie zastępuje, tylko dodaje numer.
    /// </summary>
    public static string ListPathFor(IReadOnlyList<string> selected)
    {
        var only = selected.Count == 1 ? selected[0] : null;
        var path = only != null && Directory.Exists(only) ? Path.Combine(only, FolderListName)
            : only != null ? only + ".sha256"
            : Path.Combine(Path.GetDirectoryName(selected[0])!, FolderListName);
        return FsEntry.Exists(path) ? PathUtil.UniqueName(path, false) : path;
    }

    /// <summary>
    /// Liczy SHA-256 zaznaczonych plików i całej zawartości folderów i zapisuje listę. Przerwanie nie zostawia pliku.
    /// Dowiązania są pomijane: ich treść leży gdzie indziej.
    /// </summary>
    public static ChecksumsCreated Create(IReadOnlyList<string> selected, string listPath, IProgress<ChecksumProgress>? progress, CancellationToken ct)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(listPath))!;
        var errors = new List<string>();
        var files = new List<FileInfo>();
        foreach (var path in selected)
        {
            if (Directory.Exists(path)) files.AddRange(Files(path, errors.Add, ct));
            else files.Add(new FileInfo(path));
        }
        files = files.OrderBy(f => Relative(folder, f.FullName), StringComparer.Ordinal).ToList();
        long total = files.Sum(f => f.Exists ? f.Length : 0), before = 0;
        var lines = new List<string>(files.Count);
        int number = 0;
        foreach (var info in files)
        {
            ct.ThrowIfCancellationRequested();
            var name = Relative(folder, info.FullName);
            progress?.Report(new ChecksumProgress(before, total, number, files.Count, name));
            try
            {
                lines.Add(Line(name, Hash(info.FullName, HashAlgorithmName.SHA256,
                    n => progress?.Report(new ChecksumProgress(before + n, total, number, files.Count, name)), ct)));
                before += info.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{name}: {ex.Message}"); }
            number++;
        }
        if (lines.Count > 0)
        {
            var part = FileCopy.PartName(listPath);
            try
            {
                File.WriteAllLines(part, lines, new UTF8Encoding(false));
                PathUtil.Move(part, listPath); // nie zastąpi listy, która pojawiła się w trakcie
            }
            catch
            {
                try { File.Delete(part); } catch { }
                throw;
            }
        }
        return new ChecksumsCreated(listPath, lines.Count, before, errors);
    }

    // ------------------------------------------------------------------ wspólne

    static string Relative(string folder, string path) => Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>Zwykłe pliki w folderze i niżej. Bez dowiązań; nieczytelny folder trafia do <paramref name="problem"/>.</summary>
    static IEnumerable<FileInfo> Files(string folder, Action<string> problem, CancellationToken ct)
    {
        var waiting = new Stack<string>([folder]);
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        while (waiting.TryPop(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            List<FileSystemInfo> children;
            try { children = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem($"{dir}: {ex.Message}");
                continue;
            }
            foreach (var child in children)
            {
                if (child is DirectoryInfo) waiting.Push(child.FullName);
                else if (child is FileInfo file && !PathUtil.IsSpecialFile(file.FullName)) yield return file;
            }
        }
    }

    static string Hash(string path, HashAlgorithmName algorithm, Action<long> onBytes, CancellationToken ct)
    {
        if (PathUtil.IsSpecialFile(path)) throw new IOException(FileCopy.SpecialFileText(path));
        using var hash = IncrementalHash.CreateHash(algorithm);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            long total = 0;
            for (int n; (n = input.Read(buffer, 0, buffer.Length)) > 0;)
            {
                ct.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, n);
                onBytes(total += n);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
