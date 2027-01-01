using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Portal;
using Explorer3000.Services.Sharing;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>Rewizja plików Core, których nie obejmował żaden wcześniejszy raport.</summary>
public sealed class PrzegladCoreTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-przeglad-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch { }
    }

    string P(params string[] parts) => Path.Combine(new[] { _dir }.Concat(parts).ToArray());

    string WriteFile(string relative, string text = "x")
    {
        var path = P(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    // ---------------------------------------------------------------- zajętość dysku

    [Fact]
    public async Task Disk_scan_keeps_a_folder_with_a_file_dated_beyond_year_9999()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/touch")) return;
        WriteFile("a/zwykly.txt", "12345");
        var far = WriteFile("a/daleki.txt", "123");
        System.Diagnostics.Process.Start("/usr/bin/touch", new[] { "-d", "@300000000000", far }).WaitForExit();
        // Nie każdy system plików przyjmie taką datę (ext4 obcina do roku 2446).
        try { _ = File.GetLastWriteTimeUtc(far); return; }
        catch (ArgumentOutOfRangeException) { }

        var root = await DiskUsageScanner.MeasureAsync(_dir, keepFiles: true);

        Assert.True(root.IsComplete);
        Assert.Equal(2, root.Files);
        Assert.Equal(8, root.Size);
        _ = root.LatestWrite;
        Assert.Contains(DiskUsageScanner.TopFiles(root), f => f.Name == "daleki.txt");
    }

    // ---------------------------------------------------------------- import hostów

    [Fact]
    public void Ssh_config_options_after_include_do_not_belong_to_the_last_included_host()
    {
        var home = P("dom");
        WriteFile("dom/.ssh/work.conf", "Host w\n  HostName w.example\n");
        var config = WriteFile("dom/.ssh/config", "Include work.conf\nUser bob\nPort 2200\n\nHost a\n  HostName a.example\n");

        var hosts = HostImport.FromSshConfig(config, home);

        var a = hosts.Single(h => h.Host.Name == "a").Host;
        Assert.Equal("bob", a.User);
        Assert.Equal(2200, a.Methods.Single(m => m.Kind == HostMethodKind.Ssh).Port);
    }

    [Fact]
    public void Ssh_config_include_inside_a_host_block_returns_to_that_block()
    {
        var home = P("dom");
        WriteFile("dom/.ssh/inny.conf", "Host inny\n  HostName inny.example\n");
        var config = WriteFile("dom/.ssh/config", "Host a\n  HostName a.example\n  Include inny.conf\n  User anna\n");

        var hosts = HostImport.FromSshConfig(config, home);

        Assert.Equal("anna", hosts.Single(h => h.Host.Name == "a").Host.User);
        Assert.NotEqual("anna", hosts.Single(h => h.Host.Name == "inny").Host.User);
    }

    [Fact]
    public void Ssh_config_key_path_may_use_a_variable()
    {
        var home = P("dom");
        var config = WriteFile("dom/.ssh/config", "Host a\n  HostName a.example\n  IdentityFile ${E3K_KLUCZE_TEST}/id_a\n");
        Environment.SetEnvironmentVariable("E3K_KLUCZE_TEST", P("klucze"));
        try { Assert.Equal(P("klucze/id_a"), HostImport.FromSshConfig(config, home).Single().Host.KeyPath); }
        finally { Environment.SetEnvironmentVariable("E3K_KLUCZE_TEST", null); }
    }

    /// <summary>Import z menu mówił „nie znaleziono hostów”, choć plik był, tylko bez prawa odczytu.</summary>
    [Fact]
    public void Unreadable_ssh_config_is_an_error_and_not_an_empty_list()
    {
        if (OperatingSystem.IsWindows()) return;
        var config = WriteFile("dom/.ssh/config", "Host a\n  HostName a.example\n");
        File.SetUnixFileMode(config, UnixFileMode.None);
        Assert.Throws<UnauthorizedAccessException>(() => HostImport.FromSshConfig(config, P("dom"), mustRead: true));
        Assert.Empty(HostImport.FromSshConfig(config, P("dom")));
        Assert.Empty(HostImport.FromSshConfig(P("dom/.ssh/nie-ma"), P("dom"), mustRead: true));
    }

    [Fact]
    public void Remmina_profiles_on_different_ports_of_one_address_become_separate_hosts()
    {
        var items = HostImport.ParseRemmina(new[]
        {
            ("a.remmina", "[remmina]\nprotocol=SSH\nserver=dom.example:2201\nusername=jan\n"),
            ("b.remmina", "[remmina]\nprotocol=SSH\nserver=dom.example:2202\nusername=jan\n"),
            ("c.remmina", "[remmina]\nprotocol=SSH\nserver=dom.example:2202\nusername=root\n"),
            ("d.remmina", "[remmina]\nprotocol=RDP\nserver=dom.example\nusername=jan\n"),
        });

        Assert.Equal(3, items.Count);
        var ports = items.Select(i => i.Host.Methods.Single(m => m.Kind == HostMethodKind.Ssh).Port).ToList();
        Assert.Equal(new int?[] { 2201, 2202, 2202 }, ports);
        // Import do bazy nie może uznać ich za jeden host (adres + nazwa).
        var db = new HostsDatabase();
        var merged = HostsBundle.Merge(db, new HostsDatabase { Hosts = items.Select(i => i.Host).ToList() }, DuplicatePolicy.Skip);
        Assert.Equal(3, db.Hosts.Count);
        Assert.Equal(1, items.Sum(i => i.Host.Methods.Count(m => m.Kind == HostMethodKind.Rdp)));
    }

    // ---------------------------------------------------------------- usługi systemu

    [Fact]
    public void Sshd_match_block_does_not_claim_that_passwords_are_off_for_everyone()
    {
        var s = SystemServices.Sshd(new[] { "Port 2222", "Match User backup", "    PasswordAuthentication no" });
        Assert.Contains(L.T("Logowanie hasłem i kluczem."), s.Info);
        Assert.Equal(2222, s.Port);

        var global = SystemServices.Sshd(new[] { "Match User x", "  X11Forwarding no", "Match all", "PasswordAuthentication no" });
        Assert.Contains(L.T("Logowanie tylko kluczem."), global.Info);
    }

    [Fact]
    public void Samba_global_settings_apply_to_shares_without_their_own()
    {
        var shares = SystemServices.SmbConf("[global]\n guest ok = yes\n writable = yes\n[muzyka]\n path = /srv/m\n[filmy]\n path = /srv/f\n guest ok = no\n read only = yes\n", true);

        var music = shares.Single(s => s.Name == "muzyka");
        Assert.True(music.Guest);
        Assert.False(music.ReadOnly);
        var films = shares.Single(s => s.Name == "filmy");
        Assert.False(films.Guest);
        Assert.True(films.ReadOnly);
    }

    [Fact]
    public void Exports_comment_is_not_a_client_and_default_options_count()
    {
        var list = SystemServices.Exports("/srv/a 10.0.0.5(ro) # kiedyś było (rw,no_root_squash)\n/srv/b -rw,sync 10.0.0.6\n", true);

        var a = list.Single(s => s.Path == "/srv/a");
        Assert.True(a.ReadOnly);
        Assert.Empty(a.Warnings);
        var b = list.Single(s => s.Path == "/srv/b");
        Assert.False(b.ReadOnly);
        Assert.Empty(b.Warnings);
    }

    [Theory]
    [InlineData("DefaultRoot ~ !ftpadmin", null)]
    [InlineData("DefaultRoot /srv/ftp users", "/srv/ftp")]
    [InlineData("DefaultRoot \"/srv/moje pliki\" users", "/srv/moje pliki")]
    public void Proftpd_default_root_ignores_the_group_list(string line, string? path)
    {
        Assert.Equal(path, SystemServices.Proftpd(line + "\n").Path);
    }

    // ---------------------------------------------------------------- analiza plików

    [Theory]
    [InlineData("/home/u/Serwery/nas/a.iso", DriveType.Network)]
    [InlineData("/home/u/Chmura/dysk/a.iso", DriveType.Network)]
    [InlineData("/run/user/1000/gvfs/dav/a.iso", DriveType.Network)]
    [InlineData("/run/media/u/USB/a.iso", DriveType.Removable)]
    [InlineData("/mnt/ntfs/a.iso", DriveType.Fixed)]
    [InlineData("/home/u/a.iso", DriveType.Fixed)]
    public void Analyst_treats_fuse_server_folders_as_network(string path, DriveType expected)
    {
        var mounts = new[]
        {
            new MountEntry("/", "ext4"), new MountEntry("/home/u/Serwery/nas", "fuse.sshfs"), new MountEntry("/home/u/Chmura/dysk", "fuse.rclone"),
            new MountEntry("/run/user/1000/gvfs", "fuse.gvfsd-fuse"), new MountEntry("/run/media/u/USB", "vfat"), new MountEntry("/mnt/ntfs", "fuseblk"),
        };
        Assert.Equal(expected, AnalysisWorker.LinuxDriveType(path, mounts));
    }

    sealed class BlockingInspector : IFileInspector
    {
        public readonly ManualResetEventSlim Release = new();
        public AnalysisResult Quick(string path)
        {
            Release.Wait(TimeSpan.FromSeconds(10));
            return new();
        }
        public bool IsSignable(string path) => false;
        public SignatureInfo VerifySignature(string path) => new("", null, false, false, false, new List<string>(), 0);
    }

    [Fact]
    public void Result_computed_while_queued_reaches_the_new_row()
    {
        var path = WriteFile("analiza.bin", "abc");
        var inspector = new BlockingInspector();
        var worker = new AnalysisWorker { Inspector = inspector };
        FileItem Item() => new() { Name = "analiza.bin", FullPath = path, Size = 3 };
        FileItem first = Item(), afterRefresh = Item();

        worker.Enqueue(first, true, CancellationToken.None, a => a());
        worker.Enqueue(afterRefresh, true, CancellationToken.None, a => a());
        inspector.Release.Set();

        Assert.True(SpinWait.SpinUntil(() => first.A?.IsComplete == true, TimeSpan.FromSeconds(10)));
        Assert.True(SpinWait.SpinUntil(() => afterRefresh.A?.IsComplete == true, TimeSpan.FromSeconds(5)));
    }

    // ---------------------------------------------------------------- historia synchronizacji

    [Fact]
    public void History_lines_appended_at_the_same_time_are_all_kept()
    {
        var file = P("history.jsonl");
        var threads = Enumerable.Range(0, 4).Select(t => new Thread(() =>
        {
            for (int i = 0; i < 200; i++) Explorer3000.Services.Sync.SyncHistory.Append(file, $"{t}-{i}-{new string('x', 200)}\n");
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.Equal(800, File.ReadAllLines(file).Distinct().Count(l => l.EndsWith("xxx")));
    }

    [Fact]
    public void Backslash_at_the_end_of_a_linux_folder_name_is_part_of_the_name()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal("raporty\\", Explorer3000.Services.Sync.SyncRunner.FolderName("/home/u/raporty\\"));
        Assert.Equal("raporty", Explorer3000.Services.Sync.SyncRunner.FolderName("/home/u/raporty/"));
    }

    // ---------------------------------------------------------------- strona udostępnienia i szukanie w treści

    [Fact]
    public void Share_listing_survives_a_file_dated_beyond_year_9999()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/touch")) return;
        WriteFile("www/zwykly.txt");
        var far = WriteFile("www/daleki.txt");
        System.Diagnostics.Process.Start("/usr/bin/touch", new[] { "-d", "@300000000000", far }).WaitForExit();
        try { _ = File.GetLastWriteTimeUtc(far); return; }
        catch (ArgumentOutOfRangeException) { }

        var entries = SharePage.Sort(new DirectoryInfo(P("www")).GetFileSystemInfos(), "date");
        var html = SharePage.Listing(new SharedFolder { Name = "x" }, "/", entries, -1, null, "date");

        Assert.Contains("daleki.txt", html);
        Assert.Contains("zwykly.txt", html);
    }

    [Fact]
    public async Task Content_search_counts_folders_it_could_not_open()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        WriteFile("szukaj/jawne.txt", "nic tu nie ma");
        WriteFile("szukaj/zamkniete/tajne.txt", "igła");
        var closed = P("szukaj", "zamkniete");
        File.SetUnixFileMode(closed, UnixFileMode.None);
        try
        {
            var search = new ContentSearch(P("szukaj"), "igła");
            var hits = new List<ContentHit>();
            await search.RunAsync(hits.Add);

            Assert.Empty(hits);
            Assert.Equal(1, search.Progress.Errors);
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // ---------------------------------------------------------------- portal plików

    [Fact]
    public void Portal_disable_after_a_hand_written_entry_really_disables()
    {
        var text = "[preferred]\n" + PortalsConf.Key + "=explorer3000;gtk\n";

        var disabled = PortalsConf.Disable(PortalsConf.Enable(text))!;

        Assert.False(PortalsConf.IsEnabled(disabled));
    }

    [Theory]
    [InlineData("=kde\n")]
    [InlineData(null)]
    public void Portal_disable_returns_what_the_user_set_after_the_last_enable(string? byHand)
    {
        var enabled = PortalsConf.Enable("[preferred]\n" + PortalsConf.Key + "=gtk\n");
        var line = PortalsConf.Key + "=explorer3000\n";
        var changed = enabled.Replace(line, byHand == null ? "" : PortalsConf.Key + byHand);

        var disabled = PortalsConf.Disable(PortalsConf.Enable(changed))!;

        Assert.Equal(byHand == null ? null : "kde", PortalsConf.GetValue(disabled));
    }

    [Fact]
    public void File_uri_keeps_an_unencoded_emoji()
    {
        Assert.Equal("/tmp/zdjęcie 😀.jpg", FileUri.ToPath("file:///tmp/zdjęcie%20😀.jpg"));
    }

    // ---------------------------------------------------------------- programy .desktop

    [Fact]
    public void Desktop_entry_with_an_empty_exec_is_not_a_program()
    {
        var app = DesktopApps.Parse(new[] { "[Desktop Entry]", "Type=Application", "Name=Zepsuty", "Exec=", "MimeType=text/plain;" }, "zepsuty.desktop");

        Assert.Null(app);
    }

    // ---------------------------------------------------------------- opis planu i raport synchronizacji

    [Fact]
    public void Plan_with_only_conflicts_does_not_say_the_folders_are_the_same()
    {
        var plan = new SyncPlan { Job = new SyncJob { Mode = SyncMode.TwoWay } };
        var pair = new SyncPairPlan { Pair = new SyncPair { Left = P("a"), Right = P("b") } };
        pair.Actions.Add(new SyncAction(SyncActionKind.Conflict, "list.txt", false, 1, false));
        plan.Pairs.Add(pair);

        var lines = SyncPreview.Describe(plan);

        Assert.DoesNotContain(lines, l => l.Text.Contains("takie same"));
        Assert.Contains(lines, l => l.Alert && l.Text.Contains("konflikt"));
    }

    [Fact]
    public void Report_of_a_cancelled_run_does_not_say_the_folders_were_in_sync()
    {
        var report = SyncReport.Markdown(new SyncJob { Name = "x" }, new SyncResult { Cancelled = true }, scheduled: false);

        Assert.DoesNotContain("były zsynchronizowane", report);
    }

    // ---------------------------------------------------------------- pasek adresu

    [Fact]
    public void Typed_file_uri_keeps_hash_and_question_mark_in_names()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal("/tmp/C# notatki/co?/x", TypedAddress.FromFileUri("file:///tmp/C#%20notatki/co?/x"));
    }

    [Fact]
    public void Typed_unc_path_is_not_percent_decoded()
    {
        Assert.True(TypedAddress.TryParseSmb(@"\\nas\docs\plan%20b", out var share, out var sub));

        Assert.Equal("smb://nas/docs", share);
        Assert.Equal("plan%20b", sub);
    }

    // ---------------------------------------------------------------- certyfikat udostępniania

    sealed class LockedKeyring : ISecretStore
    {
        public string? Get(string target) => throw new InvalidOperationException("zablokowany");
        public void Set(string target, string user, string secret) => throw new InvalidOperationException("zablokowany");
        public void Delete(string target) { }
    }

    [Fact]
    public void Certificate_that_cannot_be_opened_now_is_not_reported_as_broken()
    {
        using var cert = ShareCertificate.Create();
        var file = P("certyfikat.pfx");
        File.WriteAllBytes(file, cert.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx, "tajne"));

        using var loaded = ShareCertificate.Load(file, new LockedKeyring(), out var unavailable);

        Assert.Null(loaded);
        Assert.True(unavailable);
    }

    // ---------------------------------------------------------------- otwieranie dużego pliku z serwera

    [Fact]
    public void Space_check_looks_at_the_file_system_of_the_temporary_folder()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return;
        long shm = new DriveInfo("/dev/shm").AvailableFreeSpace, root = new DriveInfo("/").AvailableFreeSpace;
        if (root < shm + (4L << 30)) return; // tylko gdy „/” ma wyraźnie więcej miejsca niż pamięć

        // Folder jeszcze nie istnieje (i nic w nim nie powstaje) - liczy się system plików, na którym powstanie.
        Assert.NotNull(RemoteOpenGuard.NotEnoughSpace("/dev/shm/explorer3000-nie-istnieje", "film.mkv", shm + (64 << 20)));
    }

    // ---------------------------------------------------------------- świeżość kopii

    [Fact]
    public void One_day_ago_is_written_in_the_singular()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

        Assert.Equal("1 dzień temu", SyncFreshness.Ago(now.AddHours(-30), now));
    }
}
