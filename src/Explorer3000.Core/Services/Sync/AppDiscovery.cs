using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

public sealed record AppProject(string Name, int Running, int Total, string WorkDir);

public sealed record AppMount(string Type, string Source, string Destination);

public sealed record AppContainer(string Service, string Image, string Digest, string State, string User, string WorkDir,
    IReadOnlyList<AppMount> Mounts, IReadOnlyList<string> EnvNames, IReadOnlyList<string> Secrets)
{
    /// <summary>Pliki compose, z których aplikacja wstała (etykieta <c>config_files</c>), rozdzielone przecinkami.</summary>
    public string ConfigFiles { get; init; } = "";

    public AppPartKind? Database
    {
        get
        {
            var name = Image.Split('@')[0];
            name = name[(name.LastIndexOf('/') + 1)..].Split(':')[0].ToLowerInvariant();
            if (name is "postgres" or "postgresql" or "postgis" or "pgvector" or "timescaledb") return AppPartKind.Postgres;
            if (name is "mariadb" or "mysql" or "percona") return AppPartKind.MariaDb;
            // Obraz o innej nazwie: hasło serwera w zmiennych i do tego ślad samego serwera (zmienna z obrazu albo jego
            // folder danych). Samo hasło nie wystarczy - aplikacja, która się z bazą łączy, dostaje je tak samo.
            if (EnvNames.Any(e => e is "POSTGRES_PASSWORD" or "POSTGRES_PASSWORD_FILE" or "POSTGRES_HOST_AUTH_METHOD")
                && (EnvNames.Any(e => e is "PGDATA" or "PG_MAJOR") || Mounts.Any(m => AppDiscovery.IsDataPath(AppPartKind.Postgres, m.Destination))))
                return AppPartKind.Postgres;
            if (EnvNames.Any(e => e.EndsWith("_ROOT_PASSWORD", StringComparison.Ordinal) && (e.StartsWith("MARIADB") || e.StartsWith("MYSQL")))
                && (EnvNames.Any(e => e is "MARIADB_VERSION" or "MYSQL_VERSION" or "MYSQL_MAJOR") || Mounts.Any(m => AppDiscovery.IsDataPath(AppPartKind.MariaDb, m.Destination))))
                return AppPartKind.MariaDb;
            return null;
        }
    }

    public bool IsCache => Image.Contains("redis", StringComparison.OrdinalIgnoreCase) || Image.Contains("valkey", StringComparison.OrdinalIgnoreCase)
                           || Image.Contains("memcached", StringComparison.OrdinalIgnoreCase);
}

/// <param name="ComposeName">Nazwa z pliku compose; pusta, gdy jej nie znamy (np. wolumen „external”).</param>
public sealed record AppVolume(string Name, string ComposeName)
{
    /// <summary>Nazwa wolumenu w przywracanej aplikacji.</summary>
    public string Key => ComposeName.Length > 0 ? ComposeName : Name;

    /// <summary>Wolumen bez nazwy (z VOLUME w obrazie albo „- /data” w compose): 64 znaki szesnastkowe.</summary>
    public static bool IsAnonymous(string name) => name.Length == 64 && name.All(char.IsAsciiHexDigitLower);
}

/// <summary>Projekt compose widziany przez pomocnika. Wartości zmiennych środowiska nie są czytane (poza nazwami).</summary>
public sealed record AppInfo(string Project, IReadOnlyList<AppContainer> Containers, IReadOnlyList<AppVolume> Volumes)
{
    public IEnumerable<string> Services => Containers.Select(c => c.Service).Distinct().Order();
}

/// <summary>Część proponowana w kreatorze: czy zaznaczona i dlaczego nie.</summary>
public sealed record AppSuggestion(AppPart Part, bool Selected, string Label, string? Note = null);

/// <summary>Wynik wykrywania. <c>Notes</c> to wyjaśnienia (nic nie trzeba robić), <c>Warnings</c> - czego zabraknie w kopii.</summary>
public sealed record AppSuggestions(List<AppSuggestion> Parts, List<string> Warnings, List<string> Notes);

public static class AppDiscovery
{
    public static List<AppProject> ParseProjects(string output) => Rows(output, "projekt", 4)
        .Select(f => new AppProject(f[0], int.Parse(f[1]), int.Parse(f[2]), f[3])).ToList();

