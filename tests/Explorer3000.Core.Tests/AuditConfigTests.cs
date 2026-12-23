using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Rewizja 2026-12: config.json - zapis (dowiązania, prawa, błędy), wczytywanie
/// uszkodzonego pliku, zgodność z nowszą wersją, Normalize. Osobny folder konfiguracji na każdy test.
/// </summary>
[Collection("SyncState")] // zmienna środowiskowa z folderem konfiguracji jest wspólna dla procesu testów
public sealed class AuditConfigTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-config-").FullName;
    readonly string? _old = Environment.GetEnvironmentVariable(ConfigService.OverrideVariable);

    public AuditConfigTests() => Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, Dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, _old);
        try
        {
            if (!OperatingSystem.IsWindows())
                foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
                    if (new FileInfo(f).LinkTarget == null) File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Directory.Delete(_root, true);
        }
        catch { }
    }

    string Dir => Path.Combine(_root, "Explorer3000");
    string ConfigPath => Path.Combine(Dir, "config.json");

    const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    static AppConfig Sample(string marker)
    {
        var cfg = AppConfig.CreateDefault();
        cfg.FirstRunDone = true;
        cfg.Pinned.Add(new PinnedFolder { Path = "/dane/" + marker });
        return cfg;
    }

    static bool Has(AppConfig cfg, string marker) => cfg.Pinned.Any(p => p.Path == "/dane/" + marker);

    // ================================================================ zapis

    [Fact]
    public void Save_writes_to_the_target_of_a_symlink()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Dir);
        var dotfiles = Directory.CreateDirectory(Path.Combine(_root, "dotfiles")).FullName;
        var real = Path.Combine(dotfiles, "e3k.json");
        File.WriteAllText(real, ConfigService.Serialize(Sample("stary")));
        File.CreateSymbolicLink(ConfigPath, real);

        ConfigService.Save(Sample("nowy"));

        Assert.Equal(real, new FileInfo(ConfigPath).LinkTarget);
        Assert.Contains("/dane/nowy", File.ReadAllText(real));
    }

    [Fact]
    public void Save_creates_private_files()
    {
        if (OperatingSystem.IsWindows()) return;
        ConfigService.Save(Sample("a"));
        Assert.Equal(Private, File.GetUnixFileMode(ConfigPath));
        Assert.Equal(Private | UnixFileMode.UserExecute, File.GetUnixFileMode(Dir));
    }

    [Fact]
    public void Save_does_not_replace_a_read_only_file_and_says_so()
    {
        ConfigService.Save(Sample("stary"));
        new FileInfo(ConfigPath).IsReadOnly = true;
        var reported = new List<string>();
        void Report(string m) => reported.Add(m);
        ConfigService.SaveFailed += Report;
        try
        {
            ConfigService.Save(Sample("nowy"));
            ConfigService.Save(Sample("nowy"));
        }
        finally
        {
            ConfigService.SaveFailed -= Report;
            new FileInfo(ConfigPath).IsReadOnly = false;
        }
        Assert.Contains("/dane/stary", File.ReadAllText(ConfigPath));
        Assert.Single(reported); // raz, nie przy każdym zapisie
        Assert.Empty(Directory.GetFiles(Dir, "*.tmp"));
    }

    [Fact]
    public void Hosts_database_is_written_to_the_target_of_a_symlink()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Dir);
        var real = Path.Combine(_root, "hosty-w-dotfiles.json");
        File.WriteAllText(real, "{}");
        var link = Path.Combine(Dir, "hosts.json");
        File.CreateSymbolicLink(link, real);

        HostsStore.Load().Update(db => db.Hosts.Add(new HostEntry { Name = "nas", Address = "nas.local" }));

        Assert.Equal(real, new FileInfo(link).LinkTarget);
        Assert.Contains("nas.local", File.ReadAllText(real));
    }

    // ================================================================ wczytywanie

    [Theory]
    [InlineData("{ to nie jest json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2]")]
    public void Damaged_config_is_kept_aside_and_reported(string content)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ConfigPath, content);

        var cfg = ConfigService.Load();
        Assert.NotNull(ConfigService.LoadProblem);
        Assert.True(cfg.FirstRunDone);
        ConfigService.Save(cfg);

        Assert.Equal(content, File.ReadAllText(ConfigPath + ".broken"));
    }

    [Fact]
    public void Second_damaged_config_does_not_overwrite_the_first_copy()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ConfigPath, "{ pierwszy");
        ConfigService.Load();
        File.WriteAllText(ConfigPath, "{ drugi");
        ConfigService.Load();

        var copies = Directory.GetFiles(Dir, "config.json.broken*").Select(File.ReadAllText).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "{ drugi", "{ pierwszy" }, copies);
    }

    [Fact]
    public void Good_config_after_a_damaged_one_reports_nothing()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ConfigPath, "{ zły");
        ConfigService.Load();
        File.WriteAllText(ConfigPath, ConfigService.Serialize(Sample("a")));

        Assert.True(Has(ConfigService.Load(), "a"));
        Assert.Null(ConfigService.LoadProblem);
    }

    [Fact]
    public void Unreadable_config_is_never_overwritten()
    {
        if (OperatingSystem.IsWindows()) return;
        ConfigService.Save(Sample("cenny"));
        File.SetUnixFileMode(ConfigPath, UnixFileMode.None); // np. błąd dysku, prawa po przywróceniu kopii

        var cfg = ConfigService.Load();
        var problem = ConfigService.LoadProblem;
        ConfigService.Save(cfg);
        File.SetUnixFileMode(ConfigPath, Private);
        ConfigService.Save(cfg); // prawa wróciły, ale w pamięci są ustawienia domyślne

        Assert.True(Has(ConfigService.Load(), "cenny"));
        Assert.NotNull(problem);
    }

    [Theory]
    [InlineData("{ to nie jest json")]
    [InlineData("")]
    public void Damaged_hosts_database_is_kept_aside_and_reported(string content)
    {
        Directory.CreateDirectory(Dir);
        var path = Path.Combine(Dir, "hosts.json");
        File.WriteAllText(path, content);

        var s = HostsStore.Load();
        Assert.NotNull(s.LoadProblem);
        s.Update(db => db.Hosts.Add(new HostEntry { Address = "nowy.local" }));
        File.WriteAllText(path, content + " znowu");
        HostsStore.Load();

        Assert.Equal(content, File.ReadAllText(path + ".broken"));
        Assert.Equal(2, Directory.GetFiles(Dir, "hosts.json.broken*").Length);
    }

    [Fact]
    public void Unreadable_hosts_database_is_never_overwritten()
    {
        if (OperatingSystem.IsWindows()) return;
        HostsStore.Load().Update(db => db.Hosts.Add(new HostEntry { Address = "cenny.local" }));
        var path = Path.Combine(Dir, "hosts.json");
        File.SetUnixFileMode(path, UnixFileMode.None);

        var s = HostsStore.Load();
        var refused = Record.Exception(() => s.Update(db => db.Hosts.Add(new HostEntry { Address = "nowy.local" })));
        File.SetUnixFileMode(path, Private);

        Assert.Equal("cenny.local", Assert.Single(HostsStore.Load().Database.Hosts).Address);
        Assert.NotNull(refused);
        Assert.NotNull(s.LoadProblem);
        // Plik znowu czytelny: baza wraca bez uruchamiania programu od nowa.
        s.Update(db => db.Hosts.Add(new HostEntry { Address = "nowy.local" }));
        Assert.Equal(2, HostsStore.Load().Database.Hosts.Count);
    }

    // ================================================================ zapis starszej wersji nad nowszą

    static JsonObject Node(string json) => (JsonObject)JsonNode.Parse(json)!;

    /// <summary>config.json zapisany przez „nowszą wersję”: nieznane nazwy wyliczeń i nieznane pola.</summary>
    static string NewerConfig()
    {
        var cfg = Sample("cenne");
        cfg.TransferProgress = TransferProgressMode.Always;
        cfg.SharedFolders.Add(new SharedFolder { Name = "znany", Path = "/dane/znany" });
        cfg.SharedFolders.Add(new SharedFolder { Name = "nowy-udzial", Path = "/dane/nfs", AutoStart = true });
        cfg.SyncJobs.Add(new SyncJob { Id = "znane", Name = "znane" });
        cfg.SyncJobs.Add(new SyncJob { Id = "tryb", Name = "tryb" });
        cfg.SyncJobs.Add(new SyncJob { Id = "rodzaj", Name = "rodzaj" });
        cfg.SyncJobs.Add(new SyncJob { Id = "termin", Name = "termin", Schedules = { new SyncSchedule() } });
        cfg.HostViewers.Launchers.Add(new HostLauncher { Name = "nowy-program", Program = "x" });

        var n = Node(ConfigService.Serialize(cfg));
        n["TransferProgress"] = "Sometimes";
        n["SharedFolders"]![1]!["Protocol"] = "Nfs";
        n["SyncJobs"]![1]!["Mode"] = "Archive";
        n["SyncJobs"]![2]!["Kind"] = "Zfs";
        n["SyncJobs"]![3]!["Schedules"]![0]!["Kind"] = "OnBattery";
        n["HostViewers"]!["Launchers"]![0]!["BaseKind"] = "Telnet";
        n["NewFeature"] = new JsonObject { ["Enabled"] = true };
        n["SyncJobs"]![0]!["NewJobOption"] = 7;
        return n.ToJsonString();
    }

    [Fact]
    public void Unknown_values_from_a_newer_version_do_not_reset_the_settings()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ConfigPath, NewerConfig());

        var cfg = ConfigService.Load();

        Assert.Null(ConfigService.LoadProblem);
        Assert.True(Has(cfg, "cenne"));
        Assert.Equal(TransferProgressMode.Criteria, cfg.TransferProgress);
        // Pozycji, których ta wersja nie rozumie, nie widzi - żadnego „lustra” zamiast nieznanego trybu ani FTPS zamiast NFS.
        Assert.Equal("znane", Assert.Single(cfg.SyncJobs).Id);
        Assert.Equal("znany", Assert.Single(cfg.SharedFolders).Name);
        Assert.Empty(cfg.HostViewers.Launchers);
    }

    [Fact]
    public void Saving_keeps_what_a_newer_version_wrote()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ConfigPath, NewerConfig());

        var cfg = ConfigService.Load();
        cfg.HostViewers = cfg.HostViewers.Clone(); // jak po „Programy połączeń”
        ConfigService.Save(cfg);

        var n = Node(File.ReadAllText(ConfigPath));
        Assert.Equal(new[] { "znane", "tryb", "rodzaj", "termin" }, n["SyncJobs"]!.AsArray().Select(j => (string)j!["Id"]!));
        Assert.Equal("Archive", (string)n["SyncJobs"]![1]!["Mode"]!);
        Assert.Equal("Zfs", (string)n["SyncJobs"]![2]!["Kind"]!);
        Assert.Equal("OnBattery", (string)n["SyncJobs"]![3]!["Schedules"]![0]!["Kind"]!);
        Assert.Equal("Nfs", (string)n["SharedFolders"]![1]!["Protocol"]!);
        Assert.Equal("Telnet", (string)n["HostViewers"]!["Launchers"]![0]!["BaseKind"]!);
        Assert.True((bool)n["NewFeature"]!["Enabled"]!);
        Assert.Equal(7, (int)n["SyncJobs"]![0]!["NewJobOption"]!);
    }

    [Fact]
    public void Newer_fields_of_small_entries_survive_saving_and_editing()
    {
        var cfg = Sample("a");
        cfg.Favorites.Add(new FavoriteFile { Path = "/dane/plik" });
        cfg.Menu.CustomActions.Add(new CustomAction { Id = "akcja", Name = "akcja" });
        cfg.Workspaces.Add(new Workspace { Name = "drugi", Panes = { PaneState.At("/dane") } });
        var n = Node(ConfigService.Serialize(cfg));
        n["Favorites"]![0]!["Color"] = "red";
        n["Pinned"]![0]!["Icon"] = "star";
        n["Menu"]!["Submenus"] = 1;
        n["Menu"]!["CustomActions"]![0]!["Shortcut"] = "F9";
        n["Workspaces"]![n["Workspaces"]!.AsArray().Count - 1]!["Pinned"] = true;
        n["Workspaces"]![n["Workspaces"]!.AsArray().Count - 1]!["Panes"]![0]!["Zoom"] = 2;
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ConfigPath, n.ToJsonString());

        var loaded = ConfigService.Load();
        loaded.Menu = loaded.Menu.Clone(); // jak po oknie własnych akcji
        ConfigService.Save(loaded);

        var saved = Node(File.ReadAllText(ConfigPath));
        Assert.Equal("red", (string?)saved["Favorites"]![0]!["Color"]);
        Assert.Equal("star", (string?)saved["Pinned"]![0]!["Icon"]);
        Assert.Equal(1, (int?)saved["Menu"]!["Submenus"]);
        Assert.Equal("F9", (string?)saved["Menu"]!["CustomActions"]![0]!["Shortcut"]);
        var last = saved["Workspaces"]!.AsArray()[^1]!;
        Assert.True((bool?)last["Pinned"]);
        Assert.Equal(2, (int?)last["Panes"]![0]!["Zoom"]);
    }

    [Fact]
    public void Serialized_config_reads_back_identically()
    {
        var cfg = Sample("a");
        cfg.SharedFolders.Add(new SharedFolder { Name = "s", Path = "/dane/s", Protocol = ShareProtocol.Https });
        cfg.SyncJobs.Add(new SyncJob { Name = "z", Mode = SyncMode.Update, Schedules = { new SyncSchedule { Kind = SyncScheduleKind.Weekly, Day = DayOfWeek.Friday } } });
        cfg.RemoteConnections.Add(new RemoteConnection { Host = "h", Protocol = RemoteProtocol.Ftps });
        var json = ConfigService.Serialize(cfg);

        Assert.Equal(json, ConfigService.Serialize(ConfigService.Parse(json)));
        // Format jak dotąd: wyliczenia z nazwami tam, gdzie były nazwy, liczby tam, gdzie były liczby.
        var n = Node(json);
        Assert.Equal("Https", (string)n["SharedFolders"]![0]!["Protocol"]!);
        Assert.Equal("Update", (string)n["SyncJobs"]![0]!["Mode"]!);
        Assert.Equal("Friday", (string)n["SyncJobs"]![0]!["Schedules"]![0]!["Day"]!);
        Assert.Equal((int)RemoteProtocol.Ftps, (int)n["RemoteConnections"]![0]!["Protocol"]!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hosts_database_from_a_newer_version_opens_and_keeps_new_methods(bool encrypted)
    {
        var host = new HostEntry { Name = "nas", Address = "nas.local", User = "jan" };
        host.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh });
        host.Methods.Add(new HostMethod { Kind = HostMethodKind.Web, Name = "nowy-rodzaj" });
        host.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = "nas.local", Protocol = RemoteProtocol.Sftp } });
        var db = new HostsDatabase { Hosts = { host } };
        var n = Node(JsonSerializer.Serialize(db, HostsStore.Json));
        n["Hosts"]![0]!["Methods"]![1]!["Kind"] = "Telnet";
        n["Hosts"]![0]!["Methods"]![2]!["Connection"]!["Protocol"] = "Gopher";
        n["Hosts"]![0]!["MacAddress"] = "aa:bb";
        Directory.CreateDirectory(Dir);
        if (encrypted)
            File.WriteAllBytes(Path.Combine(Dir, "hosts.e3k"), SecureBox.Encrypt(Encoding.UTF8.GetBytes(n.ToJsonString()), "haslo"));
        else
            File.WriteAllText(Path.Combine(Dir, "hosts.json"), n.ToJsonString());

        var s = HostsStore.Load();
        if (encrypted) s.Unlock("haslo");

        Assert.Null(s.LoadProblem);
        var h = Assert.Single(s.Database.Hosts);
        Assert.Equal(HostMethodKind.Ssh, Assert.Single(h.Methods).Kind);
        Assert.Empty(s.Connections); // nieznany protokół nie może pójść jako FTP

        // Edycja hosta (kopia) i zapis: nowe sposoby i pola zostają.
        s.Update(d =>
        {
            var copy = d.Hosts[0].Clone();
            copy.Name = "nas2";
            d.Hosts[0] = copy;
        });
        var text = encrypted
            ? Encoding.UTF8.GetString(SecureBox.Decrypt(File.ReadAllBytes(Path.Combine(Dir, "hosts.e3k")), "haslo"))
            : File.ReadAllText(Path.Combine(Dir, "hosts.json"));
        var saved = Node(text)["Hosts"]![0]!;
        Assert.Equal("nas2", (string)saved["Name"]!);
        Assert.Equal("aa:bb", (string)saved["MacAddress"]!);
        Assert.Equal(3, saved["Methods"]!.AsArray().Count);
        Assert.Contains(saved["Methods"]!.AsArray(), m => (string)m!["Kind"]! == "Telnet");
        Assert.Contains(saved["Methods"]!.AsArray(), m => (string?)m!["Connection"]?["Protocol"] == "Gopher");
    }

    // ================================================================ Normalize: ręczna edycja, inna wersja

    [Theory]
    [InlineData("Workspaces", "[null]")]
    [InlineData("Workspaces", "[{\"Name\":null,\"Template\":null,\"Panes\":null,\"SparePanes\":null,\"ColumnSizes\":null,\"RowSizes\":null}]")]
    [InlineData("Workspaces", "[{\"Panes\":[null],\"SparePanes\":[null]}]")]
    [InlineData("NetworkPlaces", "null")]
    [InlineData("PinnedGroups", "[null]")]
    [InlineData("FavoriteGroups", "[null,\"a\"]")]
    [InlineData("SyncGroups", "[null]")]
    [InlineData("RemoteConnections", "null")]
    [InlineData("RemoteConnections", "[null,{\"Host\":null,\"User\":null}]")]
    [InlineData("SharedFolders", "[null,{\"Path\":\"/x\",\"Id\":null,\"Name\":null}]")]
    [InlineData("ShareLinks", "[null,{\"Path\":\"/x\",\"SecretHash\":null,\"Expires\":\"2999-01-01T00:00:00Z\"}]")]
    [InlineData("SyncJobs", "[null,{\"Name\":null,\"Pairs\":[null,{\"Left\":null}],\"Excludes\":[null],\"Schedules\":[null]}]")]
    [InlineData("Menu", "{\"Entries\":null,\"CustomActions\":null}")]
    [InlineData("Menu", "{\"Entries\":[null],\"CustomActions\":[null],\"WindowsUsage\":null,\"WindowsNever\":null}")]
    [InlineData("HostViewers", "{\"Launchers\":[null],\"VncMode\":null}")]
    [InlineData("Editors", "{\"txt\":null}")]
    [InlineData("ThemeMode", "null")]
    public void Nulls_in_the_file_do_not_reset_the_settings(string property, string value)
    {
        var n = Node(ConfigService.Serialize(Sample("cenne")));
        n[property] = JsonNode.Parse(value);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ConfigPath, n.ToJsonString());

        var cfg = ConfigService.Load();

        Assert.Null(ConfigService.LoadProblem);
        Assert.True(Has(cfg, "cenne"));
        ConfigService.Save(cfg);
        Assert.True(Has(ConfigService.Load(), "cenne"));
        Assert.Null(ConfigService.LoadProblem);
        // Listy po wczytaniu bez dziur (okna przechodzą po nich bez sprawdzania).
        Assert.DoesNotContain(cfg.Workspaces.SelectMany(w => w.Panes.Concat(w.SparePanes)), x => x == null);
        Assert.DoesNotContain(cfg.Menu.Entries, x => x == null);
        Assert.DoesNotContain(cfg.Menu.CustomActions, x => x == null);
        Assert.DoesNotContain(cfg.RemoteConnections, x => x == null || x.Host == null);
        Assert.DoesNotContain(cfg.FavoriteGroups, x => x == null);
    }

    [Fact]
    public void Hosts_database_with_nulls_and_repeated_ids_stays_usable()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "hosts.json"),
            """
            {"Hosts":[null,{"Id":"a","Name":null,"Address":"jeden","Group":null,"Methods":[null]},{"Id":"a","Address":"dwa","Methods":null}],
             "GroupOrder":null,"CollapsedGroups":[null],"ExpandedHosts":null}
            """);

        var s = HostsStore.Load();
        Assert.Null(s.LoadProblem);
        s.Update(_ => { });

        Assert.Equal(new[] { "jeden", "dwa" }, s.Database.Hosts.Select(h => h.Address));
        Assert.Equal(2, s.Database.Hosts.Select(h => h.Id).Distinct().Count());
        Assert.All(s.Database.Hosts, h => Assert.Empty(h.Methods));
    }

    // ================================================================ przywracanie pełnej kopii

    [Fact]
    public void Failed_restore_of_program_settings_does_not_touch_passwords()
    {
        ConfigService.Save(Sample("obecne"));
        var share = new SharedFolder { Path = "/dane/s" };
        var cfg = Sample("z-kopii");
        cfg.SharedFolders.Add(share);
        var content = new HostsBundleContent
        {
            Config = JsonNode.Parse(ConfigService.Serialize(cfg)),
            Secrets = { new BundleSecret(share.SecretTarget, "u", "z-kopii") },
        };
        var secrets = new MemSecretStore();
        secrets.Set(share.SecretTarget, "u", "obecne");
        new FileInfo(ConfigPath).IsReadOnly = true;
        try
        {
            Assert.ThrowsAny<Exception>(() => HostsVault.RestoreProgram(content, secrets));
        }
        finally
        {
            new FileInfo(ConfigPath).IsReadOnly = false;
        }
        Assert.Equal("obecne", secrets.Get(share.SecretTarget));
    }

    [Fact]
    public void Old_connections_stay_in_config_when_the_hosts_database_cannot_be_read()
    {
        if (OperatingSystem.IsWindows()) return;
        HostsStore.Load().Update(db => db.Hosts.Add(new HostEntry { Address = "cenny.local" }));
        var path = Path.Combine(Dir, "hosts.json");
        File.SetUnixFileMode(path, UnixFileMode.None);
        var cfg = Sample("a");
        cfg.RemoteConnections.Add(new RemoteConnection { Host = "stary.local", User = "jan" });
        int saves = 0;
        try
        {
            Assert.ThrowsAny<Exception>(() => HostsMigration.Run(HostsStore.Load(), cfg, () => saves++));
        }
        finally
        {
            File.SetUnixFileMode(path, Private);
        }
        Assert.Single(cfg.RemoteConnections);
        Assert.Equal(0, saves);
    }

    [Theory]
    [InlineData("../cenny.txt")]
    [InlineData("ABSOLUTE")]
    public void Favorite_copy_name_cannot_point_outside_the_copies_folder(string copyFile)
    {
        Directory.CreateDirectory(Path.Combine(Dir, "Ulubione"));
        var precious = Path.Combine(Dir, "cenny.txt");
        File.WriteAllText(precious, "ważne");
        if (copyFile == "ABSOLUTE") copyFile = precious;
        var cfg = new AppConfig();
        cfg.Favorites.Add(new FavoriteFile { Path = Path.Combine(Dir, "nie-ma"), KeepCopy = true, CopyFile = copyFile });
        ConfigService.Save(cfg);

        var loaded = ConfigService.Load();
        FavoritesStore.Remove(loaded, loaded.Favorites.Single());

        Assert.Equal("ważne", File.ReadAllText(precious));
    }

    [Fact]
    public void Launch_approval_key_is_private_from_the_start()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(Dir, "nowy");

        var key = LaunchApproval.LoadOrCreateKey(dir);

        Assert.NotNull(key);
        Assert.Equal(Private, File.GetUnixFileMode(Path.Combine(dir, LaunchApproval.KeyFileName)));
        Assert.Equal(Private | UnixFileMode.UserExecute, File.GetUnixFileMode(dir));
        Assert.Equal(key, LaunchApproval.LoadOrCreateKey(dir));
    }

    [Fact]
    public void Copied_entries_get_their_own_identifiers()
    {
        // Blok skopiowany ręcznie w config.json: usunięcie jednego wpisu nie może zabrać obu.
        var cfg = Sample("x");
        foreach (var name in new[] { "A", "B" })
        {
            cfg.SyncJobs.Add(new SyncJob { Id = "zadanie", Name = name });
            cfg.SharedFolders.Add(new SharedFolder { Id = "udzial", Name = name, Path = "/dane/" + name });
            cfg.Menu.CustomActions.Add(new CustomAction { Id = "akcja", Name = name, Program = "p" });
        }
        Directory.CreateDirectory(Dir);
        File.WriteAllText(ConfigPath, ConfigService.Serialize(cfg));

        var read = ConfigService.Load();

        Assert.Equal(new[] { "A", "B" }, read.SyncJobs.Select(j => j.Name));
        Assert.Equal("zadanie", read.SyncJobs[0].Id); // pierwszy zachowuje swój: harmonogram i hasła zostają przy nim
        Assert.NotEqual(read.SyncJobs[0].Id, read.SyncJobs[1].Id);
        Assert.Equal("udzial", read.SharedFolders[0].Id);
        Assert.NotEqual(read.SharedFolders[0].Id, read.SharedFolders[1].Id);
        Assert.Equal("akcja", read.Menu.CustomActions[0].Id);
        Assert.NotEqual(read.Menu.CustomActions[0].Id, read.Menu.CustomActions[1].Id);
        foreach (var c in read.Menu.CustomActions)
            Assert.Single(read.Menu.Entries, e => e.Kind == MenuEntryKind.Custom && e.Id == c.Id);
    }
}
