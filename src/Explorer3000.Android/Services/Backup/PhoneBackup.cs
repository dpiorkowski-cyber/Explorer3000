using System.Text.Json;
using System.Text.Json.Serialization;
using Android.App.Job;
using Android.Content;
using Android.OS;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using SyncResult = Explorer3000.Services.Sync.SyncResult;

namespace Explorer3000.Android.Services.Backup;

/// <summary>Ustawienia kopii telefonu (kopia-telefonu.json w folderze konfiguracji - poza config.json, który jest częścią kopii).</summary>
public sealed class PhoneBackupSettings
{
    /// <summary>Folder kopii na serwerze (URI); pusty = kopia nie jest skonfigurowana.</summary>
    public string Target { get; set; } = "";

    /// <summary>Włączone części (<see cref="IBackupPart.Id"/>).</summary>
    public List<string> Parts { get; set; } = new() { "contacts", "calendar", "sms", "calls", "apps", "program" };

    /// <summary>Foldery pamięci wewnętrznej (nazwy, np. DCIM) kopiowane do <c>&lt;root&gt;/pliki</c>.</summary>
    public List<string> Folders { get; set; } = new() { "DCIM", "Pictures", "Documents", "Download" };

    /// <summary>Pliki APK aplikacji użytkownika (nie tylko lista).</summary>
    public bool Apks { get; set; } = true;

    /// <summary>Kopia w tle co tyle minut (0 = tylko ręcznie).</summary>
    public int Interval { get; set; } = 1440;

    /// <summary>Ile migawek danych zostaje na serwerze.</summary>
    public int Keep { get; set; } = 10;

    public bool Configured => Target.Length > 0;
}

/// <summary>Stan ostatniej kopii (kopia-telefonu-stan.json).</summary>
public sealed class PhoneBackupStatus
{
    public DateTime LastRunUtc { get; set; }
    public bool Ok { get; set; }
    public bool Scheduled { get; set; }
    public string Summary { get; set; } = "";
    public List<string> Errors { get; set; } = new();

    /// <summary>Nazwa migawki (folder w <c>dane</c>) albo null, gdy nie powstała.</summary>
    public string? Snapshot { get; set; }
}

/// <summary>Wpis części w kopia.json.</summary>
public sealed class BackupManifestPart
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
    public string Summary { get; set; } = "";
    public string? Error { get; set; }
    public List<string> Files { get; set; } = new();
}

/// <summary>kopia.json - opis migawki, zapisany na końcu (migawka bez niego jest niepełna).</summary>
public sealed class BackupManifest
{
    public int Format { get; set; } = 1;
    public DateTime CreatedUtc { get; set; }
    public string Device { get; set; } = "";
    public string Android { get; set; } = "";
    public string App { get; set; } = "";
    public List<BackupManifestPart> Parts { get; set; } = new();
    public List<BackupManifestPart> Folders { get; set; } = new();
}

/// <summary>Migawka na serwerze (do listy przywracania).</summary>
public sealed record BackupSnapshot(string Name, string Uri, DateTime Created, BackupManifest? Manifest);

/// <summary>
/// Kopia telefonu na serwer bez roota: foldery pamięci (synchronizacja „kopia na serwer” z Core), części z
/// <see cref="BackupParts"/> (kontakty, kalendarze, SMS, połączenia, aplikacje, ustawienia programu) do migawki
/// <c>&lt;root&gt;/dane/&lt;data&gt;</c> i sprzątanie starych migawek. W tle - JobScheduler (<see cref="SyncJobService"/>,
/// stały numer zadania), tylko Wi-Fi i bateria nie na wyczerpaniu.
/// </summary>
public static class PhoneBackup
{
    /// <summary>Numer zadania w JobScheduler - poza zakresem numerów synchronizacji (≤ 0x0FFFFFFF).</summary>
    public const int JobKey = 0x10000001;

    /// <summary>Hasło do pliku ustawień programu w kopii (Keystore).</summary>
    public const string PasswordTarget = "explorer3000/kopia-telefonu";

    public const string DataFolder = "dane", AppsFolder = "aplikacje", FilesFolder = "pliki", ManifestFile = "kopia.json";

    /// <summary>Odstępy do wyboru (minuty); 0 = tylko ręcznie.</summary>
    public static readonly int[] Intervals = { 0, 1440, 4320, 10080 };

