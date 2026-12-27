using System.Text.Json;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>Pamięć zadania między przebiegami: ostatnia przyjęta kopia (do wykrywania spadku) i terminy sprawdzeń.</summary>
public sealed class AppBackupState
{
    public AppManifest? Accepted { get; set; }
    /// <summary>Kopia wstrzymana przez nagły spadek - do przyjęcia przyciskiem „To zamierzone”.</summary>
    public AppManifest? Pending { get; set; }
    /// <summary>Tabele, które w przyjętych kopiach bywały puste: ich opróżnienie nie wstrzymuje kopii.</summary>
    public SortedSet<string> SometimesEmpty { get; set; } = new(StringComparer.Ordinal);
    public long LastSize { get; set; }
    public DateTime? LastTrialUtc { get; set; }
    public DateTime? LastReadDataUtc { get; set; }

    public void Accept(AppManifest manifest)
    {
        Accepted = manifest;
        Pending = null;
        SometimesEmpty.UnionWith(manifest.EmptyTables());
    }
}

/// <summary>
/// Kopia aplikacji w Podmanie: zrzuty baz i pliki do folderu roboczego, sprawdzenie, jedna migawka restic na
/// przebieg, retencja, sprawdzenie repozytorium i próbne odtworzenie. Komplet albo nic: błąd którejkolwiek części
/// kończy przebieg bez migawki i bez retencji. Folder roboczy (są w nim sekrety) znika zawsze.
/// </summary>
public static class AppBackup
{
    /// <summary>Tyle wolnego miejsca musi być co najmniej (folder roboczy i repozytorium na dysku).</summary>
    internal static long MinFreeBytes = 1L << 30;

    /// <summary>Próbne odtworzenie kopii większych niż tyle - raz w tygodniu zamiast po każdej.</summary>
    internal static long WeeklyTrialAbove = 2L << 30;

    static readonly TimeSpan Week = TimeSpan.FromDays(7);

    public const string DefaultRepositoryRoot = "kopie-aplikacji";

    public static string WorkFolder(SyncJob job) =>
        job.Backup?.App?.WorkFolder is { Length: > 0 } w
            ? Path.Combine(w, "e3k-" + job.Id) // podfolder: nigdy nie czyścimy folderu wskazanego przez użytkownika
            : Path.Combine(SyncEngine.StateDir, "kopie", job.Id);

    internal static string StateFile(SyncJob job) => Path.Combine(SyncEngine.StateDir, job.Id + ".app.json");

    public static AppBackupState LoadState(SyncJob job) => LoadState(job, out _);

    static AppBackupState LoadState(SyncJob job, out bool damaged)
    {
        damaged = false;
        try
        {
            var f = StateFile(job);
            if (!File.Exists(f)) return new();
            var state = JsonSerializer.Deserialize<AppBackupState>(File.ReadAllText(f));
            damaged = state == null;
            return state ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            damaged = true;
            return new();
        }
    }

    static void SaveState(SyncJob job, AppBackupState state)
    {
        Directory.CreateDirectory(SyncEngine.StateDir);
        SafeWrite(StateFile(job), JsonSerializer.Serialize(state));
    }

    static void SafeWrite(string file, string text)
    {
        File.WriteAllText(file + ".new", text);
        File.Move(file + ".new", file, overwrite: true);
    }

    /// <summary>„To zamierzone”: ostatnia wstrzymana kopia staje się punktem odniesienia.</summary>
    public static bool AcceptDrop(SyncJob job)
    {
        var state = LoadState(job);
        if (state.Pending == null) return false;
        state.Accept(state.Pending);
        SaveState(job, state);
        return true;
    }

