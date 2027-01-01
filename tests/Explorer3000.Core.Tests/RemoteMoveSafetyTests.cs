using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Przenoszenie i kopiowanie z udziałem serwera (RemoteTransfer): źródło znika tylko wtedy, gdy wszystko z niego
/// naprawdę dotarło. Serwer: atrapa WebDAV na 127.0.0.1.
/// </summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class RemoteMoveSafetyTests : IDisposable
{
    readonly AuditNetFakeDav _dav = new();
    readonly RemoteConnection _c;
    readonly AuditNetRemoteScope _scope;
    readonly string _tmp = Directory.CreateTempSubdirectory("e3k-ruch").FullName;
    readonly List<string> _trashed = new();

    public RemoteMoveSafetyTests()
    {
        _c = _dav.Connection();
        _scope = new AuditNetRemoteScope(_c);
        _dav.AddDir("/cel");
    }

    public void Dispose()
    {
        _scope.Dispose();
        _dav.Dispose();
        try
        {
            if (!OperatingSystem.IsWindows())
                foreach (var d in Directory.EnumerateDirectories(_tmp, "zamkniety", SearchOption.AllDirectories))
                    File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(_tmp, true);
        }
        catch { }
    }

    string Uri(string path) => RemotePath.Format(_c, path);

    string Local(string relative, string? text = null)
    {
        var p = Path.Combine(_tmp, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        if (text != null) File.WriteAllText(p, text);
        else Directory.CreateDirectory(p);
        return p;
    }

    async Task<RemoteResult> Run(RemotePlan plan, bool overwrite = true) =>
        await RemoteTransfer.ExecuteAsync(plan, overwrite, null, paths =>
        {
            _trashed.AddRange(paths);
            return Task.CompletedTask;
        }, CancellationToken.None);

    Task<RemotePlan> Plan(bool move, params string[] sources) =>
        RemoteTransfer.PlanAsync(sources, Uri("/cel"), move, CancellationToken.None);

    /// <summary>Podłączony dysk w przenoszonym folderze szedł cały na serwer, choć ze źródła i tak nie znikał. Uruchamia: tools/test-fs.sh.</summary>
    [Fact]
    public async Task Move_to_a_server_leaves_a_mounted_disk_alone()
    {
        if (Environment.GetEnvironmentVariable("E3K_MOUNTED_DIR") is not { } tree) return;
        var src = Path.Combine(tree, "Serwery");
        File.WriteAllText(Path.Combine(src, "lista.txt"), "moje");
        var onDisk = Path.Combine(src, "nas", "film.mkv");
        File.WriteAllText(onDisk, "duży");

        var r = await Run(await Plan(true, src));

        Assert.Contains("nas", Assert.Single(r.Errors));
        Assert.Empty(_trashed);
        Assert.Equal("moje", _dav.Text("/cel/Serwery/lista.txt"));
        Assert.DoesNotContain(_dav.Nodes.Keys, k => k.Contains("nas"));
        Assert.True(File.Exists(onDisk));

        // Kopiowanie bierze wszystko, także z podłączonego dysku.
        Assert.Contains((await Plan(false, src)).Steps, s => s.Source == onDisk);
        File.Delete(onDisk);
        File.Delete(Path.Combine(src, "lista.txt"));
    }

    [Fact]
    public async Task Move_of_complete_folder_removes_the_source()
    {
        var src = Local("dane");
        Local("dane/a.txt", "AAA");
        Local("dane/pod/b.txt", "BBB");
        Local("dane/pusty");

        var r = await Run(await Plan(true, src));

        Assert.Empty(r.Errors);
        Assert.Equal(new[] { src }, _trashed);
        Assert.Equal("BBB", _dav.Text("/cel/dane/pod/b.txt"));
    }

    [Fact]
    public async Task File_added_to_the_source_during_move_keeps_the_source()
    {
        var src = Local("dane");
        Local("dane/a.txt", "AAA");
        var plan = await Plan(true, src);
        Local("dane/nowy.txt", "dopisany po zaplanowaniu"); // np. program zapisał zdjęcie w trakcie przenoszenia

        var r = await Run(plan);

        Assert.Single(r.Errors);
        Assert.Empty(_trashed);
    }

    [Fact]
    public async Task File_rewritten_with_the_same_size_and_date_keeps_the_source()
    {
        var src = Local("dane");
        var file = Local("dane/kontener.hc", "STARE");
        var date = File.GetLastWriteTimeUtc(file);
        var plan = await Plan(true, src);
        _dav.Hook = (ctx, path, _) =>
        {
            // Zapis w trakcie przenoszenia, który zachowuje rozmiar i datę (kontenery szyfrowane tak robią).
            if (ctx.Request.HttpMethod == "PUT")
            {
                Thread.Sleep(20);
                File.WriteAllText(file, "NOWE!");
                File.SetLastWriteTimeUtc(file, date);
            }
            return false;
        };

        var r = await Run(plan);

        if (OperatingSystem.IsWindows()) return;
        Assert.Single(r.Errors);
        Assert.Empty(_trashed);
    }

    [Fact]
    public async Task File_added_while_other_sources_are_verified_keeps_its_folder()
    {
        var first = Local("pierwszy");
        Local("pierwszy/a.txt", "AAA");
        var second = Local("drugi");
        Local("drugi/pod/b.txt", "BBB");
        var plan = await Plan(true, first, second);
        _dav.Hook = (ctx, path, _) =>
        {
            // Sprawdzanie drugiego elementu (lista w celu) - po tym, jak pierwszy już przeszedł.
            if (ctx.Request.HttpMethod == "PROPFIND" && path == "/cel/drugi/pod" && _dav.Text("/cel/drugi/pod/b.txt") != null)
                Local("pierwszy/nowy.txt", "dopisany w ostatniej chwili");
            return false;
        };

        var r = await Run(plan);

        Assert.Single(r.Errors);
        Assert.Equal(new[] { second }, _trashed);
    }

    [Fact]
    public async Task Download_of_a_very_long_name_works_and_leaves_other_part_files_alone()
    {
        var name = new string('a', 250);
        _dav.AddDir("/zrodlo");
        _dav.AddFile("/zrodlo/" + name, "DLUGA");
        _dav.AddFile("/zrodlo/film.bin", "NOWY");
        var target = Local("pobrane");
        var own = Local("pobrane/film.bin.e3k-part", "plik użytkownika");

        var plan = await RemoteTransfer.PlanAsync(new[] { Uri("/zrodlo/" + name), Uri("/zrodlo/film.bin") }, target, false, CancellationToken.None);
        var r = await Run(plan);

        Assert.Empty(r.Errors);
        Assert.Equal("DLUGA", File.ReadAllText(Path.Combine(target, name)));
        Assert.Equal("plik użytkownika", File.ReadAllText(own));
        Assert.Equal(3, Directory.GetFiles(target).Length);
    }

    [Fact]
    public async Task Pipe_in_a_folder_is_reported_instead_of_hanging_the_upload()
    {
        if (OperatingSystem.IsWindows()) return;
        var src = Local("dane");
        Local("dane/a.txt", "AAA");
        using (var mkfifo = System.Diagnostics.Process.Start("mkfifo", Path.Combine(src, "potok"))) mkfifo.WaitForExit();

        var r = await Task.Run(async () => await Run(await Plan(true, src))).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Contains("potok", Assert.Single(r.Errors));
        Assert.Empty(_trashed);
        Assert.Equal("AAA", _dav.Text("/cel/dane/a.txt"));
    }

    [Fact]
    public async Task Two_downloads_to_one_name_at_once_never_lose_a_file()
    {
        _dav.AddDir("/a");
        _dav.AddDir("/b");
        _dav.AddFile("/a/plik.txt", "z a");
        _dav.AddFile("/b/plik.txt", "z b");
        for (int round = 0; round < 150; round++)
        {
            var target = Local($"runda{round}");
            var first = await RemoteTransfer.PlanAsync(new[] { Uri("/a/plik.txt") }, target, false, CancellationToken.None);
            var second = await RemoteTransfer.PlanAsync(new[] { Uri("/b/plik.txt") }, target, false, CancellationToken.None);

            var r = await Task.WhenAll(Task.Run(() => Run(first, overwrite: false)), Task.Run(() => Run(second, overwrite: false)));

            Assert.Equal(1, r.Sum(x => x.Done));
            Assert.Single(r.SelectMany(x => x.Errors));
            Assert.Equal(new[] { "plik.txt" }, Directory.GetFiles(target).Select(Path.GetFileName));
        }
    }

    [Fact]
    public async Task File_changed_during_move_keeps_the_source()
    {
        var src = Local("dane");
        var file = Local("dane/dziennik.log", "wiersz 1\n");
        var plan = await Plan(true, src);
        File.AppendAllText(file, "wiersz 2\n");

        var r = await Run(plan);

        Assert.Single(r.Errors);
        Assert.Empty(_trashed);
    }

    [Fact]
    public async Task Server_that_silently_loses_a_file_keeps_the_source()
    {
        var src = Local("dane");
        Local("dane/a.txt", "AAA");
        Local("dane/b.txt", "BBB");
        _dav.Hook = (ctx, path, _) =>
        {
            if (ctx.Request.HttpMethod != "PUT" || !path.Contains("/b.txt", StringComparison.Ordinal)) return false; // także plik tymczasowy
            AuditNetFakeDav.Reply(ctx, 201); // „przyjęty”, ale nie zapisany
            return true;
        };

        var r = await Run(await Plan(true, src));

        Assert.Single(r.Errors);
        Assert.Empty(_trashed);
    }

    [Fact]
    public async Task Link_to_folder_inside_the_source_is_reported_and_keeps_the_source()
    {
        if (OperatingSystem.IsWindows()) return; // dowiązania symboliczne wymagają tam uprawnień
        var outside = Local("poza");
        Local("poza/wazne.txt", "x");
        var src = Local("dane");
        Local("dane/a.txt", "AAA");
        Directory.CreateSymbolicLink(Path.Combine(src, "skrot"), outside);

        var r = await Run(await Plan(true, src));

        Assert.Contains(r.Errors, e => e.Contains("skrot"));
        Assert.Empty(_trashed);
        Assert.True(File.Exists(Path.Combine(outside, "wazne.txt")));
    }

    [Fact]
    public async Task Selected_link_to_folder_is_copied_with_its_contents()
    {
        if (OperatingSystem.IsWindows()) return;
        var real = Local("prawdziwy");
        Local("prawdziwy/a.txt", "AAA");
        var link = Path.Combine(_tmp, "skrot");
        Directory.CreateSymbolicLink(link, real);

        var r = await Run(await Plan(false, link));

        Assert.Empty(r.Errors);
        Assert.Equal("AAA", _dav.Text("/cel/skrot/a.txt"));
    }

    [Fact]
    public async Task Link_to_file_is_uploaded_with_the_size_of_its_target()
    {
        if (OperatingSystem.IsWindows()) return;
        var real = Local("prawdziwy.txt", new string('x', 5000));
        var src = Local("dane");
        File.CreateSymbolicLink(Path.Combine(src, "skrot.txt"), real);

        var plan = await Plan(true, src);
        var r = await Run(plan);

        Assert.Equal(5000, plan.TotalBytes);
        Assert.Empty(r.Errors);
        Assert.Equal(new[] { src }, _trashed);
        Assert.True(File.Exists(real));
    }

    [Fact]
    public async Task Unreadable_subfolder_is_reported_and_keeps_the_source()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var src = Local("dane");
        Local("dane/a.txt", "AAA");
        Local("dane/zamkniety/tajne.txt", "nie da się wylistować");
        File.SetUnixFileMode(Path.Combine(src, "zamkniety"), UnixFileMode.None);

        var r = await Run(await Plan(true, src));

        Assert.Contains(r.Errors, e => e.Contains("zamkniety"));
        Assert.Empty(_trashed);
        Assert.Equal("AAA", _dav.Text("/cel/dane/a.txt"));
    }

    [Fact]
    public async Task Two_sources_with_the_same_name_are_not_both_deleted()
    {
        // Np. z wyników wyszukiwania: dwa różne „raport.txt” przenoszone do jednego folderu.
        var one = Local("2025/raport.txt", "raport za 2025");
        var two = Local("2026/raport.txt", "raport za 2026, inny");

        var r = await Run(await Plan(true, one, two));

        // Na serwerze jest tylko jeden z nich - drugi nie może zniknąć z dysku.
        Assert.DoesNotContain(one, _trashed);
        Assert.NotEmpty(r.Errors);
    }

    [Fact]
    public async Task File_that_appeared_on_the_server_after_planning_is_not_overwritten()
    {
        var src = Local("notatki.txt", "moje");
        var plan = await Plan(true, src); // w celu nic nie ma, więc o nic nie pytamy
        _dav.AddFile("/cel/notatki.txt", "cudze, dopiero co zapisane");

        var r = await Run(plan);

        Assert.Single(r.Errors);
        Assert.Empty(_trashed);
        Assert.Equal("cudze, dopiero co zapisane", _dav.Text("/cel/notatki.txt"));
    }

    [Fact]
    public async Task File_that_appeared_on_disk_after_planning_is_not_overwritten()
    {
        _dav.AddFile("/zrodlo.txt", "z serwera");
        var target = Local("pobrane");
        var plan = await RemoteTransfer.PlanAsync(new[] { Uri("/zrodlo.txt") }, target, isMove: true, CancellationToken.None);
        var file = Local("pobrane/zrodlo.txt", "zapisane przez inny program");

        var r = await Run(plan);

        Assert.Single(r.Errors);
        Assert.Equal("zapisane przez inny program", File.ReadAllText(file));
        Assert.Equal("z serwera", _dav.Text("/zrodlo.txt")); // źródło zostaje
        Assert.Equal(new[] { Path.GetFullPath(file) }, Directory.GetFiles(target));
    }

    [Fact]
    public async Task File_stays_on_the_server_when_the_disk_does_not_take_the_download()
    {
        _dav.AddFile("/zrodlo.txt", "z serwera");
        var plan = await RemoteTransfer.PlanAsync(new[] { Uri("/zrodlo.txt") }, Local("pobrane"), isMove: true, CancellationToken.None);
        WriteOut.Broken.Value = true;
        RemoteResult r;
        try { r = await Run(plan); }
        finally { WriteOut.Broken.Value = false; }

        Assert.Single(r.Errors);
        Assert.Equal("z serwera", _dav.Text("/zrodlo.txt"));
    }

    [Fact]
    public async Task File_changed_on_the_server_since_download_is_detected()
    {
        _dav.AddFile("/umowa.txt", "wersja pobrana");
        var stamp = RemoteStamp.Of(await Remote.StatAsync(Uri("/umowa.txt")));

        Assert.False(await RemoteStamp.ChangedAsync(Uri("/umowa.txt"), stamp));
        _dav.AddFile("/umowa.txt", "wersja zapisana przez kogoś innego");
        Assert.True(await RemoteStamp.ChangedAsync(Uri("/umowa.txt"), stamp));
        _dav.Nodes.TryRemove("/umowa.txt", out _);
        Assert.True(await RemoteStamp.ChangedAsync(Uri("/umowa.txt"), stamp));
    }

    [Fact]
    public async Task Move_onto_the_same_file_seen_through_another_account_does_not_delete_it()
    {
        // Dwa konta (albo WebDAV i SFTP) widzą ten sam folder: „przenieś” i „Zastąp” nadpisuje plik nim samym,
        // a usunięcie źródła skasowałoby jedyną kopię.
        var other = _dav.Connection("drugi");
        Remote.Connections = () => new[] { _c, other };
        _dav.AddDir("/wspolne");
        _dav.AddFile("/wspolne/jedyny.txt", "JEDYNA KOPIA");

        var plan = await RemoteTransfer.PlanAsync(new[] { Uri("/wspolne/jedyny.txt") }, RemotePath.Format(other, "/wspolne"), isMove: true, CancellationToken.None);
        var r = await Run(plan);
        Remote.Disconnect(other);

        Assert.Equal("JEDYNA KOPIA", _dav.Text("/wspolne/jedyny.txt"));
        Assert.Single(r.Errors);
    }

    [Fact]
    public async Task Rename_answered_with_207_is_an_error()
    {
        // 207 przy MOVE: folder przeniesiony tylko częściowo.
        _dav.AddDir("/dane");
        _dav.Hook = (ctx, _, _) =>
        {
            if (ctx.Request.HttpMethod != "MOVE") return false;
            AuditNetFakeDav.Reply(ctx, 207, "<?xml version=\"1.0\"?><d:multistatus xmlns:d=\"DAV:\"/>");
            return true;
        };

        await Assert.ThrowsAnyAsync<IOException>(() => Remote.RenameAsync(Uri("/dane"), Uri("/cel/dane")));
    }
}

