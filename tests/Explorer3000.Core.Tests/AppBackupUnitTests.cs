using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Kopia aplikacji bez Podmana: odczyt wyjścia pomocnika i wykrywanie nagłego spadku danych.</summary>
public sealed class AppBackupUnitTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-kopia-aplikacji-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Discovery_output_is_parsed_and_databases_recognized()
    {
        var p = Assert.Single(AppDiscovery.ParseProjects("e3k-cos\nprojekt\tsklep\t1\t2\t/home/x y/sklep\nsmieci\tbez\tpol\n"));
        Assert.Equal(new AppProject("sklep", 1, 2, "/home/x y/sklep"), p);

        const char us = '\x1f', rs = '\x1e';
        var info = AppDiscovery.Parse("sklep", string.Join("\n",
            $"kontener\tdb\tdocker.io/library/postgres:17\tsha256:a\trunning\t\t/p\t/p/compose.yaml\tvolume{us}sklep_pgdata{us}/var/lib/postgresql/data{rs}\tPATH,POSTGRES_PASSWORD,\t",
            $"kontener\tbaza\tktos/wlasny-obraz\t\texited\t\t/p\t\t\tMARIADB_ROOT_PASSWORD,MARIADB_VERSION,\thaslo,",
            "kontener\tcache\tredis:7\t\trunning\t\t/p\t\t\t\t",
            "wolumen\tsklep_pgdata\tpgdata"));
        Assert.Equal("/p/compose.yaml", info.Containers[0].ConfigFiles);
        Assert.Equal(new AppPartKind?[] { AppPartKind.Postgres, AppPartKind.MariaDb, null }, info.Containers.Select(c => c.Database));
        Assert.Equal("sklep_pgdata", Assert.Single(info.Containers[0].Mounts).Source);
        Assert.Equal("pgdata", Assert.Single(info.Volumes).ComposeName);
    }

    [Fact]
    public void Sudden_drop_is_an_emptied_table_a_halved_dump_or_lost_files()
    {
        AppManifest Make(long rows, long size, int files) => new()
        {
            Project = "sklep",
            Parts =
            {
                new AppManifestPart { Kind = AppPartKind.Postgres, Service = "db", Name = "sklep", Size = size, Rows = new() { ["public.zamowienia"] = rows, ["public.pusta"] = 0 } },
                new AppManifestPart { Kind = AppPartKind.Volume, Name = "sklep_pliki", Path = "pliki", Size = 100, Files = files },
            },
        };
        var before = Make(500, 100_000, 10);
        Assert.Empty(AppManifest.Drops(null, before));
        Assert.Empty(AppManifest.Drops(before, Make(1, 60_000, 8))); // zwykłe zmiany
        var drops = AppManifest.Drops(before, Make(0, 1_000, 2));
        Assert.Equal(3, drops.Count);
        Assert.Contains(drops, d => d.Contains("public.zamowienia"));

        // Inny projekt (zmienione zadanie) nie jest porównywany, część usunięta z zadania też nie.
        var other = Make(0, 1, 0);
        other.Project = "inny";
        Assert.Empty(AppManifest.Drops(before, other));
        Assert.Empty(AppManifest.Drops(before, new AppManifest { Project = "sklep" }));

        // Kolejka albo sesje: raz przyjęta pusta tabela nie wstrzymuje kopii co noc.
        var state = new AppBackupState { Accepted = before, Pending = Make(0, 100_000, 10) };
        Assert.Single(AppManifest.Drops(state.Accepted, state.Pending, state.SometimesEmpty));
        state.Accept(state.Pending);
        state.Accept(before);
        Assert.Empty(AppManifest.Drops(state.Accepted, Make(0, 100_000, 10), state.SometimesEmpty));
        Assert.Single(AppManifest.Drops(state.Accepted, Make(0, 1_000, 10), state.SometimesEmpty)); // zrzut o połowę mniejszy dalej tak
    }

    static ComposeFolder Direct(string path) => new(path, null, true);

    [Fact]
    public void Compose_with_host_folders_is_noticed()
    {
        const string compose = """
            x-wspolne: &wspolne
              - /srv/wspolne:/wspolne
            services:
              app:
                volumes:
                  - ./uploads:/uploads
                  - pliki:/data
                  - /srv/dane:/dane:ro
                  - "~/zdjęcia:/foto"
                  - /mnt/moje dane:/moje   # ze spacją
                  # - /srv/stare:/stare
                  - /var/run/podman.sock:/var/run/docker.sock
                  - /etc/localtime:/etc/localtime:ro
                  - /dev/dri:/dev/dri
                  - type: bind
                    source: /mnt/dysk/filmy
                    target: /filmy
                  - {type: bind, source: "/srv/w-wierszu", target: /w}
                  - ${DANE}/muzyka:/muzyka
                  - "${INNE:-/srv/inne}:/inne"
                  - ${BRAK}/x:/x
                ports:
                  - "8080:80"
                  - "${PORT}:81"
                command: ["/app/start"]
              drugi:
                volumes: ["/srv/lista:/lista", "${WZGLEDNY:-./tu}:/tu", nazwa:/n]
            volumes:
              pliki:
              zewnetrzny:
                driver_opts: 
                  o: bind
                  device: /srv/wolumen
            """;
        var env = ComposeFolders.Env("# hasła\nexport DANE='/srv/z-env' \nPORT=8080 # port\nPUSTA=\n");
        Assert.Equal(new[]
        {
            Direct("/srv/wspolne"), Direct("/srv/dane"), Direct("~/zdjęcia"), Direct("/mnt/moje dane"), Direct("/mnt/dysk/filmy"), Direct("/srv/w-wierszu"),
            new("/srv/z-env/muzyka", "DANE", true), new("/srv/inne", "INNE", true), new("${BRAK}/x", "BRAK", false),
            Direct("/srv/lista"), Direct("/srv/wolumen"),
        }, ComposeFolders.Find(compose, env));
    }

    /// <summary>
    /// Zgłoszenie z testów 3.0: przy tej aplikacji program ostrzegał przed 14 folderami, a żaden nie był wspólny.
    /// Domyślne ścieżki są względne (po przywróceniu prowadzą do nowego folderu), a reszta to argumenty poleceń.
    /// </summary>
    const string RelativeDefaults = """
        services:
          app:
            volumes:
              - ${APP_CERT_DIR:-./deploy/cert}:/run/app/cert:ro
              - ${APP_TLS_FILE:-./deploy/tls/app.crt}:/run/app/app.crt:ro
              - ${APP_BACKUP_DIR:-./backups}:/backups
          atrapa:
            command:
              - /mock
              - --cert
              - /run/app/cert/mock-server.crt
            volumes:
              - /dane-bez-nazwy
        """;

    [Fact]
    public void Relative_defaults_and_command_arguments_are_not_host_folders()
    {
        Assert.Empty(ComposeFolders.Find(RelativeDefaults, new Dictionary<string, string>()));
        // Ta sama zmienna z pełną ścieżką w .env to już folder działającej aplikacji.
        Assert.Equal(new ComposeFolder("/mnt/dysk/kopie", "APP_BACKUP_DIR", true),
            Assert.Single(ComposeFolders.Find(RelativeDefaults, ComposeFolders.Env("APP_BACKUP_DIR=/mnt/dysk/kopie"))));
    }

    [Theory]
    [InlineData("$A/x", "/a/x", false)]
    [InlineData("${A}/x", "/a/x", false)]
    [InlineData("${PUSTA:-d}|${PUSTA-d}", "d|", false)]
    [InlineData("${NIE:-${A}/y}", "/a/y", false)]
    [InlineData("${NIE:-${TEZ_NIE}}", "", true)]
    [InlineData("${NIE:?podaj}", "", true)]
    [InlineData("${A:+inna}${NIE:+inna}", "inna", false)]
    [InlineData("$$A i 5$", "$A i 5$", false)]
    [InlineData("${PETLA}", null, false)]
    public void Variables_are_filled_in_like_compose_does(string text, string? expected, bool missing)
    {
        var env = new Dictionary<string, string> { ["A"] = "/a", ["PUSTA"] = "", ["PETLA"] = "${PETLA}" };
        var got = ComposeFolders.Expand(text, env, out var lost);
        Assert.Equal(missing, lost);
        if (expected != null) Assert.Equal(expected, got);
    }

    [Fact]
    public void Used_compose_files_are_remembered_relative_to_the_project()
    {
        Assert.Equal(new[] { "docker-compose.yml", "deploy/siec.yml", "x.yml" }, ComposeFolders.Used("/srv/app/", "/srv/app/docker-compose.yml,/srv/app/deploy/siec.yml,./x.yml"));
        Assert.Empty(ComposeFolders.Used("/srv/app", "/srv/app/compose.yaml,/srv/wspolne/siec.yml"));
        Assert.Empty(ComposeFolders.Used("/srv/app", "../compose.yaml"));
        Assert.Empty(ComposeFolders.Used("/srv/app", ""));
    }

    AppManifest Restored(string compose, string env, params string[] files)
    {
        var project = Path.Combine(_dir, AppRestore.ProjectFolder);
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "docker-compose.yml"), compose);
        File.WriteAllText(Path.Combine(project, ".env"), env);
        foreach (var f in files) File.WriteAllText(Path.Combine(project, f), "services:\n");
        return new AppManifest { Project = "sklep", WorkDir = "/srv/sklep", ComposeFiles = [.. files.Prepend("docker-compose.yml")] };
    }

    [Fact]
    public void Restored_app_with_its_own_folders_needs_no_fixes()
    {
        var m = Restored(RelativeDefaults, "HASLO=tajne\n", "docker-compose.siec.yml");
        Assert.Empty(AppRestore.Fixes(m, _dir));
        var text = AppRestore.Instructions(m, _dir, "sklep-2", ["sklep-2_dane"], [], []);
        // Wszystkie pliki, z których aplikacja wstała, a nie tylko ten o domyślnej nazwie.
        Assert.Contains("podman compose -f 'docker-compose.yml' -f 'docker-compose.siec.yml' -p sklep-2 up -d", text);
        Assert.Contains("podman volume rm sklep-2_dane", text);
        Assert.DoesNotContain(L.T("Popraw ustawienia"), text);
        Assert.DoesNotContain("tajne", text);
    }

    [Fact]
    public void Each_shared_folder_is_a_separate_fix_with_a_place_and_a_new_value()
    {
        var m = Restored("""
            services:
              db:
                container_name: sklep-db
              app:
                volumes:
                  - ${KOPIE:-./backups}:/backups
                  - /srv/zdjecia:/foto
                  - ${BRAK}:/x
            """, "KOPIE=/mnt/dysk/kopie\nHASLO=tajne\n");
        m.Parts.Add(new AppManifestPart { Kind = AppPartKind.Bind, Name = "/srv/zdjecia" });
        var copy = Path.Combine(_dir, "foldery", "srv_zdjecia");
        Directory.CreateDirectory(copy);

        var fixes = AppRestore.Fixes(m, _dir);
        Assert.Equal(new[] { L.F("Stałe nazwy w pliku {0}", "docker-compose.yml"), L.F("Folder {0}", "/mnt/dysk/kopie"), L.F("Folder {0}", "/srv/zdjecia"), L.F("Folder {0}", "${BRAK}") },
            fixes.Select(f => f.Title));
        Assert.Contains("3", fixes[0].How);
        Assert.Contains("KOPIE", fixes[1].How);
        Assert.Contains("docker-compose.yml", fixes[2].How);
        Assert.Contains(copy, fixes[2].How);
        Assert.Contains("BRAK", fixes[3].How);
        var text = AppRestore.Instructions(m, _dir, "sklep-2", [], fixes, ["po starcie"]);
        Assert.All(fixes, f => Assert.Contains("\n- " + f.Title + "\n", text.Replace("\r", "")));
        Assert.Contains("- po starcie", text);
        Assert.DoesNotContain("tajne", text);
        Assert.All(text.Split('\n'), line => Assert.True(line.Length < 200, line));
    }

    [Fact]
    public void Manifest_survives_a_round_trip()
    {
        var m = new AppManifest { Project = "sklep", WorkDir = "/p", Parts = { new AppManifestPart { Kind = AppPartKind.Sqlite, Name = "v", Path = "a/b.db", Owner = "1000 1000 644", Sha256 = "00" } } };
        var back = AppManifest.Parse(m.ToJson())!;
        Assert.Equal(("/p", "1000 1000 644"), (back.WorkDir, back.Parts[0].Owner));
        Assert.Equal(m.Parts[0].Key, back.Parts[0].Key);
    }

    static AppContainer Container(string service, string image, string[]? env = null, params AppMount[] mounts) =>
        new(service, image, "", "running", "", "/p", mounts, env ?? [], []);

    /// <summary>Aplikacja dostaje hasło bazy tak samo jak serwer: sama zmienna nie robi z niej drugiej bazy.</summary>
    [Fact]
    public void App_that_only_knows_the_password_is_not_a_database()
    {
        Assert.Null(Container("app", "docker.io/ktos/aplikacja:1", ["POSTGRES_PASSWORD", "POSTGRES_HOST"]).Database);
        Assert.Null(Container("app", "docker.io/ktos/aplikacja:1", ["MYSQL_ROOT_PASSWORD"]).Database);
        Assert.Equal(AppPartKind.Postgres, Container("db", "docker.io/library/postgres:17").Database);
        Assert.Equal(AppPartKind.Postgres, Container("db", "ktos/wlasny", ["POSTGRES_PASSWORD", "PGDATA"]).Database);
        Assert.Equal(AppPartKind.Postgres, Container("db", "ktos/wlasny", ["POSTGRES_PASSWORD"], new AppMount("volume", "v", "/var/lib/postgresql/data")).Database);
        Assert.Equal(AppPartKind.MariaDb, Container("db", "ktos/wlasny", ["MARIADB_ROOT_PASSWORD", "MARIADB_VERSION"]).Database);
    }

    /// <summary>Wolumen bez etykiety compose był pomijany bez słowa, a są w nim dane aplikacji.</summary>
    [Fact]
    public void Volumes_without_a_compose_label_are_on_the_list()
    {
        var unnamed = new string('a', 64);
        var info = AppDiscovery.Parse("sklep", string.Join("\n",
            "kontener\tapp\tktos/app\t\trunning\t\t/p\t\tvolume\x1fsklep_pliki\x1f/dane\x1evolume\x1f" + unnamed + "\x1f/tmp/x\x1e\t\t",
            "kontener\tcache\tredis:7\t\trunning\t\t/p\t\tvolume\x1fsklep_redis\x1f/data\x1e\t\t",
            "wolumen\tsklep_pliki\t",
            "wolumen\tsklep_redis\tredis",
            "wolumen\tobcy\t"));
        Assert.Equal(["sklep_pliki=pliki", "sklep_redis=redis", "obcy="], info.Volumes.Select(v => v.Name + "=" + v.ComposeName));

        var parts = AppDiscovery.Volumes(info, new HashSet<string>()).ToList();
        Assert.Equal([("sklep_pliki", true), ("sklep_redis", false), ("obcy", true)], parts.Select(p => (p.Part.Name, p.Selected)));
        Assert.Contains("app", parts[0].Label);
        Assert.NotNull(parts[1].Note); // pamięć podręczna: widać, dlaczego odznaczona

        // O danych w wolumenie bez nazwy trzeba powiedzieć, bo nie da się ich wskazać w zadaniu.
        Assert.Contains("/tmp/x", Assert.Single(AppDiscovery.Anonymous(info, new HashSet<string>())));
    }
}