    /// <summary>Standardowe foldery pamięci wewnętrznej do wyboru.</summary>
    public static readonly string[] StandardFolders = { "DCIM", "Pictures", "Documents", "Download", "Music", "Movies", "Recordings" };

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // polskie litery czytelnie
    };

    static readonly object Gate = new();
    static int _running;

    /// <summary>Zmiana ustawień albo stanu (w wątku UI).</summary>
    public static event Action? Changed;

    public static void RaiseChanged() => Dispatcher.UIThread.Post(() => Changed?.Invoke());

    static string SettingsPath => Path.Combine(ConfigService.Dir, "kopia-telefonu.json");
    static string StatusPath => Path.Combine(ConfigService.Dir, "kopia-telefonu-stan.json");

    public static bool IsRunning => Volatile.Read(ref _running) != 0;

    public static string FolderLabel(string folder) => folder switch
    {
        "DCIM" => L.T("Aparat (DCIM)"),
        "Pictures" => L.T("Obrazy (Pictures)"),
        "Documents" => L.T("Dokumenty (Documents)"),
        "Download" => L.T("Pobrane (Download)"),
        "Music" => L.T("Muzyka (Music)"),
        "Movies" => L.T("Filmy (Movies)"),
        "Recordings" => L.T("Nagrania (Recordings)"),
        _ => folder,
    };

    public static string IntervalText(int minutes) => minutes switch
    {
        0 => L.T("Tylko ręcznie"),
        1440 => L.T("Codziennie"),
        4320 => L.T("Co 3 dni"),
        10080 => L.T("Co tydzień"),
        _ => L.T($"Co {minutes / 60} godz."),
    };

    // ------------------------------------------------------------------ ustawienia i stan

    public static PhoneBackupSettings Load()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(SettingsPath))
                    return JsonSerializer.Deserialize<PhoneBackupSettings>(File.ReadAllText(SettingsPath), Json) ?? new();
            }
            catch { }
            return new();
        }
    }

    /// <summary>Zapis i harmonogram. Wynik: błąd planowania w systemie albo null.</summary>
    public static string? Save(PhoneBackupSettings settings)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(ConfigService.Dir);
            var tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Json));
            File.Move(tmp, SettingsPath, overwrite: true);
        }
        string? error = null;
        try { Schedule(settings); }
        catch (Exception ex) { error = ex.Message; }
        RaiseChanged();
        return error;
    }

    /// <summary>Wyłączenie kopii: ustawienia i stan znikają, harmonogram też. Kopie na serwerze zostają.</summary>
    public static void Remove()
    {
        Scheduler?.Cancel(JobKey);
        lock (Gate)
        {
            try { File.Delete(SettingsPath); } catch { }
            try { File.Delete(StatusPath); } catch { }
        }
        try { Remote.Secrets?.Delete(PasswordTarget); } catch { }
        RaiseChanged();
    }

    public static PhoneBackupStatus? LoadStatus()
    {
        try
        {
            return File.Exists(StatusPath) ? JsonSerializer.Deserialize<PhoneBackupStatus>(File.ReadAllText(StatusPath), Json) : null;
        }
        catch
        {
            return null;
        }
    }

    static void SaveStatus(PhoneBackupStatus status)
    {
        try
        {
            lock (Gate) File.WriteAllText(StatusPath, JsonSerializer.Serialize(status, Json));
        }
        catch { }
    }

    public static string? Password()
    {
        try { return Remote.Secrets?.Get(PasswordTarget); }
        catch { return null; }
    }

    public static void SetPassword(string password) => Remote.Secrets?.Set(PasswordTarget, "kopia", password);

    /// <summary>Stan do listy: odstęp i ostatnia kopia.</summary>
    public static string StateText(PhoneBackupSettings settings)
    {
        if (!settings.Configured) return L.T("nieskonfigurowana - dotknij, aby ustawić");
        var st = LoadStatus();
        var last = IsRunning ? L.T("trwa…")
            : st == null ? L.T("jeszcze nie wykonana")
            : (st.Ok ? "" : L.T("błąd: ")) + $"{st.LastRunUtc.ToLocalTime():g} - {st.Summary}";
        var interval = settings.Interval == 0 ? IntervalText(0).ToLowerInvariant() : IntervalText(settings.Interval).ToLowerInvariant() + L.T(", przez Wi-Fi");
        return interval + " · " + last;
    }

    // ------------------------------------------------------------------ harmonogram

    static JobScheduler? Scheduler =>
        global::Android.App.Application.Context.GetSystemService(Context.JobSchedulerService) as JobScheduler;

    /// <summary>Przy starcie programu (z <see cref="PhoneSync.Reconcile"/>).</summary>
    public static void Reconcile()
    {
        try { Schedule(Load()); } catch { }
    }

    static void Schedule(PhoneBackupSettings settings)
    {
        if (Scheduler is not { } s) return;
        int minutes = settings.Configured ? settings.Interval : 0;
        if (minutes <= 0)
        {
            s.Cancel(JobKey);
            return;
        }
        long period = minutes * 60_000L;
        var existing = s.GetPendingJob(JobKey);
        if (existing != null && existing.IntervalMillis == period) return;
        var extras = new PersistableBundle();
        extras.PutString("backup", "1");
        var context = global::Android.App.Application.Context;
        var builder = new JobInfo.Builder(JobKey, new ComponentName(context, Java.Lang.Class.FromType(typeof(SyncJobService))))
            .SetPeriodic(period, Math.Min(period / 2, 6 * 60 * 60_000L))!
            .SetRequiredNetworkType(NetworkType.Unmetered)!
            .SetPersisted(true)!
            .SetExtras(extras)!;
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) builder.SetRequiresBatteryNotLow(true);
        s.Schedule(builder.Build()!);
    }

    // ------------------------------------------------------------------ kopia

    /// <summary>Wynik kopii.</summary>
    public sealed class Result
    {
        public bool Cancelled { get; set; }
        public List<string> Lines { get; } = new();
        public List<string> Errors { get; } = new();
        public string? Snapshot { get; set; }
        public bool Ok => Errors.Count == 0 && !Cancelled;
    }

    static T Wait<T>(Task<T> t) => t.GetAwaiter().GetResult();
    static void Wait(Task t) => t.GetAwaiter().GetResult();

    static void EnsureDir(string uri, CancellationToken ct)
    {
        if (!Wait(Remote.ExistsAsync(uri, ct))) Wait(Remote.CreateDirectoryAsync(uri, ct));
    }

    /// <summary>Korzeń pamięci wewnętrznej (np. /storage/emulated/0).</summary>
    public static string PrimaryRoot() =>
        PhoneVolumes.List().FirstOrDefault(v => !v.Removable)?.Root ?? "/storage/emulated/0";

    static string LocalWorkDir(string name)
    {
        var dir = Path.Combine(global::Android.App.Application.Context.CacheDir!.AbsolutePath, "kopia", name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Kopia teraz. Null - kopia już trwa (np. w tle). Nie w wątku UI. Części bez przyznanych uprawnień są pomijane
    /// z błędem (w tle nie ma kogo zapytać - pyta okno ustawień).
    /// </summary>
    public static Result? Run(Action<double?, string> progress, CancellationToken ct, bool scheduled = false)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0) return null;
        RaiseChanged();
        var result = new Result();
        string? workDir = null;
        try
        {
            var settings = Load();
            if (!settings.Configured) throw new InvalidOperationException(L.T("Kopia telefonu nie jest skonfigurowana."));
            var root = settings.Target;
            progress(null, L.T("Łączenie z serwerem…"));
            EnsureDir(root, ct);
            var data = RemotePath.Combine(root, DataFolder);
            var apps = RemotePath.Combine(root, AppsFolder);
            EnsureDir(data, ct);
            EnsureDir(apps, ct);

            var name = DateTime.Now.ToString("yyyy-MM-dd_HHmm", System.Globalization.CultureInfo.InvariantCulture);
            if (Wait(Remote.ExistsAsync(RemotePath.Combine(data, name), ct)))
                name = DateTime.Now.ToString("yyyy-MM-dd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var snapshot = RemotePath.Combine(data, name);
            workDir = LocalWorkDir(name);
            var manifest = new BackupManifest
            {
                CreatedUtc = DateTime.UtcNow,
                Device = $"{Build.Manufacturer} {Build.Model}".Trim(),
                Android = $"{Build.VERSION.Release} (API {(int)Build.VERSION.SdkInt})",
                App = typeof(PhoneBackup).Assembly.GetName().Version?.ToString() ?? "",
            };

            // 1. Części (do folderu lokalnego; aplikacje wysyłają APK same).
            foreach (var part in BackupParts.All.Where(p => settings.Parts.Contains(p.Id)))
            {
                ct.ThrowIfCancellationRequested();
                var entry = new BackupManifestPart { Id = part.Id };
                manifest.Parts.Add(entry);
                var missing = Permissions.Missing(part.ExportPermissions);
                if (missing.Length > 0)
                {
                    entry.Error = L.T("brak uprawnienia - otwórz ustawienia kopii w programie i zezwól");
                    result.Errors.Add($"{part.Title}: {entry.Error}");
                    continue;
                }
                progress(null, part.Title + "…");
                try
                {
                    entry.Summary = part.Export(new BackupExportContext
                    {
                        Dir = workDir,
                        Root = root,
                        AppsUri = apps,
                        IncludeApks = settings.Apks,
                        Progress = (f, text) => progress(f, text),
                        Token = ct,
                    });
                    entry.Files = part.Files.Where(f => File.Exists(Path.Combine(workDir, f))).ToList();
                    entry.Ok = true;
                    result.Lines.Add($"{part.Title}: {entry.Summary}");
                }
                catch (System.OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    entry.Error = ex.Message;
                    result.Errors.Add($"{part.Title}: {ex.Message}");
                }
            }

            // 2. Pliki części do migawki, kopia.json na końcu.
            var files = Directory.GetFiles(workDir);
            if (files.Length > 0 || settings.Parts.Count > 0)
            {
                Wait(Remote.CreateDirectoryAsync(snapshot, ct));
                result.Snapshot = name;
                for (int i = 0; i < files.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var f = files[i];
                    progress((double)i / files.Length, L.T($"Wysyłanie: {Path.GetFileName(f)}"));
                    using var input = File.OpenRead(f);
                    Wait(Remote.UploadAsync(input, RemotePath.Combine(snapshot, Path.GetFileName(f)), true, null, ct));
                }
            }

            // 3. Foldery pamięci (przyrostowo, nic nie jest usuwane na serwerze).
            if (settings.Folders.Count > 0)
            {
                var filesRoot = RemotePath.Combine(root, FilesFolder);
                EnsureDir(filesRoot, ct);
                var local = PrimaryRoot();
                foreach (var folder in settings.Folders)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = new BackupManifestPart { Id = folder };
                    manifest.Folders.Add(entry);
                    var path = Path.Combine(local, folder);
                    if (!Directory.Exists(path))
                    {
                        entry.Ok = true;
                        entry.Summary = L.T("brak folderu w telefonie");
                        continue;
                    }
                    var r = SyncFolder(folder, path, RemotePath.Combine(filesRoot, folder), progress, ct);
                    if (r == null)
                    {
                        entry.Error = L.T("ten folder właśnie się synchronizuje");
                        result.Errors.Add($"{FolderLabel(folder)}: {entry.Error}");
                        continue;
                    }
                    if (r.Cancelled) throw new System.OperationCanceledException();
                    entry.Ok = r.Ok;
                    entry.Summary = r.Summary();
                    if (r.Ok) result.Lines.Add($"{FolderLabel(folder)}: {entry.Summary}");
                    else
                    {
                        entry.Error = r.Errors.FirstOrDefault();
                        result.Errors.Add($"{FolderLabel(folder)}: {entry.Error}" + (r.Errors.Count > 1 ? L.T($" (i {r.Errors.Count - 1} więcej)") : ""));
                    }
                }
            }

            if (result.Snapshot != null)
            {
                var mpath = Path.Combine(workDir, ManifestFile);
                File.WriteAllText(mpath, JsonSerializer.Serialize(manifest, Json));
                using var input = File.OpenRead(mpath);
                Wait(Remote.UploadAsync(input, RemotePath.Combine(snapshot, ManifestFile), true, null, ct));
                progress(null, L.T("Usuwanie starych kopii…"));
                try { Prune(data, Math.Max(1, settings.Keep), name, ct); }
                catch (Exception ex) { result.Errors.Add(L.T($"Usuwanie starych kopii: {ex.Message}")); }
            }
        }
        catch (System.OperationCanceledException)
        {
            result.Cancelled = true;
        }
        catch (Exception ex)
        {
            result.Errors.Add(ex.Message);
        }
        finally
        {
            if (workDir != null) try { Directory.Delete(workDir, true); } catch { }
            Volatile.Write(ref _running, 0);
        }

        SaveStatus(new PhoneBackupStatus
        {
            LastRunUtc = DateTime.UtcNow,
            Ok = result.Ok,
            Scheduled = scheduled,
            Summary = result.Cancelled ? L.T("przerwana")
                : result.Ok ? L.T($"gotowa ({result.Lines.Count} {L.Pl(result.Lines.Count, "część", "części", "części")})")
                : L.T($"błędy: {result.Errors.Count}"),
            Errors = result.Errors.Take(20).ToList(),
            Snapshot = result.Snapshot,
        });
        RaiseChanged();
        return result;
    }

    /// <summary>Folder pamięci → serwer zadaniem synchronizacji „kopia na serwer” (stan jak zwykłe zadanie, bez historii na liście).</summary>
    static SyncResult? SyncFolder(string folder, string local, string remote, Action<double?, string> progress, CancellationToken ct)
    {
        var job = new SyncJob
        {
            Id = "kopia-" + folder.ToLowerInvariant(),
            Name = FolderLabel(folder),
            Mode = SyncMode.Update,
            Excludes = PhoneSync.DefaultExcludes(),
        };
        job.Pairs.Add(new SyncPair { Left = local, Right = remote });
        using var lk = SyncRunner.TryLock(job);
        if (lk == null) return null;
        try
        {
            progress(null, L.T($"{job.Name}: porównywanie…"));
            var plan = SyncEngine.Plan(job, ct, progress: new Progress<SyncScanProgress>(p =>
                progress(null, L.T($"{job.Name}: telefon {p.LeftFiles}, serwer {p.RightFiles} plików"))));
            return SyncEngine.Execute(plan, new PhoneSyncTrash(job), new Progress<SyncProgress>(p =>
                progress(p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : null, $"{job.Name}: {p.ItemsDone} / {p.ItemsTotal}\n{p.Current}")), ct);
        }
        catch (System.OperationCanceledException)
        {
            return new SyncResult { Cancelled = true };
        }
        catch (Exception ex)
        {
            var r = new SyncResult();
            r.Errors.Add(ex.Message);
            return r;
        }
    }

    /// <summary>Zostawia <paramref name="keep"/> najnowszych pełnych migawek; starsze i niepełne (poza bieżącą) usuwa.</summary>
    static void Prune(string data, int keep, string current, CancellationToken ct)
    {
        var names = Wait(Remote.ListAsync(data, ct)).Where(e => e.IsDirectory && ParseName(e.Name) != null)
            .Select(e => e.Name).OrderByDescending(n => n, StringComparer.Ordinal).ToList();
        int kept = 0;
        foreach (var n in names)
        {
            ct.ThrowIfCancellationRequested();
            var uri = RemotePath.Combine(data, n);
            bool complete = n == current || Wait(Remote.ExistsAsync(RemotePath.Combine(uri, ManifestFile), ct));
            if (complete && kept < keep)
            {
                kept++;
                continue;
            }
            if (n == current) continue;
            Wait(Remote.DeleteAsync(uri, ct));
        }
    }

    static DateTime? ParseName(string name) =>
        DateTime.TryParseExact(name, new[] { "yyyy-MM-dd_HHmm", "yyyy-MM-dd_HHmmss" }, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    // ------------------------------------------------------------------ przywracanie

    /// <summary>Pełne migawki na serwerze, od najnowszej. Nie w wątku UI.</summary>
    public static List<BackupSnapshot> Snapshots(string root, CancellationToken ct)
    {
        var data = RemotePath.Combine(root, DataFolder);
        if (!Wait(Remote.ExistsAsync(data, ct))) return new();
        var list = new List<BackupSnapshot>();
        foreach (var e in Wait(Remote.ListAsync(data, ct)).Where(e => e.IsDirectory).OrderByDescending(e => e.Name, StringComparer.Ordinal))
        {
            if (ParseName(e.Name) is not { } created) continue;
            var uri = RemotePath.Combine(data, e.Name);
            using var ms = new MemoryStream();
            try
            {
                Wait(Remote.DownloadAsync(RemotePath.Combine(uri, ManifestFile), ms, null, ct));
            }
            catch (System.OperationCanceledException)
            {
                throw;
            }
            catch
            {
                continue; // niepełna
            }
            BackupManifest? manifest = null;
            try { manifest = JsonSerializer.Deserialize<BackupManifest>(ms.ToArray(), Json); } catch { }
            list.Add(new BackupSnapshot(e.Name, uri, created, manifest));
        }
        return list;
    }

    /// <summary>Pobiera pliki części z migawki do folderu lokalnego. Nie w wątku UI.</summary>
    public static string Download(BackupSnapshot snapshot, IEnumerable<IBackupPart> parts, Action<double?, string> progress, CancellationToken ct)
    {
        var dir = LocalWorkDir("przywracanie");
        var files = parts.SelectMany(p => p.Files).Distinct().ToList();
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = files[i];
            if (snapshot.Manifest != null && !snapshot.Manifest.Parts.Any(p => p.Files.Contains(f))) continue;
            progress((double)i / Math.Max(1, files.Count), L.T($"Pobieranie: {f}"));
            var path = Path.Combine(dir, f);
            try
            {
                using var output = File.Create(path);
                Wait(Remote.DownloadAsync(RemotePath.Combine(snapshot.Uri, f), output, null, ct));
            }
            catch (System.OperationCanceledException)
            {
                throw;
            }
            catch
            {
                try { File.Delete(path); } catch { }
            }
        }
        return dir;
    }
}
