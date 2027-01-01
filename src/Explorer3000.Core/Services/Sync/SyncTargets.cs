using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Dysk (system plików), na którym leży ścieżka: UUID (Windows: GUID woluminu) i punkt montowania.</summary>
public sealed record VolumeInfo(string? Uuid, string Mount, string? FsType = null);

/// <summary>
/// Ograniczenia systemu plików celu na Linuksie (D28: dysk na kopie z NTFS): NTFS / FAT / exFAT nie zachowują praw
/// Uniksa ani dowiązań, a znaki <c>: ? * " &lt; &gt; |</c> w nazwach bywają odrzucane. Null = bez uwag.
/// </summary>
public static class SyncFsLimits
{
    public static string? Note(string? fsType) => (fsType ?? "").ToLowerInvariant() switch
    {
        "ntfs" or "ntfs3" or "fuseblk" => L.T("Cel jest na dysku NTFS, który nie zapisuje uprawnień Linuksa. W kopii skrypty i programy stracą prawo uruchamiania, zniknie właściciel plików i skróty (dowiązania symboliczne), a pliki z : ? * \" < > | w nazwach mogą się nie skopiować. Na kopię systemu Linux lepszy jest dysk btrfs albo ext4."),
        "vfat" or "msdos" or "exfat" => L.T("Cel jest na dysku FAT / exFAT, który nie zapisuje uprawnień Linuksa. W kopii skrypty i programy stracą prawo uruchamiania, znikną skróty (dowiązania symboliczne), a daty będą zaokrąglone do 2 s. FAT32 nie zapisze też pliku większego niż 4 GB."),
        _ => null,
    };
}

/// <summary>Odczyt dysku ścieżki - za interfejsem, żeby testy mogły udawać inny dysk.</summary>
public interface IVolumeProbe
{
    /// <summary>Dysk istniejącej ścieżki; null, gdy nie da się go ustalić (wtedy sprawdzenie dysku jest pomijane).</summary>
    VolumeInfo? Probe(string existingPath);
}

/// <summary>Zawartość znacznika <see cref="SyncTargets.MarkerName"/> (mały JSON, bez sekretów).</summary>
public sealed record SyncTargetMarker(string TargetId, string Job, DateTime CreatedUtc);

/// <summary>
/// Tożsamość celu (4.2): zadanie nie pisze do folderu, który nie jest „tym samym” folderem co przy poprzednich
/// synchronizacjach. Główny przypadek: dysk nie jest zamontowany, a w jego miejscu jest pusty folder (punkt montowania)
/// na dysku systemowym - lustrzana skopiowałaby tam wszystko i zapchała dysk systemowy.
///
/// Trzy źródła wiedzy o celu:
/// <list type="bullet">
/// <item>znacznik <c>.explorer3000-target</c> w folderze celu (za zgodą użytkownika; id zapamiętane w zadaniu),</item>
/// <item>dysk zapamiętany razem ze znacznikiem (UUID i punkt montowania),</item>
/// <item>dysk „wyuczony” po udanej synchronizacji do niepustego celu (plik <c>&lt;id&gt;.volumes.json</c> w katalogu
/// stanu - także z harmonogramu, bez zapisu konfiguracji), żeby chronić też zadania bez znacznika.</item>
/// </list>
/// Strony na serwerze (SFTP / FTP / WebDAV) nie mają znaczników: tam niepodłączony dysk to błąd połączenia.
/// </summary>
public static class SyncTargets
{
    public const string MarkerName = ".explorer3000-target";

    /// <summary>Odczyt dysku; testy podmieniają na udawany.</summary>
    internal static IVolumeProbe Volumes { get; set; } = new SystemVolumeProbe();

    /// <summary>Dysk istniejącej ścieżki (Windows: GUID woluminu i jego ścieżka); null, gdy nie da się ustalić.</summary>
    public static VolumeInfo? VolumeOf(string path) => Volumes.Probe(path);

    /// <summary>
    /// Czy strona jest celem, do którego zadanie pisze: prawa zawsze, lewa w obustronnej i w scalaniu
    /// (scalanie też kopiuje na lewą stronę).
    /// </summary>
    public static bool IsGuarded(SyncMode mode, bool right) => right || mode is SyncMode.TwoWay or SyncMode.Merge;

