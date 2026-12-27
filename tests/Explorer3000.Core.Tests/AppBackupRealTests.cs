using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Kopia aplikacji w Podmanie na prawdziwych kontenerach (PostgreSQL, SQLite, wolumen, folder, konfiguracja). Projekt
/// powstaje przez <c>podman run</c> z etykietami compose. Bez rootless Podmana, restic albo pobranych obrazów testy
/// kończą się od razu (nic nie pobierają).
/// </summary>
[Collection("SyncState")]
public sealed class AppBackupRealTests : SyncTestBase, IDisposable
{
    const string Postgres = "docker.io/library/postgres:17-alpine", Alpine = "docker.io/library/alpine:3";

    readonly ISecretStore? _oldSecrets = SyncBackups.Secrets;
    readonly long _oldFree = AppBackup.MinFreeBytes;
    readonly string _project = "e3kt" + Guid.NewGuid().ToString("N")[..8];
    bool _created;

    public new void Dispose()
    {
        SyncBackups.Secrets = _oldSecrets;
        AppBackup.MinFreeBytes = _oldFree;
        if (_created)
        {
            Run("podman", "rm", "-f", "-v", _project + "-db-1", _project + "-app-1");
            foreach (var v in Run("podman", "volume", "ls", "-q", "--filter", "label=com.docker.compose.project=" + _project).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Run("podman", "volume", "rm", "-f", v);
            foreach (var v in Run("podman", "volume", "ls", "-q", "--filter", "label=com.docker.compose.project=" + _project + "-odtworzone").Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Run("podman", "volume", "rm", "-f", v);
            Run("podman", "unshare", "rm", "-rf", Root); // pliki z kontenerów mają innych właścicieli
        }
        base.Dispose();
    }

    static (int Code, string Out, string Err) Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            return (p.ExitCode, o.Result, e.Result);
        }
        catch (System.ComponentModel.Win32Exception) { return (127, "", ""); }
    }

    static string Sh(string exe, params string[] args)
    {
        var r = Run(exe, args);
        if (r.Code != 0) throw new Exception($"{exe} {string.Join(' ', args)}: {r.Err}");
        return r.Out;
    }

    static bool Available() => OperatingSystem.IsLinux() && Environment.UserName != "root"
        && Environment.GetEnvironmentVariable("EXPLORER3000_SKIP_REAL_TOOLS") != "1"
        && Run("restic", "version").Code == 0
        && Run("podman", "image", "exists", Postgres).Code == 0 && Run("podman", "image", "exists", Alpine).Code == 0;

    string Psql(string sql, string db = "shop") => Sh("podman", "exec", _project + "-db-1", "psql", "-XqAt", "-v", "ON_ERROR_STOP=1", "-U", "shop", "-d", db, "-c", sql);
    string App(string script) => Sh("podman", "exec", _project + "-app-1", "sh", "-c", script);

    string Volume(string v) => Sh("podman", "volume", "inspect", _project + "_" + v, "--format", "{{.Mountpoint}}").Trim();

