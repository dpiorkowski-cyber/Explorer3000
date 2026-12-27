using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Operacje na plikach przez SFTP wobec prywatnego sshd na 127.0.0.1 (<see cref="SshServerFixture"/>): „serwer”
/// to zwykły folder na dysku, więc test widzi, co naprawdę zostało usunięte albo zmienione.
/// </summary>
[Collection("SshServer")]
public sealed class RemoteSftpSafetyTests : IDisposable
{
    readonly SshServerFixture _s;
    readonly RemoteConnection _c;
    readonly string _root = Directory.CreateTempSubdirectory("e3k-sftp-pliki").FullName;

    public RemoteSftpSafetyTests(SshServerFixture s)
    {
        _s = s;
        _c = new RemoteConnection
        {
            Name = "devtest", Protocol = RemoteProtocol.Sftp, Host = "devtest", Port = s.Port, User = s.User,
            Auth = RemoteAuth.Key, KeyPath = s.Available ? s.Key("user_rsa") : null,
        };
        Remote.Secrets = null;
        Remote.ConfirmHostKey = _ => true;
        Remote.AskSecret = null;
        Remote.ConnectionChanged = null;
        Remote.Connections = () => new[] { _c };
        if (!s.Available) return;
        s.AgentClear();
        File.Delete(s.Key("known_hosts"));
        s.Config(agent: false);
    }

    public void Dispose()
    {
        Remote.Disconnect(_c);
        Remote.ConfirmHostKey = null;
        Remote.Connections = null;
        try { Directory.Delete(_root, true); } catch { }
    }

    string Uri(string path) => RemotePath.Format(_c, path);

    string Dir(string name)
    {
        var d = Path.Combine(_root, name);
        Directory.CreateDirectory(d);
        return d;
    }