/// <summary>Nazwy z serwera jako nazwy plików na dysku.</summary>
public sealed class RemoteLocalNameTests
{
    [Theory]
    [InlineData("zwykła nazwa.txt", true)]
    [InlineData("...trzy kropki", true)]
    [InlineData("..", false)]
    [InlineData(".", false)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData("..\\..\\x", false)]
    [InlineData("x\\..", false)]
    public void Names_that_could_leave_the_folder_are_refused(string name, bool safe) =>
        Assert.Equal(safe, RemotePath.IsSafeLocalName(name));

    [Theory]
    [InlineData("raport.txt")]
    [InlineData("..\\..\\x")]
    [InlineData("a\\b.txt")]
    public void Local_name_of_a_server_file_is_always_a_single_safe_name(string name)
    {
        var c = new RemoteConnection { Protocol = RemoteProtocol.Sftp, Host = "nas.lan", Port = 22, User = "jan" };
        var local = RemotePath.LocalName(RemotePath.Combine(RemotePath.Format(c, "/dom"), name));
        Assert.True(RemotePath.IsSafeLocalName(local), local);
        Assert.Equal(local, Path.GetFileName(local));
    }
}

/// <summary>known_hosts trzymany jako dowiązanie (np. menedżer plików konfiguracyjnych) zostaje dowiązaniem.</summary>
public sealed class KnownHostsLinkTests
{
    [Fact]
    public void Adding_a_key_writes_through_a_symlinked_known_hosts()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("e3k-kh-link").FullName;
        try
        {
            var real = Path.Combine(dir, "prawdziwy_known_hosts");
            var link = Path.Combine(dir, "known_hosts");
            File.WriteAllText(real, "");
            File.CreateSymbolicLink(link, real);
            var type = "ssh-ed25519"u8.ToArray();
            byte[] blob = [0, 0, 0, (byte)type.Length, .. type, 0, 0, 0, 4, 1, 2, 3, 4];

            KnownHosts.Add(link, "nas.lan", blob, hash: false);

            Assert.Equal(real, new FileInfo(link).LinkTarget);
            Assert.Contains("nas.lan ssh-ed25519", File.ReadAllText(real));
        }
        finally { Directory.Delete(dir, true); }
    }
}