    /// <summary>Projekt jak z compose: baza PostgreSQL, aplikacja z wolumenem (pliki i SQLite) i folderami w projekcie.</summary>
    string CreateProject()
    {
        _created = true;
        var dir = Dir("aplikacja ze spacją", 0);
        Directory.CreateDirectory(Path.Combine(dir, "conf"));
        Directory.CreateDirectory(Path.Combine(dir, "uploads"));
        File.WriteAllText(Path.Combine(dir, "compose.yaml"), "services:\n  db:\n    image: " + Postgres + "\n    env_file: .env\n  app:\n    image: " + Alpine + "\n    env_file:\n      - app.env\n");
        File.WriteAllText(Path.Combine(dir, ".env"), "POSTGRES_PASSWORD=sekret-z-env\n");
        File.WriteAllText(Path.Combine(dir, "app.env"), "API_KEY=klucz-z-app-env\n");
        File.WriteAllText(Path.Combine(dir, "conf", "Caddyfile"), ":80 {}\n");
        File.WriteAllText(Path.Combine(dir, "uploads", "zdjęcie z wakacji.txt"), "foto");
        foreach (var v in new[] { "pgdata", "files" })
            Sh("podman", "volume", "create", "--label", "com.docker.compose.project=" + _project, "--label", "com.docker.compose.volume=" + v, _project + "_" + v);
        string[] Labels(string service) => new[]
        {
            "--label", "com.docker.compose.project=" + _project, "--label", "com.docker.compose.service=" + service,
            "--label", "com.docker.compose.project.working_dir=" + dir, "--label", "com.docker.compose.project.config_files=" + dir + "/compose.yaml",
        };
        Sh("podman", new[] { "run", "-d", "--name", _project + "-db-1", "--network", "none", "-e", "POSTGRES_PASSWORD=sekret-z-env", "-e", "POSTGRES_USER=shop", "-e", "POSTGRES_DB=shop", "-v", _project + "_pgdata:/var/lib/postgresql/data" }
            .Concat(Labels("db")).Append(Postgres).ToArray());
        Sh("podman", new[] { "run", "-d", "--name", _project + "-app-1", "--network", "none", "-e", "API_KEY=x", "-v", _project + "_files:/data", "-v", dir + "/conf/Caddyfile:/etc/Caddyfile:ro", "-v", dir + "/uploads:/uploads" }
            .Concat(Labels("app")).Concat(new[] { Alpine, "sleep", "100000" }).ToArray());
        for (int i = 0; i < 90 && Run("podman", "exec", _project + "-db-1", "pg_isready", "-q", "-h", "127.0.0.1", "-U", "shop").Code != 0; i++) Thread.Sleep(1000);
        Psql("create role klient login password 'haslo-klienta'; create table zamowienia(id serial primary key, kto text); insert into zamowienia(kto) select 'k'||g from generate_series(1,500) g; grant select on zamowienia to klient; create schema inne; create table inne.\"Dziwna Tabela\"(a int); insert into inne.\"Dziwna Tabela\" values (1),(2)");
        App("mkdir -p /data/obrazy && for i in 1 2 3 4 5 6 7 8; do echo $i > \"/data/obrazy/plik $i.txt\"; done && chown -R 1000:1000 /data");
        Sh("podman", "unshare", "python3", "-I", "-c", """
            import sqlite3, sys, os
            f = sys.argv[1] + "/baza.db"
            db = sqlite3.connect(f)
            db.execute("pragma journal_mode=wal")
            db.execute("create table notatki(t text)")
            db.executemany("insert into notatki values(?)", [(str(i),) for i in range(77)])
            db.commit()
            db.close()
            os.chown(f, 1000, 1000)
            """, Volume("files"));
        // Druga baza w folderze projektu (bind), żeby przejść też tę drogę kopii i przywracania.
        Sh("python3", "-I", "-c", "import sqlite3,sys; d=sqlite3.connect(sys.argv[1]); d.execute('create table w(x)'); d.execute('insert into w values(7)'); d.commit()",
            Path.Combine(dir, "uploads", "w-folderze.sqlite"));
        return dir;
    }

    SyncJob Job(AppHost host, out List<string> warnings)
    {
        var info = AppDiscovery.Project(host, _project);
        var (suggestions, w, _) = AppDiscovery.Suggest(host, info);
        warnings = w;
        var job = new SyncJob
        {
            Name = "aplikacja", Kind = SyncJobKind.AppBackup,
            Backup = new SyncBackupSettings
            {
                Target = Path.Combine(Dir("cel", 0), "repo"), KeepDaily = 14, KeepWeekly = 0, KeepMonthly = 12,
                App = new AppBackupSettings
                {
                    Project = _project,
                    Parts = suggestions.Where(s => s.Selected).Select(s => s.Part).ToList(),
                    KnownServices = info.Services.ToList(),
                    KnownVolumes = info.Volumes.Select(v => v.Name).ToList(),
                    KnownDatabases = suggestions.Where(s => s.Part.Kind is AppPartKind.Postgres or AppPartKind.MariaDb).Select(s => s.Part.Service + "/" + s.Part.Name).ToList(),
                },
            },
        };
        var secrets = new MemSecretStore();
        SyncBackups.Secrets = secrets;
        secrets.Set(ResticBackup.PasswordTarget(job), "restic", "hasło repo z $");
        AppBackup.MinFreeBytes = 1 << 20;
        return job;
    }

