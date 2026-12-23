using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Wersjonowanie zamiast kosza (jak FFS „Versioning”, styl „Time stamp [File]”): usuwany albo zastępowany plik
/// trafia do folderu wersji pod tą samą ścieżką względną, z datą i godziną w nazwie, np.
/// <c>Raporty\plan.xlsx 2026-12-17 153012.xlsx</c> - wszystkie wersje pliku leżą obok siebie. Usuwany folder:
/// każdy jego plik osobno. Folder wersji: wskazany w zadaniu albo <c>.explorer3000-wersje</c> w folderze pary
/// (skan go pomija). We wskazanym folderze (i w domyślnym, gdy korzysta z niego kilka zadań) każde zadanie ma
/// własny podfolder „nazwa ~e3k-id” (<see cref="JobFolderName"/>; po zmianie nazwy zadania zostaje ten sam, liczy
/// się id). Przy zadaniu z kilkoma parami wskazany folder ma w nim podfolder na parę (<see cref="PairFolderName"/>) -
/// ta sama ścieżka względna w dwóch parach to dwa różne pliki. Wersje zapisane wcześniej wprost w folderze wersji
/// albo w podfolderach par zostają na miejscu (przeglądarka i retencja nadal je obejmują).
/// Gdy „nazwa + data” nie mieści się w limicie nazw, wersje leżą w podfolderze (<see cref="VersionPlace"/>).
/// Wersje starsze niż <see cref="SyncJob.VersionKeepDays"/> dni są usuwane po synchronizacji.
/// </summary>
public static class SyncVersions
{
    public const string Name = ".explorer3000-wersje";
    const string StampFormat = "yyyy-MM-dd HHmmss";

    // „nazwa.ext 2026-12-17 153012.ext” albo „nazwa 2026-12-17 153012” (bez rozszerzenia)
    static readonly Regex Stamped = new(@" (\d{4}-\d{2}-\d{2} \d{6})(\.[^.]*)?$", RegexOptions.CultureInvariant);