    static string Write(string path, string text)
    {
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task Rsa_key_file_without_agent_logs_in()
    {
        if (!_s.Available) return;
        // Samo logowanie: OpenSSH od 8.8 nie przyjmuje podpisu ssh-rsa (SHA-1).
        Assert.True(await Remote.ExistsAsync(Uri(_root)));
    }

    [Fact]
    public async Task Shortcuts_on_the_server_are_links_and_replace_nothing()
    {
        if (!_s.Available) return;
        var file = Write(Path.Combine(Dir("dane"), "raport 100%.txt"), "treść");
        var folder = Dir("zdjecia");
        Write(Path.Combine(Dir("cel"), "raport 100%.txt"), "cudzy");

        var beside = await Shortcuts.CreateAsync(new[] { Uri(file), Uri(folder) }, null);
        var there = await Shortcuts.CreateAsync(new[] { Uri(file), Uri(folder), Uri(Path.Combine(_root, "nie ma")) }, Uri(Path.Combine(_root, "cel")));

        Assert.Empty(beside.Errors);
        Assert.Equal(new[] { Uri(Path.Combine(_root, "dane", "raport 100% - skrót.txt")), Uri(folder + " - skrót") }, beside.Created);
        Assert.Equal(file, new FileInfo(Path.Combine(_root, "dane", "raport 100% - skrót.txt")).LinkTarget);
        Assert.Equal(folder, new FileInfo(folder + " - skrót").LinkTarget);
        Assert.Contains("nie ma", Assert.Single(there.Errors));
        Assert.Equal(file, new FileInfo(Path.Combine(_root, "cel", "raport 100% - skrót.txt")).LinkTarget);
        Assert.Equal(folder, new FileInfo(Path.Combine(_root, "cel", "zdjecia")).LinkTarget);
        Assert.Equal("cudzy", File.ReadAllText(Path.Combine(_root, "cel", "raport 100%.txt")));
        Assert.Empty(there.Undoable);
        // Ostatnia zapora, gdy nazwę zajmie ktoś w tej samej chwili: serwer odmawia, plik zostaje.
        await Assert.ThrowsAnyAsync<Exception>(() => Remote.CreateLinkAsync(Uri(folder), Uri(file)));
        Assert.Equal("treść", File.ReadAllText(file));
    }

    [Fact]
    public async Task Delete_link_to_folder_removes_only_the_link()
    {
        if (!_s.Available) return;
        var real = Dir("zdjecia");
        Write(Path.Combine(real, "jedyne.jpg"), "JEDYNA KOPIA");
        var link = Path.Combine(_root, "skrot");
        Directory.CreateSymbolicLink(link, real);

        await Remote.DeleteAsync(Uri(link));

        Assert.True(File.Exists(Path.Combine(real, "jedyne.jpg")), "usunięto zawartość celu dowiązania");
        Assert.False(Path.Exists(link));
    }

    [Fact]
    public async Task Delete_folder_keeps_what_its_links_point_to()
    {
        if (!_s.Available) return;
        var photos = Dir("zdjęcia");
        Write(Path.Combine(photos, "jedyne.jpg"), "JEDYNA KOPIA");
        var file = Write(Path.Combine(_root, "ważny.txt"), "ważny");
        var work = Dir("praca");
        Dir("praca/sub");
        Write(Path.Combine(work, "a.txt"), "a");
        Directory.CreateSymbolicLink(Path.Combine(work, "skrót"), photos);
        Directory.CreateSymbolicLink(Path.Combine(work, "sub", "skrót"), photos);
        File.CreateSymbolicLink(Path.Combine(work, "plik"), file);

        await Remote.DeleteAsync(Uri(work));

        Assert.False(Path.Exists(work));
        Assert.Equal("JEDYNA KOPIA", File.ReadAllText(Path.Combine(photos, "jedyne.jpg")));
        Assert.Equal("ważny", File.ReadAllText(file));
    }

    [Fact]
    public async Task Delete_link_to_file_removes_only_the_link()
    {
        if (!_s.Available) return;
        var real = Write(Path.Combine(_root, "umowa.pdf"), "ORYGINAŁ");
        var link = Path.Combine(_root, "skrot.pdf");
        File.CreateSymbolicLink(link, real);

        await Remote.DeleteAsync(Uri(link));

        Assert.True(File.Exists(real), "usunięto cel dowiązania zamiast dowiązania");
        Assert.Null(new FileInfo(link).LinkTarget);
    }

    [Fact]
    public async Task Delete_broken_link_works()
    {
        if (!_s.Available) return;
        var link = Path.Combine(_root, "martwy");
        File.CreateSymbolicLink(link, Path.Combine(_root, "nie-ma-mnie"));

        await Remote.DeleteAsync(Uri(link));

        Assert.Null(new FileInfo(link).LinkTarget);
    }

    [Fact]
    public async Task Rename_link_renames_the_link_not_its_target()
    {
        if (!_s.Available) return;
        var real = Write(Path.Combine(_root, "cel.txt"), "x");
        var link = Path.Combine(_root, "skrot.txt");
        File.CreateSymbolicLink(link, real);

        await Remote.RenameAsync(Uri(link), Uri(Path.Combine(_root, "nowy-skrot.txt")));

        Assert.True(File.Exists(real), "przeniesiono cel dowiązania");
        Assert.Equal(real, new FileInfo(Path.Combine(_root, "nowy-skrot.txt")).LinkTarget);
    }

    [Fact]
    public async Task Stat_and_list_report_links()
    {
        if (!_s.Available) return;
        var real = Dir("cel");
        Write(Path.Combine(real, "a.txt"), "x");
        var box = Dir("pudlo");
        Directory.CreateSymbolicLink(Path.Combine(box, "skrot"), real);

        var st = await Remote.StatAsync(Uri(Path.Combine(box, "skrot")));
        Assert.NotNull(st);
        Assert.True(st!.IsLink);
        Assert.True(st.IsDirectory);
        var listed = Assert.Single(await Remote.ListAsync(Uri(box)));
        Assert.True(listed.IsLink);
        Assert.True(listed.IsDirectory);
    }

    [Fact]
    public async Task Move_folder_with_link_to_folder_from_server_keeps_the_target_of_the_link()
    {
        if (!_s.Available) return;
        var outside = Dir("poza");
        Write(Path.Combine(outside, "wazne.txt"), "NIE RUSZAĆ");
        var src = Dir("przenoszony");
        Write(Path.Combine(src, "a.txt"), "a");
        Directory.CreateSymbolicLink(Path.Combine(src, "skrot"), outside);
        var single = Write(Path.Combine(_root, "osobny.txt"), "CEL PLIKU");
        File.CreateSymbolicLink(Path.Combine(src, "skrot.txt"), single);
        var target = Dir("pobrane");

        var plan = await RemoteTransfer.PlanAsync(new[] { Uri(src) }, target, isMove: true, CancellationToken.None);
        await RemoteTransfer.ExecuteAsync(plan, overwrite: false, null, null, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(outside, "wazne.txt")), "przeniesienie skasowało cel dowiązania do folderu");
        Assert.True(File.Exists(single), "przeniesienie skasowało cel dowiązania do pliku");
        Assert.Equal("CEL PLIKU", File.ReadAllText(Path.Combine(target, "przenoszony", "skrot.txt")));
        Assert.Equal("a", File.ReadAllText(Path.Combine(target, "przenoszony", "a.txt")));
    }

    [Fact]
    public async Task File_with_backslash_in_its_name_is_deleted_itself_not_a_file_in_a_folder()
    {
        if (!_s.Available || OperatingSystem.IsWindows()) return;
        // Tak wyglądają pliki po rozpakowaniu na Linuksie źle spakowanego zipa z Windows: „\” jest częścią nazwy.
        var box = Dir("paczka");
        var other = Dir("paczka/zdjecia");
        var precious = Write(Path.Combine(other, "wazne.jpg"), "JEDYNE ZDJĘCIE");
        var odd = Write(Path.Combine(box, "zdjecia\\wazne.jpg"), "śmieć z rozpakowania");

        var listed = (await Remote.ListAsync(Uri(box))).Single(e => !e.IsDirectory);
        await Remote.DeleteAsync(RemotePath.Combine(Uri(box), listed.Name));

        Assert.True(File.Exists(precious), "usunięto inny plik niż wybrany");
        Assert.False(File.Exists(odd));
    }
}