    /// <summary>Błąd ustawień zadania albo null.</summary>
    public static string? SettingsError(AppBackupSettings? app)
    {
        if (!OperatingSystem.IsLinux()) return L.T("Kopie aplikacji w Podmanie działają na Linuksie.");
        if (app == null || string.IsNullOrWhiteSpace(app.Project)) return L.T("Wybierz aplikację (przycisk „Wykryj”).");
        if (app.Parts.Count == 0) return L.T("Zaznacz co najmniej jedną część aplikacji do kopii.");
        if (AppHost.HostError(app.Host.Trim()) is { } bad) return bad;
        if (app.Port is <= 0 or > 65535) return L.T("Niepoprawny port ssh.");
        if (app.Host.Trim().Length > 0 && string.IsNullOrWhiteSpace(app.KeyFile)) return L.T("Zainstaluj klucz kopii na serwerze (przycisk „Zainstaluj na serwerze”).");
        return null;
    }

    public static void Run(SyncJob job, SyncResult result, CancellationToken ct, IProgress<string>? progress, bool scheduled = false)
    {
        var app = job.Backup!.App!;
        var env = ResticBackup.Env(job);
        var host = new AppHost(app);
        var state = LoadState(job, out bool damaged);
        var work = WorkFolder(job);
        if (damaged)
            SyncBackups.Log(result, L.T("Uwaga: zapisany stan kopii jest uszkodzony - ilości danych nie porównano z poprzednią kopią"), job.Backup.Target);

        RemoveWork(work);
        AppTrialRestore.RemoveContainers(job.Id, ct);
        ResticBackup.EnsureRepository(job, result, env, ct, progress, scheduled, neverScheduledInit: true);
        CheckSpace(job, state, work);

        try
        {
            CreatePrivate(work);
            var manifest = Collect(app, host, work, result, ct, progress);
            File.WriteAllText(Path.Combine(work, AppManifest.FileName), manifest.ToJson());
            var drops = AppManifest.Drops(state.Accepted, manifest, state.SometimesEmpty);

            var (code, summary, err) = ResticBackup.Backup(job, env, ct, progress, Array.Empty<string>(), new[] { work });
            if (code != 0 || summary == null) throw new IOException(L.T("Kopia nie powstała w całości: ") + ResticBackup.LastLine(err));
            long size = manifest.Parts.Sum(p => p.Size);
            result.Copied = manifest.Parts.Count;
            result.Bytes = summary.DataAdded;
            SyncBackups.Log(result, L.F("Kopia {0}: części {1}, razem {2}, nowych danych {3}", summary.SnapshotId, manifest.Parts.Count, AppManifest.Size(size), AppManifest.Size(summary.DataAdded)), job.Backup.Target, summary.DataAdded);

            if (drops.Count > 0)
            {
                state.Pending = manifest;
                var msg = L.F("Danych jest dużo mniej niż poprzednio: {0}. Kopia powstała, a starsze na wszelki wypadek nie są usuwane. Jeśli tak ma być, wybierz w menu zadania „Danych ubyło: tak ma być”.", string.Join("; ", drops));
                result.SafetyMessages.Add(msg);
                SyncBackups.Fail(result, L.T("Wstrzymano (zabezpieczenie)"), job.Backup.Target, msg);
            }

            state.LastSize = size;
            bool readData = state.LastReadDataUtc == null || DateTime.UtcNow - state.LastReadDataUtc >= Week;
            var options = !readData ? Array.Empty<string>()
                : RepositorySize(job.Backup.Target) < 5L << 30 ? new[] { "--read-data" } : new[] { "--read-data-subset=10%" };
            int errors = result.Errors.Count;
            ResticBackup.CheckRepository(job, result, env, ct, progress, options);
            if (readData && result.Errors.Count == errors) state.LastReadDataUtc = DateTime.UtcNow;

            if (app.TrialRestore)
            {
                if (size < WeeklyTrialAbove || state.LastTrialUtc == null || DateTime.UtcNow - state.LastTrialUtc >= Week)
                {
                    if (AppTrialRestore.Run(job, env, summary.SnapshotId, result, ct, progress)) state.LastTrialUtc = DateTime.UtcNow;
                }
                else SyncBackups.Log(result, L.T("Próbne odtworzenie dużej kopii raz w tygodniu - tym razem pominięte"), job.Backup.Target);
            }

            // Starsze migawki znikają dopiero po w pełni udanym przebiegu: gdyby nowe były złe (check albo próba
            // odtworzenia), retencja co noc wypychałaby ostatnie dobre.
            if (drops.Count == 0 && result.Ok)
            {
                state.Accept(manifest);
                ResticBackup.Retention(job, result, env, ct, progress);
            }
            SaveState(job, state);
        }
        finally
        {
            RemoveWork(work);
        }
    }