    static string Report(SyncResult r) => string.Join("\n", r.Errors.Concat(r.Log.Select(l => $"{l.Action} {l.Path} {l.Error}")));

    SyncResult RunJob(SyncJob job) => SyncBackups.Run(job, CancellationToken.None);

    [Fact]
    public void Real_app_backup_trial_restore_drop_detection_and_restore_as_new_app()
    {
        if (!Available()) return;
        var dir = CreateProject();
        var host = new AppHost(new AppBackupSettings());
        Assert.Contains(AppDiscovery.Projects(host), p => p.Name == _project && p.Running == 2);
        var job = Job(host, out var warnings);
        var parts = job.Backup!.App!.Parts;
        Assert.Contains(parts, p => p.Kind == AppPartKind.Postgres && p.Name == "shop" && p.User == "shop" && p.DataVolume == "pgdata");
        Assert.Contains(parts, p => p.Kind == AppPartKind.Sqlite && p.Path == "baza.db" && !p.InBind);
        Assert.Contains(parts, p => p.Kind == AppPartKind.Sqlite && p.Path == "w-folderze.sqlite" && p.InBind);
        Assert.Contains(parts, p => p.Kind == AppPartKind.Volume && p.Path == "files");
        Assert.DoesNotContain(parts, p => p.Kind == AppPartKind.Volume && p.Path == "pgdata");
        Assert.Contains(parts, p => p.Kind == AppPartKind.Bind && p.Name.EndsWith("/uploads"));
        Assert.Empty(warnings);

        // Z harmonogramu repozytorium nie powstaje: pierwsza kopia tylko z okna.
        var scheduled = SyncRunner.RunUnattended(job, new DeletingTrash())!;
        Assert.False(scheduled.Ok);
        Assert.False(Directory.Exists(job.Backup.Target));

        var r = RunJob(job);
        Assert.True(r.Ok, Report(r));
        Assert.Contains(r.Log, l => l.Path == "db" && l.Action.Contains("shop"));
        Assert.False(Directory.Exists(AppBackup.WorkFolder(job)));
        Assert.False(Directory.Exists(AppBackup.WorkFolder(job) + "-proba"));
        Assert.Empty(Run("podman", "ps", "-a", "-q", "--filter", $"label={AppTrialRestore.Label}={job.Id}").Out.Trim());
        var state = AppBackup.LoadState(job);
        var m = state.Accepted!;
        Assert.Equal(500, m.Parts.Single(p => p.Kind == AppPartKind.Postgres).Rows!["public.zamowienia"]);
        Assert.Equal(2, m.Parts.Single(p => p.Kind == AppPartKind.Postgres).Rows!["inne.\"Dziwna Tabela\""]);
        Assert.Equal(77, m.Parts.Single(p => p.Kind == AppPartKind.Sqlite && p.Path == "baza.db").Rows!["notatki"]);
        Assert.Equal(8, m.Parts.Single(p => p.Kind == AppPartKind.Volume).Files);
        Assert.Equal(3, m.Parts.Single(p => p.Kind == AppPartKind.Config).Files); // compose.yaml, .env, app.env

        // Przywrócenie jako nowa aplikacja: nowe wolumeny, oryginał bez zmian.
        var into = Path.Combine(Root, "przywrocone");
        var snap = ResticBackup.Snapshots(job).First();
        var restored = AppRestore.Run(job, snap.Id, into, _project + "-odtworzone", CancellationToken.None);
        Assert.True(restored.Ok, Report(restored));
        Assert.Equal("klucz-z-app-env", File.ReadAllText(Path.Combine(into, "projekt", "app.env")).Trim().Split('=')[1]);
        Assert.Equal("foto", File.ReadAllText(Path.Combine(into, "projekt", "uploads", "zdjęcie z wakacji.txt")));
        var volume = Sh("podman", "volume", "inspect", _project + "-odtworzone_files", "--format", "{{.Mountpoint}}").Trim();
        Assert.Equal("8\n", Sh("podman", "unshare", "cat", volume + "/obrazy/plik 8.txt"));
        Assert.Equal("1000 1000 77\n", Sh("podman", "unshare", "python3", "-I", "-c",
            "import os,sqlite3,sys; f=sys.argv[1]; s=os.stat(f); print(s.st_uid, s.st_gid, sqlite3.connect(f).execute('select count(*) from notatki').fetchone()[0])", volume + "/baza.db"));
        // Baza w nowym wolumenie: serwer na niej wstaje i ma dane oraz rolę z hasłem.
        var probe = _project + "-sprawdzenie";
        Sh("podman", "run", "-d", "--name", probe, "--network", "none", "-v", _project + "-odtworzone_pgdata:/var/lib/postgresql/data", Postgres);
        try
        {
            for (int i = 0; i < 90 && Run("podman", "exec", probe, "pg_isready", "-q", "-h", "127.0.0.1").Code != 0; i++) Thread.Sleep(1000);
            Assert.Equal("500|2\n", Sh("podman", "exec", probe, "psql", "-XqAt", "-U", "shop", "-d", "shop", "-c", "select (select count(*) from zamowienia), (select count(*) from inne.\"Dziwna Tabela\")"));
            Assert.Equal("t\n", Sh("podman", "exec", probe, "psql", "-XqAt", "-U", "shop", "-d", "shop", "-c", "select rolpassword like 'SCRAM%' from pg_authid where rolname = 'klient'"));
        }
        finally { Run("podman", "rm", "-f", "-v", probe); }
        Assert.Equal("7\n", Sh("podman", "unshare", "python3", "-I", "-c", "import sqlite3,sys; print(sqlite3.connect(sys.argv[1]).execute('select x from w').fetchone()[0])",
            Path.Combine(into, "projekt", "uploads", "w-folderze.sqlite")));
        // Sam folder z plikami; folder z bazą odznaczony - baza i tak trafia na swoje miejsce.
        job.Backup.App.Parts.RemoveAll(p => p.Kind == AppPartKind.Bind && p.Name.EndsWith("/uploads"));
        Assert.True(RunJob(job).Ok);
        var bare = Path.Combine(Root, "bez-folderu");
        var partial = AppRestore.Run(job, ResticBackup.Snapshots(job).OrderByDescending(s => s.Time).First().Id, bare, _project + "-odtworzone-b", CancellationToken.None);
        Assert.True(partial.Ok, Report(partial));
        Assert.True(File.Exists(Path.Combine(bare, "projekt", "uploads", "w-folderze.sqlite")));
        foreach (var v in Run("podman", "volume", "ls", "-q", "--filter", "label=com.docker.compose.project=" + _project + "-odtworzone-b").Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            Run("podman", "volume", "rm", "-f", v);
        // Same pliki do folderu: paczki rozpakowane, bazy jako zrzuty.
        var plain = Path.Combine(Root, "pliki");
        var files = AppRestore.Run(job, snap.Id, plain, null, CancellationToken.None);
        Assert.True(files.Ok, Report(files));
        Assert.True(File.Exists(Path.Combine(plain, "wolumeny", "files", "obrazy", "plik 8.txt")));
        Assert.True(Directory.EnumerateFiles(Path.Combine(plain, "bazy")).Count() >= 3);
        // Drugie przywrócenie nie nadpisuje istniejących wolumenów.
        var again = AppRestore.Run(job, snap.Id, Path.Combine(Root, "przywrocone2"), _project + "-odtworzone", CancellationToken.None);
        Assert.False(again.Ok);

        // Nieudana próba odtworzenia: migawka zostaje, ale starszych nie wolno usunąć. Retencja dopiero po udanym przebiegu.
        var calls = Path.Combine(Root, "restic.log");
        var wrapper = Path.Combine(Root, "restic-atrapa");
        void Wrapper(string extra)
        {
            File.WriteAllText(wrapper, $"#!/bin/bash\necho \"$1\" >> '{calls}'\n{extra}\nexec restic \"$@\"\n");
            File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var oldRestic = Environment.GetEnvironmentVariable("EXPLORER3000_RESTIC");
        Environment.SetEnvironmentVariable("EXPLORER3000_RESTIC", wrapper);
        try
        {
            Wrapper("[[ $1 == restore ]] && exit 1");
            Assert.False(RunJob(job).Ok);
            Assert.Contains("restore", File.ReadAllLines(calls));
            Assert.DoesNotContain("forget", File.ReadAllLines(calls));
            File.Delete(calls);
            Wrapper("");
            Assert.True(RunJob(job).Ok);
            var order = File.ReadAllLines(calls);
            Assert.True(Array.IndexOf(order, "forget") > Array.IndexOf(order, "restore"), string.Join(" ", order));
        }
        finally { Environment.SetEnvironmentVariable("EXPLORER3000_RESTIC", oldRestic); }

        // Nagły spadek: pusta tabela - kopia powstaje, retencja stoi, wynik „wstrzymano”, aż do przyjęcia.
        Psql("delete from zamowienia");
        var dropped = RunJob(job);
        Assert.Equal(SyncReport.Held, SyncReport.StatusWord(dropped));
        Assert.Contains(dropped.SafetyMessages, x => x.Contains("public.zamowienia"));
        Assert.Equal(3, ResticBackup.Snapshots(job).Count);
        Assert.True(AppBackup.AcceptDrop(job));
        var accepted = RunJob(job);
        Assert.True(accepted.Ok, Report(accepted));

        // Brak usługi z zapamiętanej listy to błąd, nie ciche pominięcie; poprzednie migawki zostają.
        int count = ResticBackup.Snapshots(job).Count;
        Sh("podman", "rm", "-f", _project + "-app-1");
        var missing = RunJob(job);
        Assert.False(missing.Ok);
        Assert.Contains(missing.Errors, x => x.Contains("app"));
        Assert.Equal(count, ResticBackup.Snapshots(job).Count);
    }

    const string MariaDbImage = "docker.io/library/mariadb:11";

    [Fact]
    public void Real_mariadb_app_backup_and_restore_as_new_app()
    {
        if (!Available() || Run("podman", "image", "exists", MariaDbImage).Code != 0) return;
        _created = true;
        var dir = Dir("sklep maria", 0);
        File.WriteAllText(Path.Combine(dir, "compose.yaml"), "services:\n  db:\n    image: " + MariaDbImage + "\n    env_file: .env\n");
        File.WriteAllText(Path.Combine(dir, ".env"), "MARIADB_ROOT_PASSWORD=root z spacją$\n");
        Sh("podman", "volume", "create", "--label", "com.docker.compose.project=" + _project, "--label", "com.docker.compose.volume=mdata", _project + "_mdata");
        Sh("podman", "run", "-d", "--name", _project + "-db-1", "--network", "none", "-e", "MARIADB_ROOT_PASSWORD=root z spacją$", "-e", "MARIADB_DATABASE=shop", "-v", _project + "_mdata:/var/lib/mysql",
            "--label", "com.docker.compose.project=" + _project, "--label", "com.docker.compose.service=db",
            "--label", "com.docker.compose.project.working_dir=" + dir, "--label", "com.docker.compose.project.config_files=" + dir + "/compose.yaml", MariaDbImage);
        string Query(string container, string sql) => Sh("podman", "exec", container, "sh", "-c",
            "MYSQL_PWD=\"$0\" mariadb -uroot -h127.0.0.1 -N -B -e \"$1\"", "root z spacją$", sql);
        bool Up(string container) => Run("podman", "exec", container, "sh", "-c", "MYSQL_PWD=\"$0\" mariadb -uroot -h127.0.0.1 -e 'select 1'", "root z spacją$").Code == 0;
        for (int i = 0; i < 120 && !Up(_project + "-db-1"); i++) Thread.Sleep(1000);
        Query(_project + "-db-1", "create table shop.zamowienia(id int auto_increment primary key, kto varchar(20)); insert into shop.zamowienia(kto) values ('a'),('b'),('c'); create user klient@'%' identified by 'haslo-klienta'; grant select on shop.zamowienia to klient@'%'");
        // Nazwa tabeli ze znakami, które zmieniłyby zapytanie, gdyby powłoka wklejała ją do SQL.
        const string odd = "dziw`na \"x\" \\ ';$(id)";
        Query(_project + "-db-1", "create table shop.`" + odd.Replace("`", "``") + "`(a int); insert into shop.`" + odd.Replace("`", "``") + "` values (1)");

        var job = Job(new AppHost(new AppBackupSettings()), out _);
        Assert.Contains(job.Backup!.App!.Parts, p => p.Kind == AppPartKind.MariaDb && p.Name == "shop" && p.DataVolume == "mdata");
        var r = RunJob(job);
        Assert.True(r.Ok, Report(r));
        // MariaDB: tylko „tabela ma wiersze” (0/1) - zrzut nie daje wspólnej chwili na dokładne liczenie.
        var rows = AppBackup.LoadState(job).Accepted!.Parts.Single(p => p.Kind == AppPartKind.MariaDb).Rows!;
        Assert.Equal(1, rows["zamowienia"]);
        Assert.Equal(1, rows[odd]);

        var into = Path.Combine(Root, "przywrocone-maria");
        var restored = AppRestore.Run(job, ResticBackup.Snapshots(job).First().Id, into, _project + "-odtworzone", CancellationToken.None);
        Assert.True(restored.Ok, Report(restored));
        var probe = _project + "-sprawdzenie";
        Sh("podman", "run", "-d", "--name", probe, "--network", "none", "-v", _project + "-odtworzone_mdata:/var/lib/mysql", MariaDbImage);
        try
        {
            for (int i = 0; i < 120 && !Up(probe); i++) Thread.Sleep(1000);
            Assert.Equal("3\n", Query(probe, "select count(*) from shop.zamowienia"));
            Assert.Equal("1\n", Query(probe, "select count(*) from mysql.user where user = 'klient'"));
        }
        finally { Run("podman", "rm", "-f", "-v", probe); }

        // Opróżniona tabela: kopia powstaje, ale starsze zostają („wstrzymano”).
        Query(_project + "-db-1", "delete from shop.zamowienia");
        var dropped = RunJob(job);
        Assert.Equal(SyncReport.Held, SyncReport.StatusWord(dropped));
        Assert.Contains(dropped.SafetyMessages, x => x.Contains("zamowienia"));
    }

    [Fact]
    public void Real_app_backup_of_a_stopped_database_fails_without_a_snapshot()
    {
        if (!Available()) return;
        CreateProject();
        var host = new AppHost(new AppBackupSettings());
        var job = Job(host, out _);
        Assert.True(RunJob(job).Ok);
        Sh("podman", "stop", "-t", "30", _project + "-db-1");
        var r = RunJob(job);
        Assert.False(r.Ok);
        Assert.True(r.Errors.Any(x => x.Contains("zatrzymany") || x.Contains("stopped")), Report(r));
        Assert.Single(ResticBackup.Snapshots(job));
        Assert.False(Directory.Exists(AppBackup.WorkFolder(job)));
    }
}
