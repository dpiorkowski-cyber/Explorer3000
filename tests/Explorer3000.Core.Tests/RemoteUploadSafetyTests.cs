using System.Net;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>Plik do wysłania, który urywa się w połowie (jak zerwane połączenie albo błąd dysku).</summary>
sealed class BrokenStream(int size, int failAfter) : Stream
{
    long _position;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => size;
    public override long Position { get => _position; set => _position = value; }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_position >= failAfter) throw new IOException("zerwane w połowie");
        int n = (int)Math.Min(count, failAfter - _position);
        Array.Fill(buffer, (byte)'N', offset, n);
        _position += n;
        return n;
    }
    public override long Seek(long offset, SeekOrigin origin) =>
        _position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _position + offset, _ => size + offset };
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Wysyłanie przez SFTP (prywatny sshd): nieudane nie zostawia połowy pliku pod docelową nazwą.</summary>
[Collection("SshServer")]
public sealed class RemoteSftpUploadTests : IDisposable
{
    readonly SshServerFixture _s;
    readonly RemoteConnection _c;
    readonly string _root = Directory.CreateTempSubdirectory("e3k-sftp-wysylka").FullName;

    public RemoteSftpUploadTests(SshServerFixture s)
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
        try
        {
            if (!OperatingSystem.IsWindows())
                foreach (var d in Directory.EnumerateDirectories(_root))
                    File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(_root, true);
        }
        catch { }
    }

    string Uri(string path) => RemotePath.Format(_c, path);
    string File_(string name) => Path.Combine(_root, name);
    string[] Names() => Directory.GetFileSystemEntries(_root).Select(Path.GetFileName).Order().ToArray()!;

    static MemoryStream Text(string s) => new(System.Text.Encoding.UTF8.GetBytes(s));

    [Fact]
    public async Task Broken_upload_over_existing_file_keeps_the_old_content()
    {
        if (!_s.Available) return;
        File.WriteAllText(File_("raport.txt"), "stara, cała wersja");

        await Assert.ThrowsAnyAsync<Exception>(() => Remote.UploadAsync(new BrokenStream(300_000, 100_000), Uri(File_("raport.txt")), overwrite: true, null));

        Assert.Equal("stara, cała wersja", File.ReadAllText(File_("raport.txt")));
        Assert.Equal(new[] { "raport.txt" }, Names());
    }

    [Fact]
    public async Task Broken_upload_of_new_file_leaves_nothing_under_its_name()
    {
        if (!_s.Available) return;

        await Assert.ThrowsAnyAsync<Exception>(() => Remote.UploadAsync(new BrokenStream(300_000, 100_000), Uri(File_("nowy.bin")), overwrite: true, null));

        Assert.Empty(Names());
    }

    [Fact]
    public async Task Replacing_a_file_keeps_its_permissions()
    {
        if (!_s.Available || OperatingSystem.IsWindows()) return;
        File.WriteAllText(File_("skrypt.sh"), "#!/bin/sh\necho 1\n");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        File.SetUnixFileMode(File_("skrypt.sh"), mode);

        await Remote.UploadAsync(Text("#!/bin/sh\necho 2\n"), Uri(File_("skrypt.sh")), overwrite: true, null);

        Assert.Equal("#!/bin/sh\necho 2\n", File.ReadAllText(File_("skrypt.sh")));
        Assert.Equal(mode, File.GetUnixFileMode(File_("skrypt.sh")));
        Assert.Equal(new[] { "skrypt.sh" }, Names());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_from_disk_onto_itself_seen_through_the_server_keeps_the_only_copy(bool whole)
    {
        if (!_s.Available) return;
        // Jak dysk sshfs: ścieżka lokalna i adres na serwerze to ten sam folder.
        var dir = Directory.CreateDirectory(File_("album")).FullName;
        var file = Path.Combine(dir, "zdjecie.jpg");
        File.WriteAllText(file, "JEDYNA KOPIA");
        // Pełne sekundy (jak z archiwum albo z karty): po przywróceniu daty przez serwer nic nie widać.
        File.SetLastWriteTime(file, new DateTime(2026, 1, 2, 3, 4, 5));
        var removed = new List<string>();

        var source = whole ? dir : file;
        var plan = await RemoteTransfer.PlanAsync(new[] { source }, Uri(whole ? _root : dir), isMove: true, CancellationToken.None);
        var r = await RemoteTransfer.ExecuteAsync(plan, overwrite: true, null,
            paths => { removed.AddRange(paths); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Empty(removed);
        Assert.Contains("ten sam plik", Assert.Single(r.Errors));
        Assert.Equal("JEDYNA KOPIA", File.ReadAllText(file));
        Assert.Equal(new[] { "zdjecie.jpg" }, Directory.GetFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Move_from_disk_replacing_a_different_server_file_still_moves()
    {
        if (!_s.Available) return;
        var local = Directory.CreateDirectory(File_("lokalne")).FullName;
        var server = Directory.CreateDirectory(File_("serwer")).FullName;
        File.WriteAllText(Path.Combine(local, "plan.txt"), "nowy");
        File.WriteAllText(Path.Combine(server, "plan.txt"), "stary");
        var removed = new List<string>();

        var plan = await RemoteTransfer.PlanAsync(new[] { Path.Combine(local, "plan.txt") }, Uri(server), isMove: true, CancellationToken.None);
        var r = await RemoteTransfer.ExecuteAsync(plan, overwrite: true, null,
            paths => { removed.AddRange(paths); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Empty(r.Errors);
        Assert.Equal(new[] { Path.Combine(local, "plan.txt") }, removed);
        Assert.Equal("nowy", File.ReadAllText(Path.Combine(server, "plan.txt")));
        Assert.Equal(new[] { "plan.txt" }, Directory.GetFileSystemEntries(server).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Upload_through_a_link_writes_its_target_and_keeps_the_link()
    {
        if (!_s.Available || OperatingSystem.IsWindows()) return;
        File.WriteAllText(File_("cel.txt"), "stare");
        File.CreateSymbolicLink(File_("skrot.txt"), File_("cel.txt"));

        await Remote.UploadAsync(Text("nowe"), Uri(File_("skrot.txt")), overwrite: true, null);

        Assert.Equal("nowe", File.ReadAllText(File_("cel.txt")));
        Assert.Equal(File_("cel.txt"), new FileInfo(File_("skrot.txt")).LinkTarget);
    }

    [Fact]
    public async Task Writable_file_in_read_only_folder_is_still_saved()
    {
        if (!_s.Available || OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var dir = Directory.CreateDirectory(Path.Combine(_root, "tylko-odczyt")).FullName;
        var file = Path.Combine(dir, "konfiguracja.ini");
        File.WriteAllText(file, "a=1");
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        await Remote.UploadAsync(Text("a=2"), Uri(file), overwrite: true, null);

        Assert.Equal("a=2", File.ReadAllText(file));
    }

    [Fact]
    public async Task Upload_without_overwrite_refuses_and_keeps_the_file()
    {
        if (!_s.Available) return;
        File.WriteAllText(File_("jest.txt"), "nie ruszać");

        var ex = await Assert.ThrowsAnyAsync<IOException>(() => Remote.UploadAsync(Text("x"), Uri(File_("jest.txt")), overwrite: false, null));

        Assert.Contains("jest.txt", ex.Message);
        Assert.Equal("nie ruszać", File.ReadAllText(File_("jest.txt")));
        Assert.Equal(new[] { "jest.txt" }, Names());
    }
}

/// <summary>Wysyłanie przez FTPS (wbudowany serwer programu na 127.0.0.1).</summary>
[Collection(AuditRemoteStatics.Name)]
public sealed class RemoteFtpUploadTests : IDisposable
{
    const string Pass = "e3k-test-ftps-1";
    readonly string _root = Directory.CreateTempSubdirectory("e3k-ftps-wysylka").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    async Task With(Func<Func<string, string>, Task> test)
    {
        var secrets = new MemSecretStore();
        var port = TestPorts.Free();
        var share = new SharedFolder { Name = "t", Path = _root, Protocol = ShareProtocol.Ftps, Login = ShareLogin.Password, User = "jan", ReadOnly = false, Port = port };
        using var cert = ShareCertificate.Create();
        await using var server = new FtpsShareServer(share, Pass, cert);
        await server.StartAsync(IPAddress.Loopback);
        var c = new RemoteConnection { Name = "t", Protocol = RemoteProtocol.Ftps, Host = "127.0.0.1", Port = port, User = "jan", Auth = RemoteAuth.Password };
        secrets.Set(c.CredentialTarget, c.User, Pass);
        var (beforeSecrets, beforeCert, beforeList) = (Remote.Secrets, Remote.ConfirmCertificate, Remote.Connections);
        Remote.Secrets = secrets;
        Remote.ConfirmCertificate = _ => true;
        Remote.Connections = () => new[] { c };
        try { await test(path => RemotePath.Format(c, path)); }
        finally
        {
            Remote.Disconnect(c);
            (Remote.Secrets, Remote.ConfirmCertificate, Remote.Connections) = (beforeSecrets, beforeCert, beforeList);
        }
    }

    [Fact]
    public Task Broken_upload_over_existing_file_keeps_the_old_content() => With(async uri =>
    {
        var file = Path.Combine(_root, "raport.txt");
        File.WriteAllText(file, "stara, cała wersja");

        await Assert.ThrowsAnyAsync<Exception>(() => Remote.UploadAsync(new BrokenStream(300_000, 100_000), uri("/raport.txt"), overwrite: true, null));

        Assert.True(File.Exists(file), "stary plik zniknął");
        Assert.Equal("stara, cała wersja", File.ReadAllText(file));
    });

    [Fact]
    public Task Replacing_and_creating_files_works_without_leftovers() => With(async uri =>
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "stare");

        await Remote.UploadAsync(new MemoryStream("nowe"u8.ToArray()), uri("/a.txt"), overwrite: true, null);
        await Remote.UploadAsync(new MemoryStream("drugi"u8.ToArray()), uri("/b.txt"), overwrite: false, null);
        await Assert.ThrowsAnyAsync<IOException>(() => Remote.UploadAsync(new MemoryStream("x"u8.ToArray()), uri("/b.txt"), overwrite: false, null));

        Assert.Equal("nowe", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.Equal("drugi", File.ReadAllText(Path.Combine(_root, "b.txt")));
        Assert.Equal(new[] { "a.txt", "b.txt" }, Directory.GetFileSystemEntries(_root).Select(Path.GetFileName).Order().ToArray());
    });

    [Fact]
    public Task Writable_file_in_read_only_folder_is_still_saved() => With(async uri =>
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        var dir = Directory.CreateDirectory(Path.Combine(_root, "tylko-odczyt")).FullName;
        var file = Path.Combine(dir, "konfiguracja.ini");
        File.WriteAllText(file, "a=1");
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await Remote.UploadAsync(new MemoryStream("a=2"u8.ToArray()), uri("/tylko-odczyt/konfiguracja.ini"), overwrite: true, null);
            Assert.Equal("a=2", File.ReadAllText(file));
        }
        finally { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    });
}