    internal static void CreatePrivate(string folder)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    internal static void RemoveWork(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        // i18n: bez tłumaczenia
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write(ex, "kopia aplikacji: folder roboczy"); }
    }

    static void CheckSpace(SyncJob job, AppBackupState state, string work)
    {
        long need = Math.Max(MinFreeBytes, 3 * state.LastSize);
        var folders = new List<string> { work };
        var target = job.Backup!.Target.Trim();
        if (Path.IsPathFullyQualified(target)) folders.Add(target);
        foreach (var f in folders)
        {
            var existing = f;
            while (!Directory.Exists(existing) && Path.GetDirectoryName(existing) is { } up) existing = up;
            long free;
            try { free = new DriveInfo(existing).AvailableFreeSpace; }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { continue; }
            if (free < need)
                throw new IOException(L.F("Za mało miejsca na dysku z {0}: wolne {1}, potrzeba około {2}. Nic nie skopiowano.", f, AppManifest.Size(free), AppManifest.Size(need)));
        }
    }

    static long RepositorySize(string target)
    {
        if (!Path.IsPathFullyQualified(target.Trim())) return long.MaxValue;
        try { return new DirectoryInfo(target.Trim()).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return long.MaxValue; }
    }

    /// <summary>Zrzuty i pliki do folderu roboczego: pliki, bazy, pliki zmienione w czasie zrzutów, konfiguracja.</summary>
    static AppManifest Collect(AppBackupSettings app, AppHost host, string work, SyncResult result, CancellationToken ct, IProgress<string>? progress)
    {
        var version = host.Require(ct, "wersja").Stdout.Trim().Split('\t');
        if (version.Length < 3 || version[1] != AppHost.Version)
            throw new IOException(L.T("Pomocnik na serwerze ma inną wersję - zainstaluj go ponownie z okna zadania."));
        long started = long.Parse(version[2]); // czas serwera: według niego liczy się „zmienione po starcie”

        var info = AppDiscovery.Project(host, app.Project, ct);
        CheckKnown(app, info, result);
        var manifest = new AppManifest
        {
            CreatedUtc = DateTime.UtcNow, Host = app.Host.Trim(), Project = app.Project,
            WorkDir = info.Containers.Select(c => c.WorkDir).FirstOrDefault(w => w.Length > 0) ?? "",
        };
        manifest.ComposeFiles = ComposeFolders.Used(manifest.WorkDir, info.Containers.Select(c => c.ConfigFiles).FirstOrDefault(f => f.Length > 0) ?? "");
        foreach (var c in info.Containers) manifest.Images[c.Service] = c.Image + " " + c.Digest;

        AppManifestPart NewPart(AppPart p, string file) => new()
        {
            Kind = p.Kind, File = file, Service = p.Service, Name = p.Name, Path = p.Path, User = p.User, InBind = p.InBind,
            DataPath = p.DataPath, DataVolume = p.DataVolume, DataDir = p.DataDir,
        };

        // Zrzut albo paczka: najpierw „.partial”, po udanym kodzie i sprawdzeniu zmiana nazwy.
        HelperResult Fetch(string file, string label, string cmd, params string[] args)
        {
            ct.ThrowIfCancellationRequested();
            var partial = Path.Combine(work, file + ".partial");
            var r = host.ToFile(partial, ct, n => progress?.Report(L.F("Kopiowanie: {0} ({1})", label, AppManifest.Size(n))), cmd, args);
            File.Move(partial, Path.Combine(work, file));
            return r;
        }
        void Finish(AppManifestPart part)
        {
            var path = Path.Combine(work, part.File);
            part.Size = new FileInfo(path).Length;
            part.Sha256 = AppManifest.Sha(path);
            manifest.Parts.Add(part);
            SyncBackups.Log(result, L.F("Skopiowano: {0}", part.Label), part.File, part.Size);
        }

        var files = app.Parts.Where(p => p.Kind is AppPartKind.Volume or AppPartKind.Bind).ToList();
        string[] FileArgs(AppPart p, long since)
        {
            var kind = p.Kind == AppPartKind.Volume ? "wolumen" : "bind";
            // Bazy SQLite z tego miejsca mają własny, spójny zrzut - surowy plik w paczce mógłby być urwany.
            var skip = app.Parts.Where(s => s.Kind == AppPartKind.Sqlite && s.Name == p.Name && s.InBind == (p.Kind == AppPartKind.Bind))
                .SelectMany(s => new[] { s.Path, s.Path + "-wal", s.Path + "-shm", s.Path + "-journal" });
            return new[] { app.Project, kind, p.Name, since.ToString() }.Concat(skip).ToArray();
        }

        var parts = new List<(AppPart, AppManifestPart)>();
        int n = 0;
        foreach (var p in files)
        {
            var part = NewPart(p, $"pliki-{++n}.tar");
            Fetch(part.File, part.Label, "pliki", FileArgs(p, 0));
            parts.Add((p, part));
        }

        foreach (var g in app.Parts.Where(p => p.Kind is AppPartKind.Postgres or AppPartKind.MariaDb).GroupBy(p => (p.Kind, p.Service)))
        {
            var (kind, service) = g.Key;
            var file = $"{(kind == AppPartKind.Postgres ? "pg" : "maria")}-{Safe(service)}-role.sql";
            var user = g.First().User;
            // Baza założona później na tym samym serwerze nie jest nową usługą ani wolumenem, więc nic innego jej nie wykryje.
            var unknown = app.KnownDatabases.Count == 0 ? [] : AppDiscovery.Databases(host.Require(ct, "bazy", app.Project, service, kind == AppPartKind.Postgres ? "pg" : "maria", user))
                .Where(d => !app.KnownDatabases.Contains(service + "/" + d) && !g.Any(p => p.Name == d)).ToList();
            if (unknown.Count > 0)
                SyncBackups.Log(result, L.F("Uwaga: nowe części aplikacji, których nie ma w kopii: {0}", string.Join(", ", unknown.Select(d => L.F("baza {0} ({1})", d, service)))), app.Project);
            if (kind == AppPartKind.Postgres) Fetch(file, service, "role-pg", app.Project, service, user);
            else Fetch(file, service, "role-mariadb", app.Project, service);
            manifest.Roles.Add(new AppManifestRoles { Kind = kind, Service = service, User = user, File = file, Sha256 = AppManifest.Sha(Path.Combine(work, file)) });
        }

        n = 0;
        foreach (var p in app.Parts)
        {
            switch (p.Kind)
            {
                case AppPartKind.Postgres:
                {
                    var part = NewPart(p, $"pg-{++n}-{Safe(p.Service)}-{Safe(p.Name)}.dump");
                    var r = Fetch(part.File, part.Label, "zrzut-pg", app.Project, p.Service, p.Name, p.User);
                    RequireCode(r, part);
                    part.Rows = Counts(r, "e3k-wiersze");
                    Finish(part);
                    break;
                }
                case AppPartKind.MariaDb:
                {
                    var part = NewPart(p, $"maria-{++n}-{Safe(p.Service)}-{Safe(p.Name)}.sql");
                    var r = Fetch(part.File, part.Label, "zrzut-mariadb", app.Project, p.Service, p.Name);
                    RequireCode(r, part);
                    if (!LastLines(Path.Combine(work, part.File)).Contains("-- Dump completed"))
                        throw new IOException(L.F("Kopia bazy {0} urwała się w połowie, więc nic nie zapisano. Spróbuj jeszcze raz.", p.Name));
                    part.Rows = Counts(r, "e3k-tabela");
                    if (r.Data("e3k-uwaga").Any(f => f is ["myisam", var count] && count != "0"))
                        SyncBackups.Log(result, L.F("Uwaga: baza {0} ma tabele starego typu (MyISAM). To, co aplikacja zapisze w nich w trakcie kopii, może trafić do niej tylko częściowo.", p.Name), part.File);
                    Finish(part);
                    break;
                }
                case AppPartKind.Sqlite:
                {
                    var part = NewPart(p, $"sqlite-{++n}-{Safe(Path.GetFileName(p.Path))}");
                    var r = Fetch(part.File, part.Label, "zrzut-sqlite", app.Project, p.InBind ? "bind" : "wolumen", p.Name, p.Path);
                    part.Rows = Counts(r, "e3k-wiersze");
                    part.Owner = r.Data("e3k-wlasciciel").Select(f => string.Join(' ', f)).FirstOrDefault();
                    Finish(part);
                    break;
                }
            }
        }

        // Pliki dopisane w czasie zrzutów (np. wgrane zdjęcie, o którym baza już wie).
        n = 0;
        foreach (var (p, part) in parts)
        {
            part.NewFile = $"pliki-{++n}-nowe.tar";
            Fetch(part.NewFile, part.Label, "pliki", FileArgs(p, Math.Max(1, started - 1)));
            part.NewSha256 = AppManifest.Sha(Path.Combine(work, part.NewFile));
            part.Files = AppManifest.TarFiles(Path.Combine(work, part.File)).Union(AppManifest.TarFiles(Path.Combine(work, part.NewFile))).Count();
            Finish(part);
        }

        foreach (var p in app.Parts.Where(p => p.Kind == AppPartKind.Config))
        {
            var part = NewPart(p, "konfiguracja.tar");
            var r = Fetch(part.File, part.Label, "konfiguracja", app.Project);
            foreach (var outside in r.Data("e3k-uwaga").Where(f => f is ["poza", _]))
                SyncBackups.Log(result, L.F("Tego pliku nie ma w kopii, bo leży poza folderem aplikacji: {0}", outside[1]), outside[1]);
            part.Files = AppManifest.TarFiles(Path.Combine(work, part.File)).Count;
            Finish(part);
        }
        return manifest;
    }

    /// <summary>Po „down” albo po zmianie w compose część aplikacji znika - to błąd, nie ciche pominięcie.</summary>
    static void CheckKnown(AppBackupSettings app, AppInfo info, SyncResult result)
    {
        var services = info.Services.ToHashSet(StringComparer.Ordinal);
        var volumes = info.Volumes.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var missing = app.KnownServices.Where(s => !services.Contains(s)).Select(s => L.F("usługa {0}", s))
            .Concat(app.KnownVolumes.Where(v => !volumes.Contains(v)).Select(v => L.F("wolumen {0}", v))).ToList();
        if (missing.Count > 0)
            throw new IOException(L.F("Brakuje części aplikacji {0}: {1}. Nic nie skopiowano. Uruchom aplikację albo wykryj ją od nowa w zadaniu.", app.Project, string.Join(", ", missing)));
        if (app.KnownServices.Count == 0) return;
        var added = services.Where(s => !app.KnownServices.Contains(s)).Select(s => L.F("usługa {0}", s))
            .Concat(volumes.Where(v => !app.KnownVolumes.Contains(v)).Select(v => L.F("wolumen {0}", v))).ToList();
        if (added.Count > 0)
            SyncBackups.Log(result, L.F("Uwaga: nowe części aplikacji, których nie ma w kopii: {0}", string.Join(", ", added)), app.Project);
    }

    static void RequireCode(HelperResult r, AppManifestPart part)
    {
        if (!r.Data("e3k-kod").Any(f => f is ["0"]))
            throw new IOException(L.F("Kopia bazy ({0}) nie przeszła sprawdzenia, więc nic nie zapisano. {1}", part.Label, r.Why));
    }

    static Dictionary<string, long> Counts(HelperResult r, string name)
    {
        var rows = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var f in r.Data(name))
            if (f.Length == 2 && long.TryParse(f[1], out var count)) rows[f[0]] = count;
        return rows;
    }

    static string LastLines(string file)
    {
        using var f = File.OpenRead(file);
        f.Seek(Math.Max(0, f.Length - 4096), SeekOrigin.Begin);
        using var r = new StreamReader(f);
        return r.ReadToEnd();
    }

    static string Safe(string s) => string.Concat(s.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
}