    public static AppInfo Parse(string project, string output)
    {
        var containers = Rows(output, "kontener", 10).Select(f => new AppContainer(f[0], f[1], f[2], f[3], f[4], f[5],
            f[7].Split('\x1e', StringSplitOptions.RemoveEmptyEntries).Select(m => m.Split('\x1f'))
                .Where(m => m.Length == 3).Select(m => new AppMount(m[0], m[1], m[2])).ToList(),
            f[8].Split(',', StringSplitOptions.RemoveEmptyEntries), f[9].Split(',', StringSplitOptions.RemoveEmptyEntries)) { ConfigFiles = f[6] }).ToList();
        var volumes = Rows(output, "wolumen", 2).Select(f => new AppVolume(f[0], f[1])).ToList();
        // Bez etykiety compose (założony ręcznie, przeniesiony z innego komputera): compose nazywa wolumeny
        // „projekt_nazwa”, więc nazwa jest w środku. Dwa wolumeny nie mogą dostać tej samej.
        var taken = volumes.Select(v => v.Key).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < volumes.Count; i++)
        {
            var (name, compose) = (volumes[i].Name, volumes[i].ComposeName);
            if (compose.Length == 0 && name.StartsWith(project + "_", StringComparison.Ordinal) && name[(project.Length + 1)..] is { Length: > 0 } inner && taken.Add(inner))
                volumes[i] = new AppVolume(name, inner);
        }
        return new AppInfo(project, containers, volumes);
    }

    static IEnumerable<string[]> Rows(string output, string kind, int fields) => output.Split('\n')
        .Where(l => l.StartsWith(kind + "\t", StringComparison.Ordinal))
        .Select(l => l.Split('\t')[1..])
        .Where(f => f.Length >= fields);

    public static List<AppProject> Projects(AppHost host, CancellationToken ct = default) =>
        ParseProjects(host.Require(ct, "projekty").Stdout);

    public static AppInfo Project(AppHost host, string project, CancellationToken ct = default) =>
        Parse(project, host.Require(ct, "wykryj", project).Stdout);

    /// <summary>Pliki SQLite w wolumenach i folderach projektu: (w folderze bind, wolumen albo folder, ścieżka).</summary>
    public static List<(bool InBind, string Name, string Path)> Sqlite(AppHost host, string project, CancellationToken ct = default) =>
        Rows(host.Require(ct, "sqlite-szukaj", project).Stdout, "sqlite", 3)
            .Select(f => (f[0] == "bind", f[1], f[2])).Distinct().ToList();

    /// <summary>Wynik polecenia „bazy”.</summary>
    internal static string[] Databases(HelperResult r) => r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Folder, w którym serwer bazy trzyma dane (ten wolumen nie jest kopiowany jako pliki).</summary>
    internal static bool IsDataPath(AppPartKind db, string destination) => db == AppPartKind.Postgres
        ? destination.TrimEnd('/').StartsWith("/var/lib/postgresql", StringComparison.Ordinal)
        : destination.TrimEnd('/') == "/var/lib/mysql";

    /// <summary>Systemowe podłączenia, które nie są danymi aplikacji.</summary>
    static bool IsSystemBind(string source) => source.EndsWith(".sock", StringComparison.Ordinal)
        || source is "/etc/localtime" or "/etc/timezone" or "/etc/hosts" or "/etc/resolv.conf"
        || source.StartsWith("/run/", StringComparison.Ordinal) || source.StartsWith("/var/run/", StringComparison.Ordinal)
        || source.StartsWith("/dev/", StringComparison.Ordinal) || source.StartsWith("/proc/", StringComparison.Ordinal) || source.StartsWith("/sys/", StringComparison.Ordinal);

    /// <summary>Propozycja części kopii: bazy, wolumeny, pliki SQLite, foldery i konfiguracja.</summary>
    public static AppSuggestions Suggest(AppHost host, AppInfo info, CancellationToken ct = default)
    {
        var parts = new List<AppSuggestion>();
        var warnings = new List<string>();
        var notes = new List<string>();
        var dataVolumes = new HashSet<string>(StringComparer.Ordinal);
        var dataBinds = new HashSet<string>(StringComparer.Ordinal);
        var workDir = info.Containers.Select(c => c.WorkDir).FirstOrDefault(w => w.Length > 0) ?? "";

        foreach (var c in info.Containers.GroupBy(c => c.Service).Select(g => g.First()))
        {
            if (c.Database is not { } db)
            {
                if (c.IsCache) notes.Add(L.F("Usługa {0} to pamięć podręczna (Redis, Valkey) - nie jest kopiowana.", c.Service));
                continue;
            }
            var data = c.Mounts.FirstOrDefault(m => IsDataPath(db, m.Destination));
            string? dataVolume = null;
            if (data != null)
            {
                if (data.Type == "volume") { dataVolumes.Add(data.Source); dataVolume = info.Volumes.FirstOrDefault(v => v.Name == data.Source)?.Key; }
                else dataBinds.Add(data.Source);
            }
            if (c.State != "running")
            {
                warnings.Add(L.F("Baza w usłudze {0} jest zatrzymana - uruchom aplikację, żeby wykryć jej bazy.", c.Service));
                continue;
            }
            var env = host.Require(ct, "zmienne", info.Project, c.Service).Stdout.Split('\n')
                .Select(l => l.Split('=', 2)).Where(l => l.Length == 2).ToDictionary(l => l[0], l => l[1]);
            var user = db == AppPartKind.Postgres ? env.GetValueOrDefault("POSTGRES_USER") is { Length: > 0 } u ? u : "postgres" : "";
            var r = host.Run(ct, "bazy", info.Project, c.Service, db == AppPartKind.Postgres ? "pg" : "maria", user);
            if (r.Code != 0)
            {
                warnings.Add(L.F("Nie udało się odczytać listy baz usługi {0}: {1}", c.Service, r.Why));
                continue;
            }
            var names = Databases(r);
            foreach (var name in names.OrderBy(n => db == AppPartKind.Postgres && n == "postgres")) // domyślna na końcu
            {
                // Pusta domyślna baza „postgres” obok właściwej: zaznaczona tylko, gdy jest jedyna.
                bool spare = db == AppPartKind.Postgres && name == "postgres" && names.Length > 1;
                parts.Add(new AppSuggestion(new AppPart { Kind = db, Service = c.Service, Name = name, User = user, DataPath = data?.Destination, DataVolume = dataVolume,
                        DataDir = env.GetValueOrDefault("PGDATA") },
                    !spare, L.F("Baza {0} „{1}” w usłudze {2}", db == AppPartKind.Postgres ? "PostgreSQL" : "MariaDB / MySQL", name, c.Service),
                    spare ? L.T("domyślna baza serwera, zwykle pusta") : null));
            }
        }

        parts.AddRange(Volumes(info, dataVolumes));
        notes.AddRange(Anonymous(info, dataVolumes));

        var binds = info.Containers.SelectMany(c => c.Mounts).Where(m => m.Type == "bind" && !dataBinds.Contains(m.Source))
            .Select(m => m.Source).Distinct().Order().ToList();
        foreach (var b in binds.Where(b => !IsSystemBind(b)))
        {
            bool inside = workDir.Length > 0 && b.StartsWith(workDir.TrimEnd('/') + "/", StringComparison.Ordinal);
            parts.Add(new AppSuggestion(new AppPart { Kind = AppPartKind.Bind, Name = b }, inside, L.F("Folder lub plik {0}", b),
                inside ? null : L.T("poza folderem aplikacji, duże dane lepiej skopiować osobnym zadaniem")));
        }

        foreach (var (inBind, name, path) in Sqlite(host, info.Project, ct))
        {
            if (!inBind && dataVolumes.Contains(name)) continue;
            parts.Add(new AppSuggestion(new AppPart { Kind = AppPartKind.Sqlite, Name = name, Path = path, InBind = inBind }, true,
                $"SQLite: {path} ({name})"));
        }

        parts.Add(new AppSuggestion(new AppPart { Kind = AppPartKind.Config }, true, L.T("Ustawienia aplikacji (pliki compose i .env)")));

        var secrets = info.Containers.SelectMany(c => c.Secrets).Distinct().ToList();
        if (secrets.Count > 0) warnings.Add(L.F("Haseł zapisanych w samym Podmanie (podman secret) nie ma w kopii: {0}", string.Join(", ", secrets)));
        return new(parts, warnings, notes);
    }

    /// <summary>Wolumeny z plikami; wolumen samej pamięci podręcznej jest na liście, ale odznaczony.</summary>
    internal static IEnumerable<AppSuggestion> Volumes(AppInfo info, IReadOnlySet<string> databases) =>
        from v in info.Volumes
        where !databases.Contains(v.Name)
        let users = info.Containers.Where(c => c.Mounts.Any(m => m.Type == "volume" && m.Source == v.Name)).ToList()
        let services = string.Join(", ", users.Select(c => c.Service).Distinct().Order())
        let cache = users.Count > 0 && users.All(c => c.IsCache)
        select new AppSuggestion(new AppPart { Kind = AppPartKind.Volume, Name = v.Name, Path = v.ComposeName }, !cache,
            services.Length > 0 ? L.F("Wolumen {0} w usłudze {1}", v.Name, services) : L.F("Wolumen {0}", v.Name),
            cache ? L.T("pamięć podręczna, nie trzeba jej kopiować") : null);

    /// <summary>Dane w wolumenach bez nazwy: compose zakłada je od nowa pod inną nazwą, więc nie da się ich wskazać w zadaniu.</summary>
    internal static IEnumerable<string> Anonymous(AppInfo info, IReadOnlySet<string> databases) =>
        from c in info.Containers
        where !c.IsCache
        from m in c.Mounts
        where m.Type == "volume" && AppVolume.IsAnonymous(m.Source) && !databases.Contains(m.Source)
        select L.F("Usługa {0} trzyma pliki z {1} w wolumenie bez nazwy - nie ma go w kopii. Gdy to ważne dane, nadaj mu nazwę w pliku compose.", c.Service, m.Destination);
}