    /// <summary>Foldery programu w korzeniu pary, których synchronizacja nie dotyka (kosz i wersje).</summary>
    public static bool IsServiceFolder(string name) =>
        name.Equals(SyncBin.Name, StringComparison.OrdinalIgnoreCase) || name.Equals(Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nazwa wersji: pełna nazwa pliku, data i godzina, rozszerzenie jeszcze raz (otwiera się tym samym programem).</summary>
    public static string VersionName(string fileName, DateTime stamp) =>
        $"{fileName} {stamp.ToString(StampFormat, CultureInfo.InvariantCulture)}{Suffix(fileName)}";

    /// <summary>
    /// Rozszerzenie powtarzane po dacie. Tak długie, że nie zmieściłoby się w nazwie dwa razy, jest pomijane
    /// (to już nie rozszerzenie).
    /// </summary>
    internal static string Suffix(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return Encoding.UTF8.GetByteCount(ext) > (NameLimit - StampLength) / 2 ? "" : ext;
    }

    /// <summary>Dopisek podfolderu z wersjami pliku o zbyt długiej nazwie.</summary>
    public const string LongMarker = "~e3k-dluga";
    const int NameLimit = 255, StampLength = 18; // spacja i „yyyy-MM-dd HHmmss”

    /// <summary>Limit nazwy liczy się w Windows w znakach UTF-16, w Linuksie w bajtach UTF-8.</summary>
    internal static int NameLength(string name) => OperatingSystem.IsWindows() ? name.Length : Encoding.UTF8.GetByteCount(name);

    /// <summary>
    /// Gdzie trafia wersja pliku: zwykle <c>("", "nazwa data.ext")</c>. Gdy tak nazwana się nie zmieści, początek nazwy
    /// idzie do podfolderu <c>początek~e3k-dluga</c>, a reszta do nazwy wersji - przeglądarka i retencja składają je z powrotem.
    /// </summary>
    public static (string Folder, string File) VersionPlace(string fileName, DateTime stamp)
    {
        var whole = VersionName(fileName, stamp);
        if (NameLength(whole) <= NameLimit) return ("", whole);
        int room = NameLimit - StampLength - NameLength(Suffix(fileName)); // na resztę nazwy
        int cut = 0;
        foreach (var rune in fileName.EnumerateRunes())
        {
            // Kawałek początku dla człowieka, potem tyle, żeby reszta się zmieściła; rozszerzenie zostaje w reszcie.
            if (cut >= 40 && NameLength(fileName[cut..]) <= room) break;
            if (cut + rune.Utf16SequenceLength > fileName.Length - Math.Max(1, Suffix(fileName).Length)) break;
            cut += rune.Utf16SequenceLength;
        }
        return (fileName[..cut] + LongMarker, VersionName(fileName[cut..], stamp));
    }

    /// <summary>Ścieżka oryginału z folderu wersji względem jego korzenia: <paramref name="name"/> to nazwa bez daty.</summary>
    internal static string Join(string dir, string name)
    {
        var folder = Path.GetFileName(dir);
        if (folder.Length > LongMarker.Length && folder.EndsWith(LongMarker, StringComparison.Ordinal))
        {
            var whole = folder[..^LongMarker.Length] + name;
            // Tylko gdy razem by się nie zmieściły: zwykły folder o takiej nazwie zostaje folderem.
            if (Encoding.UTF8.GetByteCount(VersionName(whole, default)) > NameLimit) return Path.Combine(Path.GetDirectoryName(dir) ?? "", whole);
        }
        return Path.Combine(dir, name);
    }

    /// <summary>Data wersji z nazwy pliku (null - to nie jest wersja).</summary>
    public static DateTime? StampOf(string fileName)
    {
        var m = Stamped.Match(fileName);
        if (!m.Success) return null;
        return DateTime.TryParseExact(m.Groups[1].Value, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
    }

    /// <summary>Folder wersji dla strony pary (folder z zadania albo <see cref="Name"/> w folderze pary).</summary>
    public static string FolderFor(SyncJob job, string sideRoot) =>
        string.IsNullOrWhiteSpace(job.VersioningFolder) ? Path.Combine(sideRoot, Name) : SyncSide.Normalize(job.VersioningFolder);

    /// <summary>
    /// Miejsce na wersje plików z danej strony pary: w folderze wersji (<see cref="FolderFor(SyncJob, string)"/>)
    /// podfolder zadania (<see cref="UsesJobFolder"/>), a we wskazanym folderze przy kilku parach jeszcze podfolder pary.
    /// <paramref name="jobs"/>: zadania z ustawień (null - nieznane).
    /// </summary>
    public static string FolderFor(SyncJob job, SyncPair pair, string sideRoot, IReadOnlyList<SyncJob>? jobs = null)
    {
        var folder = FolderFor(job, sideRoot);
        if (UsesJobFolder(job, folder, jobs)) folder = JobFolder(job, folder);
        return string.IsNullOrWhiteSpace(job.VersioningFolder) || job.Pairs.Count < 2 ? folder : Path.Combine(folder, PairFolderName(job, pair));
    }

    // ------------------------------------------------------------------ podfoldery zadań

    const string JobMarker = " ~e3k-";
    static readonly Regex JobSuffix = new(@" ~e3k-[0-9a-f]{12}$", RegexOptions.CultureInvariant);

    /// <summary>Plik w podfolderze zadania: jego zasady przechowywania i foldery, z których są wersje.</summary>
    internal const string RulesFile = ".e3k-zadanie.json";

    internal sealed record Rules(string Name, int KeepDays, bool Gfs, int Daily, int Weekly, int Monthly, string[] Sides);

    static string JobKey(string id) => Regex.IsMatch(id, "^[0-9a-f]{12}$", RegexOptions.CultureInvariant)
        ? id : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..12].ToLowerInvariant();

    /// <summary>Nazwa podfolderu zadania w folderze wersji: nazwa (dla człowieka) i stały identyfikator.</summary>
    public static string JobFolderName(SyncJob job)
    {
        var name = SafeName(job.Name ?? "", 60).Trim();
        if (name.Length == 0) name = "zadanie";
        if (name[0] == '.') name = "_" + name[1..]; // nie ukryty
        if (Regex.IsMatch(name, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)) name = "_" + name;
        return name + JobMarker + JobKey(job.Id);
    }

    static string SafeName(string text, int max)
    {
        var name = new string(text.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray());
        if (name.Length <= max) return name;
        return name[..(char.IsHighSurrogate(name[max - 1]) ? max - 1 : max)];
    }

    internal static bool IsJobFolder(string path) => JobSuffix.IsMatch(Path.GetFileName(path));

    /// <summary>Foldery bezpośrednio w folderze wersji (bez dowiązań); nieczytelny albo brakujący - pusta lista.</summary>
    internal static List<string> SubFolders(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            return new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = 0 })
                .Where(d => !IsLink(d)).Select(d => d.FullName).OrderBy(d => d, StringComparer.Ordinal).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Istniejące podfoldery zadania (rozpoznawane po id, nazwa mogła się zmienić).</summary>
    internal static List<string> JobFolders(SyncJob job, string folder) =>
        SubFolders(folder).Where(d => d.EndsWith(JobMarker + JobKey(job.Id), StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Podfolder zadania w folderze wersji: istniejący albo nowy.</summary>
    internal static string JobFolder(SyncJob job, string folder) =>
        JobFolders(job, folder).FirstOrDefault() ?? Path.Combine(folder, JobFolderName(job));

    /// <summary>
    /// Czy zadanie zapisuje wersje w swoim podfolderze: we wskazanym folderze zawsze (może z niego korzystać także
    /// zadanie z innego komputera), w domyślnym - gdy korzysta z niego też inne zadanie albo podfolder już jest.
    /// </summary>
    internal static bool UsesJobFolder(SyncJob job, string folder, IReadOnlyList<SyncJob>? jobs) =>
        !string.IsNullOrWhiteSpace(job.VersioningFolder) || JobFolders(job, folder).Count > 0
        || jobs != null && Sharing(job, folder, jobs).Count > 0;

    /// <summary>Inne zadania, których wersje mogą leżeć w tym folderze (albo w nim lub nad nim).</summary>
    internal static List<SyncJob> Sharing(SyncJob job, string folder, IEnumerable<SyncJob> jobs)
    {
        var found = new List<SyncJob>();
        foreach (var other in jobs)
        {
            if (other.Id == job.Id || !other.IsFolders || !other.Versioning) continue;
            // Wskazany folder wersji albo domyślne podfoldery w parach (dwa zadania do tego samego celu).
            var theirs = !string.IsNullOrWhiteSpace(other.VersioningFolder)
                ? [SyncSide.Normalize(other.VersioningFolder)]
                : VersionedSides(other).Select(s => Path.Combine(s, Name)).ToArray();
            if (theirs.Any(t => t.Length > 0 && (FsEntry.IsSameOrInside(t, folder) || FsEntry.IsSameOrInside(folder, t)))) found.Add(other);
        }
        return found;
    }

    /// <summary>Lokalne strony par, z których pliki trafiają do wersji (w jednokierunkowych tylko prawa).</summary>
    internal static string[] VersionedSides(SyncJob job) => job.Pairs
        .SelectMany(p => job.Mode is SyncMode.Mirror or SyncMode.Update ? new[] { p.Right } : new[] { p.Left, p.Right })
        .Where(s => !string.IsNullOrWhiteSpace(s) && !SyncSide.IsServerPath(s))
        .Select(SyncSide.Normalize).Where(s => s.Length > 0).ToArray();

    internal static Rules? ReadRules(string jobFolder)
    {
        try
        {
            var file = new FileInfo(Path.Combine(jobFolder, RulesFile));
            if (!file.Exists || file.Length > 65536 || IsLink(file)) return null;
            var rules = JsonSerializer.Deserialize<Rules>(File.ReadAllText(file.FullName));
            return rules is { Sides: not null } ? rules : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static void WriteRules(string jobFolder, SyncJob job)
    {
        try
        {
            var path = Path.Combine(jobFolder, RulesFile);
            var text = JsonSerializer.Serialize(new Rules(job.Name, job.VersionKeepDays, job.VersionGfs,
                job.VersionKeepDaily, job.VersionKeepWeekly, job.VersionKeepMonthly, VersionedSides(job)));
            if (!File.Exists(path) || File.ReadAllText(path) != text) File.WriteAllText(path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Podfolder zadania, którego nie ma w ustawieniach, a które pilnowało tych samych folderów co
    /// <paramref name="job"/> (usunięte i utworzone od nowa, ponowny import): jego zasady, w innym razie null.
    /// </summary>
    internal static Rules? Predecessor(string jobFolder, SyncJob job, IReadOnlyList<SyncJob> jobs)
    {
        var key = JobMarker + JobKey(job.Id);
        if (jobFolder.EndsWith(key, StringComparison.OrdinalIgnoreCase)
            || jobs.Any(j => jobFolder.EndsWith(JobMarker + JobKey(j.Id), StringComparison.OrdinalIgnoreCase))) return null;
        var mine = VersionedSides(job);
        return ReadRules(jobFolder) is { } rules && rules.Sides.Any(s => mine.Contains(s, PathUtil.Comparer)) ? rules : null;
    }

    /// <summary>
    /// Nazwa podfolderu pary: nazwa folderu docelowego i skrót ścieżki. W jednokierunkowych skrót tylko z prawej
    /// strony (lewa bywa migawką o innej ścieżce przy każdym uruchomieniu).
    /// </summary>
    public static string PairFolderName(SyncJob job, SyncPair pair)
    {
        var right = SyncSide.Normalize(pair.Right);
        var key = job.Mode is SyncMode.Mirror or SyncMode.Update ? right : SyncSide.Normalize(pair.Left) + "\n" + right;
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..6].ToLowerInvariant();
        return $"{SafeName(SyncRunner.FolderName(right), 60)} ({hash})";
    }

    /// <summary>Błąd ustawień wersjonowania (do okna zadania) albo null.</summary>
    public static string? Problem(SyncJob job)
    {
        if (!job.Versioning || string.IsNullOrWhiteSpace(job.VersioningFolder)) return null;
        var folder = job.VersioningFolder.Trim();
        if (SyncSide.IsServerPath(folder)) return L.T("Folder wersji musi być na dysku (na serwerze wersje trafiają do kosza synchronizacji w folderze pary).");
        if (!Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(folder))) return L.T("Folder wersji: podaj pełną ścieżkę.");
        var norm = SyncSide.Normalize(folder);
        foreach (var p in job.Pairs)
        {
            foreach (var side in new[] { p.Left, p.Right })
            {
                if (SyncSide.IsServerPath(side)) continue;
                var root = SyncSide.Normalize(side);
                if (root.Length > 0 && (FsEntry.IsSameOrInside(norm, root) || FsEntry.IsSameOrInside(root, norm)))
                    return L.T($"Folder wersji nie może leżeć w synchronizowanym folderze ({side}) ani go zawierać - zostaw pole puste (wersje w {Name} w folderze pary) albo wybierz inny folder.");
            }
        }
        return null;
    }

/// <summary>Wersja w folderze wersji: plik, z którego powstała (ścieżka względna bez daty), data, rozmiar.</summary>
    public readonly record struct Entry(string Path, string Key, DateTime Stamp, long Size);

    /// <summary>Plik, z którego powstała wersja: ścieżka względna bez „ 2026-12-17 153012.ext” (null - to nie wersja).</summary>
    public static string? KeyOf(string relativePath)
    {
        var name = System.IO.Path.GetFileName(relativePath);
        var m = Stamped.Match(name);
        if (!m.Success) return null;
        var dir = System.IO.Path.GetDirectoryName(relativePath) ?? "";
        return Join(dir, name[..m.Index]);
    }

    static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7)); // poniedziałek

    /// <summary>Od kiedy liczą się okna „dzienne / tygodniowe / miesięczne”.</summary>
    static (DateTime Day, DateTime Week, DateTime Month) GfsFrom(SyncJob job, DateTime now)
    {
        var today = now.Date;
        return (today.AddDays(-(job.VersionKeepDaily - 1)), WeekStart(today).AddDays(-7 * (job.VersionKeepWeekly - 1)),
            new DateTime(today.Year, today.Month, 1).AddMonths(-(job.VersionKeepMonthly - 1)));
    }

    /// <summary>
    /// Najstarsza data wersji, którą zasady zadania mogłyby jeszcze zachować (starsze usunęłyby na pewno);
    /// null - bez ograniczenia czasu. Limit rozmiaru się tu nie liczy.
    /// </summary>
    internal static DateTime? Horizon(SyncJob job, DateTime now)
    {
        if (!job.VersionGfs) return job.VersionKeepDays > 0 ? now.AddDays(-job.VersionKeepDays) : null;
        var (day, week, month) = GfsFrom(job, now);
        var windows = new List<DateTime>();
        if (job.VersionKeepDaily > 0) windows.Add(day);
        if (job.VersionKeepWeekly > 0) windows.Add(week);
        if (job.VersionKeepMonthly > 0) windows.Add(month);
        return windows.Count > 0 ? windows.Min() : null;
    }

    /// <summary>
    /// Wersje do usunięcia według zasad zadania (czysta logika, testowana):
    /// liczba dni albo „7 dziennych / 4 tygodniowe / 6 miesięcznych” (dla każdego pliku osobno: najnowsza wersja
    /// z każdego dnia, tygodnia, miesiąca w oknie), potem limit rozmiaru - od najstarszych, przy czym najnowsza wersja
    /// pliku (często jedyna) dopiero wtedy, gdy nie ma już starszych. Limit rozmiaru nie rusza wersji z datą
    /// <paramref name="now"/> (to przebiegu, który właśnie je utworzył).
    /// </summary>
    public static List<string> ToDelete(IReadOnlyList<Entry> versions, SyncJob job, DateTime now)
    {
        var delete = new HashSet<string>(StringComparer.Ordinal);
        // „0 / 0 / 0” to nie „usuń wszystko”, tylko brak retencji (jak 0 dni).
        if (job.VersionGfs && (job.VersionKeepDaily > 0 || job.VersionKeepWeekly > 0 || job.VersionKeepMonthly > 0))
        {
            var (dayFrom, weekFrom, monthFrom) = GfsFrom(job, now);
            foreach (var file in versions.GroupBy(v => v.Key, StringComparer.Ordinal))
            {
                var keep = new HashSet<string>(StringComparer.Ordinal);
                void KeepNewestPer<TKey>(DateTime from, int count, Func<DateTime, TKey> period)
                {
                    if (count <= 0) return;
                    foreach (var g in file.Where(v => v.Stamp >= from).GroupBy(v => period(v.Stamp)))
                        keep.Add(g.MaxBy(v => v.Stamp).Path);
                }
                KeepNewestPer(dayFrom, job.VersionKeepDaily, t => t.Date);
                KeepNewestPer(weekFrom, job.VersionKeepWeekly, WeekStart);
                KeepNewestPer(monthFrom, job.VersionKeepMonthly, t => (t.Year, t.Month));
                foreach (var v in file) if (!keep.Contains(v.Path)) delete.Add(v.Path);
            }
        }
        else if (!job.VersionGfs && job.VersionKeepDays > 0)
        {
            var limit = now.AddDays(-job.VersionKeepDays);
            foreach (var v in versions) if (v.Stamp < limit) delete.Add(v.Path);
        }
        if (job.VersionMaxMB > 0)
        {
            long max = job.VersionMaxMB * 1024 * 1024;
            var left = versions.Where(v => !delete.Contains(v.Path)).ToList();
            long total = left.Sum(v => v.Size);
            // Data w nazwie ma dokładność do sekundy.
            var thisRun = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
            var newest = left.GroupBy(v => v.Key, StringComparer.Ordinal)
                .Select(g => g.MaxBy(v => v.Stamp).Path).ToHashSet(StringComparer.Ordinal);
            foreach (var v in left.Where(v => v.Stamp < thisRun).OrderBy(v => newest.Contains(v.Path)).ThenBy(v => v.Stamp))
            {
                if (total <= max) break;
                delete.Add(v.Path);
                total -= v.Size;
            }
        }
        return versions.Where(v => delete.Contains(v.Path)).Select(v => v.Path).ToList();
    }

    /// <summary>
    /// Wersje z folderu (rekurencyjnie, bez wchodzenia w dowiązania). Tylko pliki nazwane dokładnie tak, jak nazywa je
    /// <see cref="VersionName"/> - retencja nie kasuje cudzych plików z datą w nazwie.
    /// </summary>
    public static List<Entry> List(string folder, IReadOnlySet<string>? skip = null)
    {
        var list = new List<Entry>();
        if (!Directory.Exists(folder)) return list;
        foreach (var f in Walk(folder, skip))
        {
            if (f is not FileInfo file || IsLink(file) || SyncVersionsBrowser.OriginalName(file.Name) == null) continue;
            var rel = System.IO.Path.GetRelativePath(folder, file.FullName);
            if (StampOf(file.Name) is not { } t || KeyOf(rel) is not { } key) continue;
            long size = 0;
            try { size = file.Length; } catch { }
            list.Add(new Entry(file.FullName, key, t, size));
        }
        return list;
    }

    /// <summary>Dowiązanie albo junction (pliki chmurowe też mają ReparsePoint, ale bez celu).</summary>
    internal static bool IsLink(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0 && item.LinkTarget != null;

    /// <summary>
    /// Wszystko pod folderem (foldery przed swoją zawartością), bez wchodzenia w dowiązania: one same są na liście,
    /// to, na co wskazują - nie. Nieczytelny folder to wyjątek.
    /// </summary>
    internal static List<FileSystemInfo> Walk(string folder, IReadOnlySet<string>? skip = null)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0 };
        var found = new List<FileSystemInfo>();
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(folder));
        while (stack.Count > 0)
        {
            foreach (var item in stack.Pop().EnumerateFileSystemInfos("*", options))
            {
                if (skip != null && item is DirectoryInfo && skip.Contains(item.FullName)) continue;
                found.Add(item);
                if (item is DirectoryInfo dir && !IsLink(dir)) stack.Push(dir);
            }
        }
        return found;
    }

    /// <summary>
    /// Retencja wersji według zadania i usunięcie pustych folderów. Błędy pomija. True: po retencji folder nadal
    /// przekracza limit rozmiaru (same wersje z tego przebiegu się w nim nie mieszczą).
    /// </summary>
    public static bool Clean(string folder, SyncJob job, bool removeEmptyRoot, DateTime? now = null)
    {
        if (!job.VersionGfs && job.VersionKeepDays <= 0 && job.VersionMaxMB <= 0) return false;
        try
        {
            if (!Directory.Exists(folder)) return false;
            var over = Delete(List(folder), job, now ?? DateTime.Now);
            RemoveEmpty(folder, removeEmptyRoot, null);
            return over;
        }
        catch { return false; }
    }

    /// <summary>Usuwa wersje starsze niż <paramref name="keepDays"/> dni (0 = nic) i puste foldery. Błędy pomija.</summary>
    public static void Clean(string folder, int keepDays, bool removeEmptyRoot, DateTime? now = null) =>
        Clean(folder, new SyncJob { VersionKeepDays = keepDays }, removeEmptyRoot, now);

    /// <summary>Usuwa wersje według zasad zadania; true - zostało więcej niż limit rozmiaru.</summary>
    static bool Delete(IReadOnlyList<Entry> versions, SyncJob job, DateTime now)
    {
        long total = versions.Sum(v => v.Size);
        var sizes = versions.ToDictionary(v => v.Path, v => v.Size, StringComparer.Ordinal);
        foreach (var f in ToDelete(versions, job, now))
        {
            try
            {
                File.Delete(f);
                total -= sizes[f];
            }
            catch { }
        }
        return job.VersionMaxMB > 0 && total > job.VersionMaxMB * 1024 * 1024;
    }

    /// <summary>
    /// Sprzątanie folderu wersji po przebiegu zadania; zwraca wpisy do dziennika. Własne wersje (podfolder zadania
    /// i własne podfoldery par) według pełnych zasad zadania. Wersje zapisane wprost w folderze (sprzed podfolderów
    /// zadań): gdy z folderu nie korzysta inne zadanie - razem z własnymi, jak dotąd; wspólne - tylko starsze niż
    /// najdłuższy czas przechowywania spośród tych zadań (nie wiadomo, czyje są). Podfolderów innych zadań nie rusza.
    /// <paramref name="jobs"/> null (nieczytelne ustawienia): tylko podfolder zadania.
    /// </summary>
    public static List<string> Retain(SyncJob job, string folder, IReadOnlyList<SyncJob>? jobs, DateTime now)
    {
        var log = new List<string>();
        try
        {
            if (!Directory.Exists(folder)) return log;
            var subs = SubFolders(folder);
            var jobDirs = subs.Where(IsJobFolder).ToList();
            var mine = JobFolders(job, folder);
            var others = jobs == null ? null : Sharing(job, folder, jobs);
            var own = mine.SelectMany(d => List(d)).ToList();
            var skip = new HashSet<string>(jobDirs, PathUtil.Comparer);
            if (others is { Count: 0 }) own.AddRange(List(folder, skip));
            else if (others != null)
            {
                var myPairs = job.Pairs.Select(p => PairFolderName(job, p)).ToHashSet(PathUtil.Comparer);
                var theirPairs = others.SelectMany(o => o.Pairs.Select(p => PairFolderName(o, p))).ToHashSet(PathUtil.Comparer);
                foreach (var sub in subs.Where(d => !skip.Contains(d)).ToList())
                {
                    var pair = Path.GetFileName(sub);
                    bool isMine = myPairs.Contains(pair), isTheirs = theirPairs.Contains(pair);
                    if (isMine && !isTheirs) own.AddRange(List(sub).Select(e => e with { Key = Path.Combine(pair, e.Key) }));
                    if (isMine != isTheirs) skip.Add(sub); // cudze sprząta ich zadanie, własne - wyżej
                }
            }

            if (Delete(own, job, now))
                log.Add(L.F("Wersje przekraczają limit rozmiaru ({0} MB), bo nie mieszczą się w nim pliki z tej synchronizacji - zostają do następnej", job.VersionMaxMB));

            if (others == null)
            {
                if (List(folder, skip).Count > 0)
                    log.Add(L.T("Retencja wersji sprzed podziału na zadania pominięta: nie udało się odczytać ustawień, więc nie wiadomo, czy z tego folderu nie korzysta też inne zadanie"));
            }
            else if (others.Count > 0 && Horizon(job, now) is { } ours)
            {
                var old = List(folder, skip).Where(v => v.Stamp < ours).ToList();
                // Zadanie, które trzyma najdłużej (bez ograniczenia - przed wszystkimi).
                var longest = others.OrderBy(o => Horizon(o, now) ?? DateTime.MinValue).First();
                var theirs = Horizon(longest, now);
                var limit = theirs == null ? DateTime.MinValue : theirs < ours ? theirs.Value : ours;
                foreach (var v in old.Where(v => v.Stamp < limit))
                {
                    try { File.Delete(v.Path); }
                    catch { }
                }
                int kept = old.Count(v => v.Stamp >= limit);
                if (kept > 0)
                    log.Add(L.F("Starsze wersje sprzed podziału na zadania zostają ({0}): z tego folderu korzysta też zadanie „{1}”, które trzyma je dłużej", kept, longest.Name));
            }

            // Po zadaniu, którego już nie ma, a które pilnowało tych samych folderów: według jego ostatnich zasad.
            var orphans = new List<string>();
            if (jobs != null)
                foreach (var dir in jobDirs)
                {
                    if (Predecessor(dir, job, jobs) is not { } rules) continue;
                    orphans.Add(dir);
                    var was = new SyncJob { VersionKeepDays = rules.KeepDays, VersionGfs = rules.Gfs, VersionKeepDaily = rules.Daily, VersionKeepWeekly = rules.Weekly, VersionKeepMonthly = rules.Monthly };
                    if (Horizon(was, now) is not { } limit) continue;
                    foreach (var v in List(dir).Where(v => v.Stamp < limit))
                    {
                        try { File.Delete(v.Path); }
                        catch { }
                    }
                }

            foreach (var dir in mine) WriteRules(dir, job);
            // Sam plik zasad w podfolderze bez wersji niczego nie pilnuje.
            foreach (var dir in mine.Concat(orphans))
            {
                try
                {
                    var rest = Directory.GetFileSystemEntries(dir);
                    if (rest.Length == 1 && Path.GetFileName(rest[0]) == RulesFile) File.Delete(rest[0]);
                }
                catch { }
            }
            var foreign = jobDirs.Except(mine).Except(orphans).ToHashSet(PathUtil.Comparer);
            RemoveEmpty(folder, string.IsNullOrWhiteSpace(job.VersioningFolder), foreign);
        }
        catch { }
        return log;
    }

    static void RemoveEmpty(string dir, bool self, IReadOnlySet<string>? skip)
    {
        foreach (var sub in new DirectoryInfo(dir).EnumerateDirectories().ToList())
        {
            if (IsLink(sub) || skip?.Contains(sub.FullName) == true) continue;
            try { RemoveEmpty(sub.FullName, true, skip); } catch { }
        }
        if (self && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    /// <summary>
    /// „Kosz” wersji dla jednej pary: przenosi pliki do folderu wersji. Ścieżki spoza stron pary (nie powinno się
    /// zdarzyć) zwraca jako błąd. Te same godziny dla całego uruchomienia - pliki z jednej synchronizacji mają jedną datę.
    /// </summary>
    public sealed class Trash(IReadOnlyList<(string Root, string Folder)> sides, DateTime stamp) : ISyncTrash
    {
        public HashSet<string> Used { get; } = new(PathUtil.Comparer);

        public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
        {
            var errors = new Dictionary<string, string>(PathUtil.Comparer);
            foreach (var path in paths)
            {
                try
                {
                    var (root, folder) = sides.FirstOrDefault(s => PathUtil.IsSameOrInside(path, s.Root) && !PathUtil.SamePath(path, s.Root));
                    if (root == null) throw new IOException(L.T("ścieżka spoza folderów pary"));
                    var rel = Path.GetRelativePath(root, path);
                    // Dowiązanie nie ma „wersji” (przeniesienie mogłoby skopiować to, na co wskazuje) - zostaje.
                    if (IsLink(new FileInfo(path))) throw new IOException(L.T("to dowiązanie - zostaje na miejscu"));
                    TreeDelete.RefuseMounted(path); // plik po pliku zabrałoby też to, co leży na podłączonym w środku dysku
                    if (Directory.Exists(path) && !File.Exists(path)) MoveDirectory(path, folder, rel);
                    else MoveFile(path, folder, rel);
                    Used.Add(folder);
                }
                catch (Exception ex)
                {
                    errors[path] = ex.Message;
                }
            }
            return errors;
        }

        void MoveFile(string path, string folder, string rel)
        {
            var dir = Path.Combine(folder, Path.GetDirectoryName(rel) ?? "");
            Directory.CreateDirectory(dir);
            // Także na inny dysk (kopia i usunięcie).
            SyncBin.MoveToFree(path, i =>
            {
                var (sub, file) = VersionPlace(
                    i == 1 ? Path.GetFileName(rel) : Path.GetFileNameWithoutExtension(rel) + $" ({i})" + Path.GetExtension(rel), stamp);
                if (sub.Length > 0) Directory.CreateDirectory(Path.Combine(dir, sub));
                return Path.Combine(dir, sub, file);
            });
        }

        /// <summary>
        /// Folder: każdy plik jako wersja, potem puste foldery usunięte. Zostaje to, czego nie dało się przenieść,
        /// dowiązania (bez wchodzenia w nie) i pliki, które pojawiły się w międzyczasie - usuwane są tylko puste foldery.
        /// </summary>
        void MoveDirectory(string path, string folder, string rel)
        {
            var failed = new List<string>();
            var items = Walk(path);
            foreach (var f in items.OfType<FileInfo>().Where(f => !IsLink(f)))
            {
                try { MoveFile(f.FullName, folder, Path.Combine(rel, Path.GetRelativePath(path, f.FullName))); }
                catch (Exception ex) { failed.Add($"{f.FullName}: {ex.Message}"); }
            }
            if (failed.Count > 0) throw new IOException(string.Join("; ", failed.Take(3)));
            if (items.Any(IsLink)) throw new IOException(L.T("w folderze jest dowiązanie - zostaje na miejscu"));
            foreach (var dir in items.OfType<DirectoryInfo>().Reverse()) Directory.Delete(dir.FullName);
            Directory.Delete(path);
        }
    }
}