    public static SyncTargetIdentity? Recorded(SyncPair pair, bool right) => right ? pair.RightTarget : pair.LeftTarget;

    // ------------------------------------------------------------------ znacznik

    public static SyncTargetMarker? ReadMarker(string root)
    {
        try
        {
            var f = Path.Combine(root, MarkerName);
            if (!File.Exists(f)) return null;
            var m = JsonSerializer.Deserialize<SyncTargetMarker>(File.ReadAllText(f));
            return m is { TargetId.Length: > 0 } ? m : null;
        }
        catch
        {
            return null; // uszkodzony znacznik = brak znacznika (cel wstrzymany, nie nadpisany)
        }
    }

    /// <summary>
    /// Znacznik w folderze celu. Gdy już jest (np. drugie zadanie do tego samego folderu), zostaje ten sam - id
    /// oznacza folder, nie zadanie. Zwraca id znacznika.
    /// </summary>
    public static string WriteMarker(string root, string jobName, DateTime? nowUtc = null)
    {
        if (ReadMarker(root) is { } existing) return existing.TargetId;
        var marker = new SyncTargetMarker(Guid.NewGuid().ToString("N"), jobName, nowUtc ?? DateTime.UtcNow);
        var f = Path.Combine(root, MarkerName);
        // Losowa nazwa i bez nadpisywania: dwa zadania naraz muszą dostać ten sam identyfikator celu.
        var tmp = f + "." + Guid.NewGuid().ToString("N")[..8] + SyncEngine.TempSuffix;
        File.WriteAllText(tmp, JsonSerializer.Serialize(marker, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        try { PathUtil.Move(tmp, f); }
        catch (IOException) when (File.Exists(f))
        {
            if (ReadMarker(root) is { } theirs)
            {
                File.Delete(tmp);
                return theirs.TargetId;
            }
            File.Move(tmp, f, overwrite: true); // uszkodzony znacznik - zastępujemy
        }
        if (OperatingSystem.IsWindows())
        {
            try { File.SetAttributes(f, File.GetAttributes(f) | FileAttributes.Hidden); } catch { }
        }
        return marker.TargetId;
    }

    /// <summary>
    /// Strony par, które można oznaczyć: lokalne cele, folder istnieje, a zadanie nie ma jeszcze znacznika.
    /// <paramref name="replace"/>: także strony z zapamiętanym znacznikiem, którego w folderze nie ma albo jest inny -
    /// tylko po udanej synchronizacji (świadomie pominięte zabezpieczenie), nigdy przy samym zapisie zadania
    /// (folder mógłby być pustym punktem montowania niepodłączonego dysku).
    /// </summary>
    public static List<(SyncPair Pair, bool Right, string Root)> Unmarked(SyncJob job, bool replace = false)
    {
        var list = new List<(SyncPair, bool, string)>();
        foreach (var pair in job.Pairs)
        {
            foreach (var right in new[] { false, true })
            {
                if (!IsGuarded(job.Mode, right)) continue;
                var path = right ? pair.Right : pair.Left;
                if (SyncSide.IsServerPath(path)) continue;
                var root = SyncSide.Normalize(path);
                if (root.Length == 0 || !Directory.Exists(root)) continue;
                var rec = Recorded(pair, right);
                if (rec?.Marker != null && (!replace || ReadMarker(root)?.TargetId == rec.Marker)) continue;
                list.Add((pair, right, root));
            }
        }
        return list;
    }

    /// <summary>
    /// Oznacza cele zadania (zgoda użytkownika): znacznik w folderze i jego id oraz dysk w zadaniu. Zmienia
    /// <paramref name="job"/> - wołający zapisuje konfigurację. Zwraca błędy (folder bez prawa zapisu itp.).
    /// </summary>
    public static List<string> Mark(SyncJob job, DateTime? nowUtc = null, bool replace = false)
    {
        var errors = new List<string>();
        foreach (var (pair, right, root) in Unmarked(job, replace))
        {
            try
            {
                var id = WriteMarker(root, job.Name, nowUtc);
                var vol = Volumes.Probe(root);
                var identity = new SyncTargetIdentity { Marker = id, FsUuid = vol?.Uuid, Mount = vol?.Mount, MarkedUtc = nowUtc ?? DateTime.UtcNow };
                if (right) pair.RightTarget = identity;
                else pair.LeftTarget = identity;
            }
            catch (Exception ex)
            {
                errors.Add($"{root}: {ex.Message}");
            }
        }
        return errors;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Postponed = new();

    /// <summary>„Nie teraz”: przy tym zadaniu nie pytamy ponownie do następnego uruchomienia programu.</summary>
    public static void Postpone(SyncJob job) => Postponed[job.Id] = true;

    /// <summary>Czy po udanej synchronizacji z okna zapytać o oznaczenie celów (jeszcze nie pytano, a jest co oznaczyć).</summary>
    public static bool ShouldAsk(SyncJob job) => job.MarkTargets == null && !Postponed.ContainsKey(job.Id) && Unmarked(job).Count > 0;

    /// <summary>
    /// Po udanej synchronizacji z okna: zgoda (<paramref name="consent"/> = odpowiedź na pytanie, null = bez pytania)
    /// zapisuje wybór w zadaniu i oznacza cele, gdy użytkownik się zgodził (teraz albo wcześniej).
    /// Zwraca true, gdy zadanie się zmieniło (wołający zapisuje konfigurację).
    /// </summary>
    public static bool AfterRun(SyncJob job, bool? consent, out List<string> errors)
    {
        errors = new List<string>();
        bool changed = false;
        if (consent != null && job.MarkTargets != consent)
        {
            job.MarkTargets = consent;
            changed = true;
        }
        if (job.MarkTargets == true && Unmarked(job, replace: true).Count > 0)
        {
            errors = Mark(job, replace: true);
            changed = true;
        }
        return changed;
    }

    /// <summary>Usuwa zapamiętane znaczniki z zadania (pliki znaczników zostają w folderach - nikomu nie szkodzą).</summary>
    public static void Forget(SyncJob job)
    {
        foreach (var p in job.Pairs) p.LeftTarget = p.RightTarget = null;
    }

    /// <summary>
    /// Przenosi zapamiętane cele ze starej wersji zadania do nowej (okno zadania tworzy nowe pary), o ile folder
    /// strony się nie zmienił. Zmieniony folder = nowy cel, bez znacznika.
    /// </summary>
    public static void CarryOver(SyncJob old, SyncJob updated)
    {
        static bool Same(string a, string b) => PathUtil.Comparer.Equals(SyncSide.Normalize(a), SyncSide.Normalize(b));
        foreach (var p in updated.Pairs)
        {
            var leftSrc = old.Pairs.FirstOrDefault(o => o.LeftTarget != null && Same(o.Left, p.Left));
            var rightSrc = old.Pairs.FirstOrDefault(o => o.RightTarget != null && Same(o.Right, p.Right));
            if (IsGuarded(updated.Mode, false)) p.LeftTarget ??= leftSrc?.LeftTarget;
            p.RightTarget ??= rightSrc?.RightTarget;
        }
    }

    // ------------------------------------------------------------------ sprawdzenie

    /// <summary>
    /// Sprawdza stronę-cel przed synchronizacją. Null = można pisać; inaczej komunikat „Cel niedostępny: …”.
    /// Nic nie tworzy i nic nie zapisuje.
    /// </summary>
    /// <param name="root">Pełna ścieżka folderu strony (lokalna).</param>
    /// <param name="recorded">Znacznik i dysk zapamiętane w zadaniu (null = brak).</param>
    /// <param name="learned">Dysk zapamiętany po wcześniejszej udanej synchronizacji (null = brak).</param>
    /// <param name="interactive">Uruchomienie z okna (z podglądem): brakujący folder celu wolno utworzyć, o ile dysk się zgadza.
    /// Z harmonogramu brakujący folder celu nigdy nie jest tworzony.</param>
    public static string? Check(string root, SyncTargetIdentity? recorded, VolumeInfo? learned, bool interactive)
    {
        bool exists = Directory.Exists(root);
        if (recorded?.Marker is { Length: > 0 } id)
        {
            if (!exists)
                return L.T($"Cel niedostępny: folder „{root}” nie istnieje - dysk nie jest podłączony albo zamontowany? (zadanie ma zapamiętany ten folder jako cel)");
            var marker = ReadMarker(root);
            if (marker == null)
                return L.T($"Cel niedostępny: w „{root}” nie ma pliku {MarkerName}, który program zostawił tam poprzednio. Dysk nie jest podłączony albo to inny folder.");
            if (marker.TargetId != id)
                return L.T($"Cel niedostępny: „{root}” to inny dysk albo folder niż zapamiętany cel (znacznik {MarkerName} się nie zgadza).");
        }

        // Dysk: najpierw zapamiętany ze znacznikiem, inaczej wyuczony.
        VolumeInfo? expected = recorded is { } r && (!string.IsNullOrEmpty(r.FsUuid) || !string.IsNullOrEmpty(r.Mount))
            ? new VolumeInfo(r.FsUuid, r.Mount ?? "")
            : learned;
        if (expected != null && Volumes.Probe(ExistingDir(root)) is { } now)
        {
            if (!string.IsNullOrEmpty(expected.Uuid) && !string.IsNullOrEmpty(now.Uuid))
            {
                if (!string.Equals(expected.Uuid, now.Uuid, StringComparison.OrdinalIgnoreCase))
                    return L.T($"Cel niedostępny: „{root}” leży na innym dysku niż przy poprzednich synchronizacjach (zamontowany w „{now.Mount}”, a powinien być „{expected.Mount}”) - dysk nie jest zamontowany albo to inny dysk.");
            }
            else if (!string.IsNullOrEmpty(expected.Mount) && !SameMount(expected.Mount, now.Mount))
            {
                return L.T($"Cel niedostępny: „{root}” leży na innym dysku niż przy poprzednich synchronizacjach (punkt montowania „{now.Mount}” zamiast „{expected.Mount}”) - dysk nie jest zamontowany?");
            }
        }

        if (!exists && !interactive)
            return L.T($"Cel niedostępny: folder „{root}” nie istnieje. Bez okna (harmonogram, kolejka zadań) folder celu nie jest tworzony - dysk odłączony albo niezamontowany? Pierwszą synchronizację do nowego folderu uruchom z panelu.");
        return null;
    }

    /// <summary>
    /// Ten sam punkt montowania. Wcześniejsze wersje czytały polskie litery z findmnt po jednym bajcie
    /// („ZdjÄ™cia”) - taki zapis w zadaniu albo w pliku wyuczonych dysków nadal oznacza ten sam dysk.
    /// </summary>
    static bool SameMount(string stored, string now) =>
        PathUtil.Comparer.Equals(stored, now) || PathUtil.Comparer.Equals(stored, Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(now)));

    /// <summary>Folder albo jego najbliższy istniejący przodek.</summary>
    internal static string ExistingDir(string dir)
    {
        for (var d = dir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
        {
            if (Directory.Exists(d)) return d;
        }
        return dir;
    }

    // ------------------------------------------------------------------ dyski wyuczone

    static string LearnedFile(string jobId) => Path.Combine(SyncEngine.StateDir, jobId + ".volumes.json");

    public static Dictionary<string, VolumeInfo> LoadLearned(string jobId)
    {
        try
        {
            var f = LearnedFile(jobId);
            if (File.Exists(f) && JsonSerializer.Deserialize<Dictionary<string, VolumeInfo>>(File.ReadAllText(f)) is { } d)
                return new Dictionary<string, VolumeInfo>(d, PathUtil.Comparer);
        }
        catch { }
        return new Dictionary<string, VolumeInfo>(PathUtil.Comparer);
    }

    /// <summary>Zapamiętuje dysk folderów celu (po udanej synchronizacji). Błędy zapisu pomija.</summary>
    internal static void Learn(string jobId, IEnumerable<string> roots)
    {
        try
        {
            var d = LoadLearned(jobId);
            bool changed = false;
            foreach (var root in roots)
            {
                if (!Directory.Exists(root) || Volumes.Probe(root) is not { } v) continue;
                if (d.TryGetValue(root, out var old) && old == v) continue;
                d[root] = v;
                changed = true;
            }
            if (!changed) return;
            Directory.CreateDirectory(SyncEngine.StateDir);
            var f = LearnedFile(jobId);
            File.WriteAllText(f + ".tmp", JsonSerializer.Serialize(d));
            File.Move(f + ".tmp", f, overwrite: true);
        }
        catch { }
    }

    internal static void ForgetLearned(string jobId)
    {
        try { File.Delete(LearnedFile(jobId)); } catch { }
    }
}

/// <summary>
/// Dysk ścieżki w systemie. Linux: <c>findmnt -no UUID,TARGET -T</c> (systemy bez UUID - tmpfs, udziały sieciowe,
/// FUSE - mają sam punkt montowania). Windows: GUID woluminu (<c>\\?\Volume{…}\</c>) i jego ścieżka; udziały
/// sieciowe (UNC) bez GUID - tylko punkt montowania. Inne systemy: brak (sprawdzenie dysku pomijane).
/// </summary>
internal sealed class SystemVolumeProbe : IVolumeProbe
{
    public VolumeInfo? Probe(string existingPath)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return ProbeWindows(existingPath);
            if (OperatingSystem.IsLinux()) return ProbeLinux(existingPath);
        }
        catch { }
        return null;
    }

    static VolumeInfo? ProbeLinux(string path)
    {
        var psi = new ProcessStartInfo("findmnt") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-n", "-P", "-o", "UUID,TARGET,FSTYPE", "-T", path }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p == null) return null;
        var output = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(5000))
        {
            try { p.Kill(true); } catch { } // np. zawieszony udział sieciowy - limit czasu i bez zostawionego procesu
            return null;
        }
        if (p.ExitCode != 0) return null;
        var line = output.GetAwaiter().GetResult().Split('\n').FirstOrDefault(l => l.Trim().Length > 0);
        return line == null ? null : ParseFindmnt(line);
    }

