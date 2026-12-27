using System.Text;
using System.Text.RegularExpressions;
using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// „Przywróć aplikację”: migawka do pustego folderu (projekt, bazy, wolumeny) albo jako nowa aplikacja - nowe
/// wolumeny pod nową nazwą projektu, bazy wczytane do nowego serwera. Istniejące wolumeny i działające bazy nie są
/// nigdy nadpisywane: przy zajętej nazwie nic się nie dzieje, a po błędzie znikają tylko wolumeny z tego przebiegu.
/// </summary>
public static partial class AppRestore
{
    public const string ProjectFolder = "projekt";

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]*$")]
    private static partial Regex ProjectName();

    public static string SuggestName(string project) => project + "-przywrocone";

    /// <summary>Błąd ustawień przywracania albo null.</summary>
    public static string? Problem(SyncJob job, string folder, string? newProject)
    {
        if (!Path.IsPathFullyQualified(folder)) return L.T("Podaj pełną ścieżkę folderu.");
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) return L.T("Wybierz pusty albo nowy folder.");
        if (newProject != null)
        {
            if (!ProjectName().IsMatch(newProject)) return L.T("Nazwa aplikacji: małe litery, cyfry, - i _.");
            if (newProject == job.Backup?.App?.Project && job.Backup.App.Host.Trim().Length == 0)
                return L.T("Podaj inną nazwę niż działająca aplikacja - przywracanie nigdy jej nie nadpisuje.");
        }
        return null;
    }

    /// <param name="newProject">Nazwa nowej aplikacji (wolumeny i bazy) albo null - same pliki do folderu.</param>
    public static SyncResult Run(SyncJob job, string snapshotId, string folder, string? newProject, CancellationToken ct, IProgress<string>? progress = null)
    {
        var result = new SyncResult();
        var created = new List<string>();
        // Ta sama blokada co kopia: nocny przebieg nie usunie kontenerów przywracania i nie ruszy repozytorium.
        using var busy = SyncRunner.TryLock(job);
        if (busy == null)
        {
            SyncBackups.Fail(result, L.T("Przywracanie"), folder, L.T("To zadanie już trwa."));
            return result;
        }
        // Nazwa tylko tego przebiegu: sprzątanie nie skasuje pracy innego przywracania do tego samego folderu.
        var temp = Path.Combine(folder, ".e3k-migawka-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (Problem(job, folder, newProject) is { } bad) throw new InvalidOperationException(bad);
            if (!Regex.IsMatch(snapshotId, "^[0-9a-f]{8,64}$")) throw new ArgumentException(snapshotId);
            AppBackup.CreatePrivate(folder);
            AppBackup.CreatePrivate(temp);
            progress?.Report(L.T("Odczytywanie kopii…"));
            ExternalTool.Check(ExternalTool.Exe("restic"), new[] { "restore", snapshotId, "--target", temp, "--verify" }, ct,
                ResticBackup.Env(job), timeout: TimeSpan.FromHours(12));
            var (root, m) = AppTrialRestore.Open(temp);
            AppTrialRestore.CheckFiles(root, m, ct);

            if (newProject == null) Extract(m, root, folder, result, ct);
            else AsNewApp(job, m, root, folder, newProject, created, result, ct, progress);
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
        }
        catch (Exception ex)
        {
            SyncBackups.Fail(result, L.T("Przywracanie"), folder, ex.Message);
        }
        finally
        {
            AppBackup.RemoveWork(temp);
            if ((result.Errors.Count > 0 || result.Cancelled) && created.Count > 0)
            {
                foreach (var v in created) AppDbContainer.Exec(new[] { "volume", "rm", v }, null, null, CancellationToken.None, TimeSpan.FromMinutes(5));
                SyncBackups.Log(result, L.T("Przywracanie się nie skończyło, więc usunięto to, co zdążyło utworzyć"), string.Join(", ", created));
            }
        }
        return result;
    }

    /// <summary>Same pliki: konfiguracja i foldery projektu, wolumeny jako paczki rozpakowane do folderów, bazy jako zrzuty.</summary>
    static void Extract(AppManifest m, string root, string folder, SyncResult result, CancellationToken ct)
    {
        var project = Path.Combine(folder, ProjectFolder);
        foreach (var p in m.Parts)
        {
            ct.ThrowIfCancellationRequested();
            var file = Path.Combine(root, p.File);
            switch (p.Kind)
            {
                case AppPartKind.Config: Untar(file, project, ct); break;
                case AppPartKind.Volume or AppPartKind.Bind:
                {
                    var to = p.Kind == AppPartKind.Volume ? Path.Combine(folder, "wolumeny", p.Path.Length > 0 ? p.Path : p.Name) : BindTarget(m, p.Name, project, folder, file);
                    Untar(file, to, ct);
                    if (p.NewFile != null) Untar(Path.Combine(root, p.NewFile), to, ct);
                    break;
                }
                default:
                {
                    var bases = Path.Combine(folder, "bazy");
                    Directory.CreateDirectory(bases);
                    File.Copy(file, Path.Combine(bases, p.File), overwrite: false);
                    break;
                }
            }
            SyncBackups.Log(result, L.F("Przywrócono: {0}", p.Label), p.File, p.Size);
        }
        foreach (var r in m.Roles)
        {
            var bases = Path.Combine(folder, "bazy");
            Directory.CreateDirectory(bases);
            File.Copy(Path.Combine(root, r.File), Path.Combine(bases, r.File), overwrite: false);
        }
    }

    /// <summary>Folder bind wewnątrz katalogu projektu wraca na swoje miejsce; spoza niego - do <c>foldery/</c>.</summary>
    static string BindTarget(AppManifest m, string bind, string project, string folder, string? tar)
    {
        var work = m.WorkDir.TrimEnd('/');
        var inside = work.Length > 0 && bind.StartsWith(work + "/", StringComparison.Ordinal);
        var target = work.Length > 0 && bind == work ? project
            : inside ? Path.GetFullPath(Path.Combine(project, bind[(work.Length + 1)..]))
            : Path.Combine(folder, "foldery", bind.Trim('/').Replace('/', '_'));
        if (inside && !target.StartsWith(project + "/", StringComparison.Ordinal)) throw new IOException(bind);
        // Pojedynczy plik (np. Caddyfile) leży w paczce pod swoją nazwą.
        return tar != null && AppManifest.TarFiles(tar) is [var only] && only == Path.GetFileName(bind)
            ? Path.GetDirectoryName(target)! : target;
    }

    static void Untar(string tar, string to, CancellationToken ct)
    {
        if (new FileInfo(tar).Length == 0) return;
        Directory.CreateDirectory(to);
        ExternalTool.Check("tar", new[] { "-xpf", tar, "-C", to, "--no-same-owner" }, ct);
    }

    static void AsNewApp(SyncJob job, AppManifest m, string root, string folder, string newProject, List<string> created,
        SyncResult result, CancellationToken ct, IProgress<string>? progress)
    {
        var volumes = m.Parts.Where(p => p.Kind == AppPartKind.Volume).Select(p => p.Path.Length > 0 ? p.Path : p.Name)
            .Concat(m.Parts.Where(p => p.Kind == AppPartKind.Sqlite && !p.InBind).Select(p => ComposeName(m, p.Name)))
            .Concat(m.Parts.Where(p => p.Kind is AppPartKind.Postgres or AppPartKind.MariaDb && p.DataVolume != null).Select(p => p.DataVolume!))
            .Distinct().ToList();
        // Wszystkie nazwy sprawdzone, zanim cokolwiek powstanie: nigdy nie piszemy do istniejącego wolumenu.
        var taken = volumes.Select(v => newProject + "_" + v)
            .Where(v => AppDbContainer.Exec(new[] { "volume", "exists", v }, null, null, ct, TimeSpan.FromMinutes(5)).Code == 0).ToList();
        if (taken.Count > 0) throw new IOException(L.F("Te wolumeny już istnieją: {0}. Podaj inną nazwę aplikacji.", string.Join(", ", taken)));
        // Aplikacja bez wolumenów: „compose up” pod jej nazwą podmieniłoby działające kontenery.
        if (Podman(ct, "ps", "-a", "-q", "--filter", "label=com.docker.compose.project=" + newProject).Trim().Length > 0)
            throw new IOException(L.F("Aplikacja {0} już istnieje na tym komputerze. Podaj inną nazwę.", newProject));

        var mounts = new Dictionary<string, string>();
        foreach (var v in volumes)
        {
            var name = newProject + "_" + v;
            Podman(ct, "volume", "create", "--label", "com.docker.compose.project=" + newProject, "--label", "com.docker.compose.volume=" + v, name);
            created.Add(name);
            mounts[v] = Podman(ct, "volume", "inspect", "--format", "{{.Mountpoint}}", name).Trim();
        }

        var project = Path.Combine(folder, ProjectFolder);
        Directory.CreateDirectory(project);
        foreach (var p in m.Parts.OrderBy(p => p.Kind == AppPartKind.Sqlite ? 1 : 0)) // SQLite po plikach (nadpisuje)
        {
            ct.ThrowIfCancellationRequested();
            var file = Path.Combine(root, p.File);
            switch (p.Kind)
            {
                case AppPartKind.Config: Untar(file, project, ct); break;
                case AppPartKind.Volume or AppPartKind.Bind:
                {
                    var to = p.Kind == AppPartKind.Volume ? mounts[p.Path.Length > 0 ? p.Path : p.Name] : BindTarget(m, p.Name, project, folder, file);
                    Directory.CreateDirectory(to);
                    Inside(ct, to, file, "tar");
                    if (p.NewFile != null) Inside(ct, to, Path.Combine(root, p.NewFile), "tar");
                    break;
                }
                case AppPartKind.Sqlite:
                {
                    var owner = (p.Owner ?? "0 0 600").Split(' ');
                    string to;
                    if (p.InBind)
                    {
                        var bind = m.Parts.FirstOrDefault(b => b.Kind == AppPartKind.Bind && b.Name == p.Name);
                        to = BindTarget(m, p.Name, project, folder, bind != null ? Path.Combine(root, bind.File) : null);
                        Directory.CreateDirectory(to);
                    }
                    else to = mounts[ComposeName(m, p.Name)];
                    Inside(ct, to, file, "plik", p.Path, owner[0], owner[1], owner.Length > 2 ? owner[2] : "600");
                    break;
                }
                default: continue;
            }
            SyncBackups.Log(result, L.F("Przywrócono: {0}", p.Label), p.File, p.Size);
        }

        int n = 0;
        var later = new List<string>();
        foreach (var server in m.Parts.Where(p => p.Kind is AppPartKind.Postgres or AppPartKind.MariaDb).GroupBy(p => (p.Kind, p.Service)))
        {
            var (kind, service) = server.Key;
            var first = server.First();
            if (first.DataVolume == null || first.DataPath == null)
                throw new IOException(L.F("Bazy {0} nie da się przywrócić automatycznie, bo trzyma dane poza wolumenem. Wybierz „Tylko pliki do folderu” i wczytaj ją ręcznie.", service));
            progress?.Report(L.F("Przywracanie bazy {0}…", service));
            var image = AppTrialRestore.Image(m, service, ct) ?? throw new IOException(L.F("Brak obrazu bazy usługi {0} na tym komputerze.", service));
            var roles = m.Roles.FirstOrDefault(r => r.Kind == kind && r.Service == service);
            var rootPassword = kind == AppPartKind.MariaDb ? EnvValue(project, "MARIADB_ROOT_PASSWORD", "MYSQL_ROOT_PASSWORD") : null;
            if (kind == AppPartKind.MariaDb && rootPassword == null)
            {
                var warning = L.F("Hasło root bazy {0}: nie ma go w plikach .env, więc nowa baza dostała losowe. Ustaw je od nowa, zanim włączysz kopię tej aplikacji.", service);
                later.Add(warning);
                result.SafetyMessages.Add(warning);
                SyncBackups.Log(result, warning, service);
            }
            using var db = AppDbContainer.Start(kind, image, $"e3k-przywracanie-{job.Id}-{++n}", roles?.User is { Length: > 0 } u ? u : first.User,
                job.Id, (newProject + "_" + first.DataVolume, first.DataPath), first.DataDir, rootPassword, ct);
            db.WaitReady();
            if (roles != null)
                foreach (var warning in db.LoadRoles(Path.Combine(root, roles.File)))
                    SyncBackups.Log(result, L.F("Uwaga przy kontach użytkowników bazy: {0}", warning), service);
            foreach (var p in server)
            {
                db.LoadDatabase(p.Name, Path.Combine(root, p.File));
                var rows = db.CountRows(p.Name);
                if (p.Rows != null && p.Rows.Any(t => !rows.TryGetValue(t.Key, out var got) || got != t.Value))
                    throw new IOException(L.F("Przywrócona baza {0} różni się od kopii.", p.Name));
                SyncBackups.Log(result, L.F("Przywrócono: {0}", p.Label), p.File, p.Size);
            }
            db.Stop();
        }
        WriteInstructions(m, folder, newProject, created, later, result);
    }

    static string ComposeName(AppManifest m, string volume) =>
        m.Parts.FirstOrDefault(p => p.Kind == AppPartKind.Volume && p.Name == volume)?.Path is { Length: > 0 } c ? c
        : volume.StartsWith(m.Project + "_", StringComparison.Ordinal) ? volume[(m.Project.Length + 1)..] : volume;

    static string Podman(CancellationToken ct, params string[] args)
    {
        var (code, output) = AppDbContainer.Exec(args, null, null, ct, TimeSpan.FromMinutes(5));
        return code == 0 ? output : throw new IOException(L.F("podman {0} zakończył się kodem {1}: {2}", args[0], code, ResticBackup.LastLine(output)));
    }

    // Rozpakowanie i zapis w przestrzeni nazw Podmana (właściciele jak w kontenerze), zamknięte w folderze celu
    // (chroot): dowiązanie z kopii nie wyprowadzi zapisu na inne pliki.
    // i18n: bez tłumaczenia
    const string InsideScript = """
        import os, sys, tarfile, shutil
        folder, what = sys.argv[1], sys.argv[2]
        os.chroot(folder)
        os.chdir("/")
        if what == "tar":
            with tarfile.open(fileobj=sys.stdin.buffer, mode="r|") as t:
                extra = {"filter": "fully_trusted"} if hasattr(tarfile, "data_filter") else {}
                t.extractall("/", numeric_owner=True, **extra)
        else:
            name, uid, gid, mode = sys.argv[3], int(sys.argv[4]), int(sys.argv[5]), int(sys.argv[6], 8)
            target = os.path.join("/", name)
            os.makedirs(os.path.dirname(target), exist_ok=True)
            for suffix in ("", "-wal", "-shm", "-journal"):
                if os.path.lexists(target + suffix):
                    os.remove(target + suffix)
            with open(target, "xb") as f:
                shutil.copyfileobj(sys.stdin.buffer, f)
            os.chown(target, uid, gid)
            os.chmod(target, mode)
        """;

    static void Inside(CancellationToken ct, string folder, string input, string what, params string[] args)
    {
        if (what == "tar" && new FileInfo(input).Length == 0) return;
        var (code, output) = AppDbContainer.Exec(new[] { "unshare", "python3", "-I", "-c", InsideScript, folder, what }.Concat(args), input, null, ct, TimeSpan.FromHours(6));
        if (code != 0) throw new IOException(L.F("Nie udało się zapisać danych w {0}: {1}", folder, ResticBackup.LastLine(output)));
    }

    /// <summary>Wartość z przywróconych plików <c>.env</c> i <c>*.env</c> (tylko dla hasła root nowego serwera MariaDB).</summary>
    static string? EnvValue(string project, params string[] names)
    {
        foreach (var file in Directory.EnumerateFiles(project, "*.env", new EnumerationOptions { AttributesToSkip = 0 }).OrderBy(f => f.Length))
        foreach (var line in File.ReadLines(file))
        {
            var kv = line.Split('=', 2);
            if (kv.Length == 2 && names.Contains(kv[0].Trim()) && kv[1].Trim().Trim('"', '\'') is { Length: > 0 } value) return value;
        }
        return null;
    }

    [GeneratedRegex(@"^\s+name\s*:|external\s*:\s*true|^\s*container_name\s*:")]
    private static partial Regex FixedName();

    /// <summary>Jedna rzecz do poprawienia przed uruchomieniem: krótko do okna i ze wskazówką do instrukcji.</summary>
    internal sealed record Fix(string Title, string How);

    /// <summary>Instrukcja uruchomienia w folderze przywróconej aplikacji.</summary>
    public static string InstructionsFile(string folder) => Path.Combine(folder, L.T("JAK-URUCHOMIC.txt"));

    /// <summary>
    /// Ustawienia, które prowadzą do danych pierwotnej aplikacji: foldery z pełną ścieżką i stałe nazwy. Nowa
    /// aplikacja używałaby ich razem z działającą.
    /// </summary>
    internal static List<Fix> Fixes(AppManifest m, string folder)
    {
        var project = Path.Combine(folder, ProjectFolder);
        var fixes = new List<Fix>();
        var dotenv = Path.Combine(project, ".env");
        var env = ComposeFolders.Env(File.Exists(dotenv) ? File.ReadAllText(dotenv) : "");
        foreach (var name in ComposeFiles(m, project))
        {
            var content = File.ReadAllText(Path.Combine(project, name));
            var lines = content.Split('\n').Select((text, i) => (text, number: i + 1)).Where(l => FixedName().IsMatch(l.text)).Select(l => l.number).ToList();
            if (lines.Count > 0)
                fixes.Add(new(L.F("Stałe nazwy w pliku {0}", name),
                    L.F("Wiersze: {0}. Usuń je albo wpisz w nich inne nazwy.", string.Join(", ", lines))));
            foreach (var f in ComposeFolders.Find(content, env))
            {
                if (!f.Known)
                {
                    fixes.Add(new(L.F("Folder {0}", f.Path), L.F("Zmiennej {0} nie ma w pliku .env. Dopisz ją i podaj nowy, pusty folder.", f.Variable ?? f.Path)));
                    continue;
                }
                var copy = CopyOf(m, f.Path, project, folder);
                var target = copy != null ? L.F("Podaj folder z kopii: {0}", copy) : L.T("Podaj nowy, pusty folder.");
                fixes.Add(new(L.F("Folder {0}", f.Path),
                    (f.Variable != null ? L.F("Ustawia go zmienna {0} w pliku .env.", f.Variable) : L.F("Jest wpisany w pliku {0}.", name)) + " " + target));
            }
        }
        return fixes.DistinctBy(f => f.Title).ToList();
    }

    /// <summary>Pliki compose tej aplikacji; starsza kopia ich nie wymienia, wtedy wszystkie z głównego katalogu.</summary>
    static List<string> ComposeFiles(AppManifest m, string project)
    {
        if (!Directory.Exists(project)) return new();
        var known = m.ComposeFiles.Where(f => File.Exists(Path.Combine(project, f))).ToList();
        return known.Count > 0 ? known
            : Directory.EnumerateFiles(project, "*.y*ml").Select(f => Path.GetFileName(f)).Where(f => f.Contains("compose")).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Gdzie leży przywrócona zawartość folderu albo null, gdy nie było go w kopii.</summary>
    static string? CopyOf(AppManifest m, string path, string project, string folder)
    {
        if (path.StartsWith('~') && m.Host.Length == 0) path = KnownPaths.Profile + path[1..];
        path = path.TrimEnd('/');
        if (!m.Parts.Any(p => p.Kind == AppPartKind.Bind && p.Name.TrimEnd('/') == path)) return null;
        var copy = BindTarget(m, path, project, folder, null);
        return Path.Exists(copy) ? copy : null;
    }

    internal static string Instructions(AppManifest m, string folder, string newProject, IReadOnlyList<string> volumes, IReadOnlyList<Fix> fixes, IReadOnlyList<string> later)
    {
        var project = Path.Combine(folder, ProjectFolder);
        // Kopia mówi, z których plików aplikacja wstała: samo „up” wzięłoby tylko plik o domyślnej nazwie.
        var files = m.ComposeFiles.Where(f => File.Exists(Path.Combine(project, f))).ToList();
        var compose = "podman compose" + (files.Any(f => f.Contains('/')) ? " --project-directory ." : "")
            + string.Concat(files.Select(f => " -f " + SshCommand.ShellQuote(f))) + " -p " + newProject;
        var text = new StringBuilder();
        int step = 0;
        void Step(string title) => text.AppendLine().AppendLine($"{++step}. {title}").AppendLine();

        text.AppendLine(L.F("Aplikacja {0} przywrócona jako {1}. Kopia z {2}.", m.Project, newProject, m.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        text.AppendLine(L.T("Nie jest jeszcze uruchomiona, a pierwotna aplikacja została bez zmian."));
        if (fixes.Count > 0)
        {
            Step(L.T("Popraw ustawienia"));
            text.AppendLine(L.T("Prowadzą do danych pierwotnej aplikacji. Bez poprawek obie będą używać tych samych plików."));
            foreach (var f in fixes) text.AppendLine().AppendLine("- " + f.Title).AppendLine("  " + f.How);
        }
        Step(L.T("Zatrzymaj pierwotną aplikację, jeśli działa"));
        text.AppendLine(L.T("Obie mają te same porty, hasła i adres w sieci (np. Tailscale), więc dwie naraz będą sobie przeszkadzać."));
        Step(L.T("Uruchom przywróconą"));
        text.AppendLine("  cd " + SshCommand.ShellQuote(project));
        text.AppendLine($"  {compose} up -d");
        if (later.Count > 0)
        {
            Step(L.T("Po uruchomieniu"));
            foreach (var l in later) text.AppendLine("- " + l);
        }
        text.AppendLine().AppendLine(L.T("Gdy przywrócona aplikacja nie będzie już potrzebna (te polecenia kasują ją razem z danymi):")).AppendLine();
        text.AppendLine("  cd " + SshCommand.ShellQuote(project));
        text.AppendLine($"  {compose} down");
        if (volumes.Count > 0) text.AppendLine("  podman volume rm " + string.Join(' ', volumes));
        text.AppendLine("  cd");
        text.AppendLine("  podman unshare rm -rf " + SshCommand.ShellQuote(folder));
        return text.ToString();
    }

    static void WriteInstructions(AppManifest m, string folder, string newProject, IReadOnlyList<string> volumes, IReadOnlyList<string> later, SyncResult result)
    {
        var fixes = Fixes(m, folder);
        foreach (var f in fixes)
        {
            result.SafetyMessages.Add(f.Title);
            SyncBackups.Log(result, f.Title + ". " + f.How, folder);
        }
        var file = InstructionsFile(folder);
        File.WriteAllText(file, Instructions(m, folder, newProject, volumes, fixes, later));
        SyncBackups.Log(result, L.F("Jak uruchomić: {0}", file), file);
    }
}