    /// <summary>Wiersz <c>findmnt -P</c>: <c>UUID="…" TARGET="…"</c> (wartości z ucieczkami <c>\x20</c>).</summary>
    internal static VolumeInfo? ParseFindmnt(string line)
    {
        string? uuid = null, target = null, fs = null;
        var m = System.Text.RegularExpressions.Regex.Matches(line, "([A-Z]+)=\"((?:[^\"\\\\]|\\\\.)*)\"");
        foreach (System.Text.RegularExpressions.Match x in m)
        {
            var value = Unescape(x.Groups[2].Value);
            if (x.Groups[1].Value == "UUID") uuid = value;
            else if (x.Groups[1].Value == "TARGET") target = value;
            else if (x.Groups[1].Value == "FSTYPE") fs = value;
        }
        return target is { Length: > 0 } ? new VolumeInfo(string.IsNullOrEmpty(uuid) ? null : uuid, target, string.IsNullOrEmpty(fs) ? null : fs) : null;
    }

    // „\xHH” to bajty UTF-8: kolejne sekwencje dekodujemy razem („\xc4\x99” = „ę”).
    static string Unescape(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"(?:\\x[0-9a-fA-F]{2})+",
        mm => Encoding.UTF8.GetString(Convert.FromHexString(mm.Value.Replace("\\x", "")))).Replace("\\\"", "\"").Replace("\\\\", "\\");

    static VolumeInfo? ProbeWindows(string path)
    {
        var mount = new StringBuilder(1024);
        if (!GetVolumePathNameW(path, mount, mount.Capacity)) return null;
        var mountPath = mount.ToString();
        var guid = new StringBuilder(64);
        string? id = GetVolumeNameForVolumeMountPointW(mountPath, guid, guid.Capacity) ? guid.ToString() : null;
        return new VolumeInfo(id, mountPath);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumePathNameW(string lpszFileName, StringBuilder lpszVolumePathName, int cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeNameForVolumeMountPointW(string lpszVolumeMountPoint, StringBuilder lpszVolumeName, int cchBufferLength);
}
