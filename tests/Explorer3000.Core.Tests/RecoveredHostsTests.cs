using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Odzyskane testy hostów (hosttest, hoststest, savedpw-test, batchtest - część bez serwera): adresy z paska,
/// sposoby połączeń, kolejność, SecureBox, baza z hasłem głównym, paczka eksportu, zapisane hasła, klucze SSH dla wielu hostów.
/// </summary>
[Collection("HostLaunchers")] // HostEdit.Describe czyta HostLaunchers.Source
public sealed class RecoveredHostsTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-hosts-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    string NewDir() => Directory.CreateDirectory(Path.Combine(_root, "d-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    // ================================================================ hosttest: adresy i sposoby

    [Fact]
    public void Address_to_host_for_ftps_sftp_smb()
    {
        var h = HostEdit.FromAddress("ftps://10.0.0.20:2121")!;
        var c = h.Methods[0].Connection!;
        Assert.Equal("10.0.0.20", h.Address);
        Assert.Equal("", h.User);
        Assert.Equal(RemoteProtocol.Ftps, c.Protocol);
        Assert.Equal(2121, c.Port);
        Assert.False(c.FtpsImplicit);
        Assert.Equal("", c.StartPath);
        Assert.Single(h.Methods); // bez SSH

        h = HostEdit.FromAddress("sftp://jan@nas.local:2222/home/jan/zdj%C4%99cia")!;
        c = h.Methods[0].Connection!;
        Assert.Equal("jan", h.User);
        Assert.Equal("nas.local", h.Address);
        Assert.Equal(2222, c.Port);
        Assert.Equal("/home/jan/zdjęcia", c.StartPath);
        Assert.Equal(2, h.Methods.Count);
        Assert.Equal(HostMethodKind.Ssh, h.Methods[1].Kind);

        Assert.True(HostEdit.FromAddress("ftps://srv:990/")!.Methods[0].Connection!.FtpsImplicit); // 990 = niejawne

        h = HostEdit.FromAddress(@"\\10.0.0.20\SHARE")!;
        Assert.Equal("10.0.0.20", h.Address);
        Assert.Equal(HostMethodKind.Smb, h.Methods[0].Kind);
        Assert.Equal("SHARE", h.Methods[0].Share);
        h = HostEdit.FromAddress("smb://jan@serwer-nas/dane/zdj%C4%99cia/2024")!;
        Assert.Equal("jan", h.User);
        Assert.Equal("serwer-nas", h.Address);
        Assert.Equal("dane/zdjęcia/2024", h.Methods[0].Share);
        Assert.Null(HostEdit.FromAddress("smb://serwer-nas")!.Methods[0].Share);
        Assert.Null(HostEdit.FromAddress(@"C:\Users"));
        Assert.Null(HostEdit.FromAddress("/home/u"));
    }

    [Fact]
    public void Smb_addresses_describe_prepare_and_problem()
    {
        var sh = new HostEntry { Address = "serwer-nas", User = "jan" };
        var sm = new HostMethod { Kind = HostMethodKind.Smb, Share = "dane/zdjęcia" };
        sh.Methods.Add(sm);
        Assert.Equal(@"\\serwer-nas\dane\zdjęcia", HostEdit.SmbUnc(sh, sm));
        Assert.Equal("smb://jan@serwer-nas/dane/zdjęcia", HostEdit.SmbUri(sh, sm, true));
        Assert.Equal("smb://serwer-nas/dane/zdjęcia", HostEdit.SmbUri(sh, sm, false));
        Assert.True(TypedAddress.TryParseSmb(HostEdit.SmbUri(sh, sm, true), out var su, out var ssub));
        Assert.Equal("smb://jan@serwer-nas/dane", su);
        Assert.Equal("zdjęcia", ssub);
        Assert.Contains("serwer-nas", HostEdit.Describe(sh, sm));
        Assert.Same(sm, HostEdit.DefaultMethod(sh));

        var pm = new HostMethod { Kind = HostMethodKind.Smb, Share = @"\dane\x\", Port = 445 };
        var ph = new HostEntry { Address = "a", Methods = { pm, new HostMethod { Kind = HostMethodKind.Ssh, Share = "zostało" } } };
        HostEdit.Prepare(ph, null);
        Assert.Equal("dane/x", pm.Share);
        Assert.Null(pm.Port);
        Assert.Null(ph.Methods[1].Share);
        Assert.Null(HostEdit.Problem(ph, null));

        var json = JsonSerializer.Serialize(sh, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } });
        Assert.Contains("\"Kind\":\"Smb\"", json);
        Assert.Contains("\"Share\":\"dane/zdj", json);
    }

    [Fact]
    public void Database_lookups_unsaved_server_and_for_saving()
    {
        var db = new HostsDatabase();
        var sh = new HostEntry { Address = "serwer-nas", User = "jan", Methods = { new HostMethod { Kind = HostMethodKind.Smb, Share = "dane" } } };
        db.Hosts.Add(sh);
        var files = new HostEntry { Address = "10.0.0.20", User = "ola" };
        files.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Protocol = RemoteProtocol.Ftps, Port = 2121, Host = "10.0.0.20", User = "ola" } });
        db.Hosts.Add(files);
        Assert.Same(sh, HostEdit.FindSmb(db, "SERWER-NAS", "dane"));
        Assert.Same(sh, HostEdit.FindSmb(db, "serwer-nas", "dane/inne"));
        Assert.Null(HostEdit.FindSmb(db, "serwer-nas", "inny"));

        var conns = db.Connections.ToList();
        Assert.Null(TypedAddress.UnsavedServer("ftps://10.0.0.20:2121/x", conns));
        Assert.Null(TypedAddress.UnsavedServer("ftps://ola@10.0.0.20:2121/", conns));
        Assert.NotNull(TypedAddress.UnsavedServer("ftps://10.0.0.20:21", conns));
        Assert.NotNull(TypedAddress.UnsavedServer("ftps://ala@10.0.0.20:2121", conns));
        Assert.Null(TypedAddress.UnsavedServer("/home/x", conns));
        Assert.Null(TypedAddress.UnsavedServer(@"\\a\b", conns));

        var merged = HostEdit.ForSaving(db, HostEdit.FromAddress(@"\\10.0.0.20\SHARE")!, out bool existing);
        Assert.True(existing);
        Assert.Equal(files.Id, merged.Id);
        Assert.Equal(2, merged.Methods.Count);
        Assert.Equal(HostMethodKind.Smb, merged.Methods[1].Kind);
        Assert.Single(files.Methods); // ForSaving nie zmienia bazy
        var fresh = HostEdit.ForSaving(db, HostEdit.FromAddress("sftp://nowy:22")!, out existing);
        Assert.False(existing);
        Assert.Equal("nowy", fresh.Address);
        var other = HostEdit.ForSaving(db, HostEdit.FromAddress("ftps://ala@10.0.0.20:21")!, out existing);
        Assert.True(existing);
        Assert.Equal(files.Id, other.Id);
        Assert.Equal("ala", other.Methods[^1].User); // inny użytkownik: ten sam host, sposób z własnym użytkownikiem

        var typed = TypedAddress.UnsavedServer("ftps://10.0.0.20:2121", Array.Empty<RemoteConnection>())!;
        Assert.Equal(RemoteProtocol.Ftps, typed.Methods[0].Connection!.Protocol);
        var db2 = new HostsDatabase();
        db2.Hosts.Add(HostEdit.FromAddress(@"\\10.0.0.20\SHARE")!);
        var m2 = HostEdit.ForSaving(db2, typed, out _);
        Assert.Contains(m2.Methods, x => x.Connection?.Protocol == RemoteProtocol.Ftps);
        Assert.Equal(RemoteProtocol.Ftps, m2.Clone().Methods.First(x => x.Kind == HostMethodKind.Files).Connection!.Protocol);
    }

    [Fact]
    public void Host_order_alphabetical_then_manual()
    {
        var od = new HostsDatabase();
        HostEntry H(string name, string group = "") { var x = new HostEntry { Name = name, Address = name, Group = group }; od.Hosts.Add(x); return x; }
        var hc = H("c"); var ha = H("a"); var hb = H("b"); var hx = H("x", "G");
        string Order(string g = "")
        {
            var n = HostsTree.Build(od, null);
            var node = g.Length == 0 ? n : n.Groups.First(z => z.Path == g);
            return string.Join(",", node.Hosts.Select(z => z.Name));
        }
        Assert.Equal("a,b,c", Order());
        Assert.True(HostsTree.PlaceHost(od, hc.Id, "", ha.Id));
        Assert.True(od.ManualHostOrder);
        Assert.Equal("c,a,b", Order());
        Assert.True(HostsTree.PlaceHost(od, ha.Id, "", null));
        Assert.Equal("c,b,a", Order());
        Assert.False(HostsTree.PlaceHost(od, ha.Id, "", null));
        Assert.True(HostsTree.PlaceHost(od, hb.Id, "G", hx.Id));
        Assert.Equal("b,x", Order("G"));
        Assert.Equal("c,a", Order());
        Assert.True(HostsTree.PlaceHost(od, hx.Id, "", ha.Id));
        Assert.Equal("c,x,a", Order());
        Assert.Equal("b", Order("G"));
        Assert.DoesNotContain("ManualHostOrder", JsonSerializer.Serialize(new HostsDatabase()));
    }

    [Fact]
    public void Moving_methods_within_and_between_hosts()
    {
        var mdb = new HostsDatabase();
        var h1 = new HostEntry { Name = "h1", Address = "10.0.0.1", User = "jan" };
        var mA = new HostMethod { Kind = HostMethodKind.Ssh, IsDefault = true };
        var mB = new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Protocol = RemoteProtocol.Sftp, Host = "10.0.0.1", Port = 22, User = "jan", HostKeySha256 = "abc", HostKeyAlgorithm = "ssh-ed25519" } };
        var mC = new HostMethod { Kind = HostMethodKind.Smb, Share = "dane", User = "ala" };
        h1.Methods.AddRange(new[] { mA, mB, mC });
        var h2 = new HostEntry { Name = "h2", Address = "10.0.0.2", User = "ola" };
        var mD = new HostMethod { Kind = HostMethodKind.Ssh };
        h2.Methods.Add(mD);
        mdb.Hosts.AddRange(new[] { h1, h2 });
        string Kinds(HostEntry h) => string.Join(",", h.Methods.Select(x => x.Kind));
        Assert.True(HostsTree.MoveMethod(mdb, h1.Id, mC.Id, h1.Id, mA.Id));
        Assert.Equal("Smb,Ssh,Files", Kinds(h1));
        Assert.False(HostsTree.MoveMethod(mdb, h1.Id, mC.Id, h1.Id, mA.Id));
        Assert.True(HostsTree.MoveMethod(mdb, h1.Id, mA.Id, h1.Id, null));
        Assert.Equal("Smb,Files,Ssh", Kinds(h1));
        Assert.True(mA.IsDefault);
        Assert.True(HostsTree.MoveMethod(mdb, h1.Id, mB.Id, h2.Id, mD.Id));
        Assert.Equal("Files,Ssh", Kinds(h2));
        Assert.Equal("Smb,Ssh", Kinds(h1));
        Assert.Equal("jan", mB.User); // zabiera użytkownika
        Assert.Equal("jan", mB.Connection!.User);
        Assert.Equal("10.0.0.2", mB.Connection.Host);
        Assert.Null(mB.Connection.HostKeySha256); // traci klucz starego serwera
        Assert.True(HostsTree.MoveMethod(mdb, h1.Id, mA.Id, h2.Id, null));
        Assert.False(mA.IsDefault);
        Assert.Equal("jan", mA.User);
        var h3 = new HostEntry { Name = "h3", Address = "10.0.0.3", User = "ala" };
        mdb.Hosts.Add(h3);
        Assert.True(HostsTree.MoveMethod(mdb, h1.Id, mC.Id, h3.Id, null));
        Assert.Null(mC.User); // ten sam użytkownik co host = bez własnego
        Assert.Empty(h1.Methods);
    }

    [Fact]
    public void WebDav_addresses_without_network()
    {
        var c = new RemoteConnection { Protocol = RemoteProtocol.WebDav, Host = "chmura.example.pl", Port = 443, User = "jan" };
        var uri = RemotePath.Format(c, "/remote.php/dav/files/jan/Zdjęcia 2024");
        Assert.Equal("davs://jan@chmura.example.pl:443/remote.php/dav/files/jan/Zdjęcia 2024", uri);
        Assert.True(RemotePath.TryParse(uri, out var p));
        Assert.Equal(RemoteProtocol.WebDav, p.Protocol);
        Assert.Equal(443, p.Port);
        Assert.True(RemotePath.BelongsTo(uri, c));
        Assert.True(RemotePath.TryParse("davs://a@h/x", out var p1) && p1.Port == 443);
        Assert.True(RemotePath.TryParse("dav://a@h/x", out var p2) && p2.Port == 80 && p2.Protocol == RemoteProtocol.WebDavHttp);
        Assert.Equal("davs://chmura.example.pl:443/remote.php/dav/files/jan/Zdj%C4%99cia%202024/",
            TypedAddress.FromHttp("https://chmura.example.pl/remote.php/dav/files/jan/Zdj%C4%99cia%202024/"));
        var h = HostEdit.FromAddress("https://jan@chmura.example.pl:8443/remote.php/dav/files/jan/");
        Assert.NotNull(h);
        Assert.Equal("chmura.example.pl", h!.Address);
        Assert.Equal("jan", h.User);
        Assert.Single(h.Methods);
        Assert.True(h.Methods[0].Connection is { Protocol: RemoteProtocol.WebDav, Port: 8443, StartPath: "/remote.php/dav/files/jan" });
        Assert.True(HostEdit.FromAddress("http://nas.lan/dav")?.Methods[0].Connection is { Protocol: RemoteProtocol.WebDavHttp, Port: 80 });
        Assert.Equal("Pliki (WebDAV)", HostMethod.KindName(HostMethodKind.Files, RemoteProtocol.WebDav));
        Assert.Equal("explorer3000/webdav/jan@chmura.example.pl:443", c.CredentialTarget);
        Assert.Equal("Zdjęcia 2024", RemotePath.Name(uri));
        Assert.Equal("davs://jan@chmura.example.pl:443/remote.php/dav/files/jan", RemotePath.Parent(uri));
    }

    [Fact]
    public void Typed_address_smb_file_uri_and_messages()
    {
        Assert.True(TypedAddress.TryParseSmb("smb://pc/Udział/a%20b/c", out var sh, out var sub));
        Assert.Equal("smb://pc/Udział", sh);
        Assert.Equal("a b/c", sub);
        Assert.True(TypedAddress.TryParseSmb(@"\\10.0.0.5\dane\x", out sh, out sub));
        Assert.Equal("smb://10.0.0.5/dane", sh);
        Assert.Equal("x", sub);
        Assert.Equal(@"\\pc\dane\a b", TypedAddress.SmbToUnc("smb://jan@pc/dane/a%20b"));
        Assert.False(TypedAddress.TryParseSmb("smb://pc/dane/../x", out _, out _));
        Assert.True(TypedAddress.UnknownServer("ftps://192.168.1.10:2121") is { } m && m.Contains("192.168.1.10:2121"));
        var ms = TypedAddress.MissingShare("10.0.0.37", "test-1-4", new[] { "Users", "test-1-4-smb" });
        Assert.Equal("test-1-4-smb", ms.Suggestion);
        Assert.Contains("Users, test-1-4-smb", ms.Message);
        Assert.Null(TypedAddress.MissingShare("s", "dane", new[] { "dane1", "dane2" }).Suggestion);
        Assert.Contains("brak widocznych", TypedAddress.MissingShare("s", "x", Array.Empty<string>()).Message);
        Assert.Null(TypedAddress.UnknownServer("/tmp"));
        Assert.True(TypedAddress.TryHostPort("sftp://srv/x/y", out var sc, out var ho, out var po, out var pa));
        Assert.Equal(("sftp", "srv", 22, "/x/y"), (sc, ho, po, pa));
    }

    // ================================================================ hoststest: SecureBox, baza, paczka

    [Fact]
    public void SecureBox_roundtrip_tampering_and_key_reuse()
    {
        var plain = Encoding.UTF8.GetBytes("zażółć gęślą jaźń 🔑");
        var box = SecureBox.Encrypt(plain, "hasło-1");
        Assert.True(SecureBox.IsSecureBox(box));
        Assert.Equal(45 + 16 + plain.Length, box.Length); // nagłówek Argon2id (45 B) + tag + szyfrogram
        Assert.True(SecureBox.Decrypt(box, "hasło-1").AsSpan().SequenceEqual(plain));
        Assert.Throws<WrongPasswordException>(() => SecureBox.Decrypt(box, "hasło-2"));
        var tampered = (byte[])box.Clone(); tampered[^1] ^= 1;
        Assert.Throws<WrongPasswordException>(() => SecureBox.Decrypt(tampered, "hasło-1"));
        var tamperedNonce = (byte[])box.Clone(); tamperedNonce[40] ^= 1;
        Assert.Throws<WrongPasswordException>(() => SecureBox.Decrypt(tamperedNonce, "hasło-1"));
        Assert.Throws<InvalidDataException>(() => SecureBox.Decrypt(Encoding.ASCII.GetBytes("not a box at all, nope nope nope nope nope nope nope nope nope"), "x"));
        var box2 = SecureBox.Encrypt(plain, "hasło-1");
        Assert.False(box.AsSpan(17, 16).SequenceEqual(box2.AsSpan(17, 16))); // sól losowa
        SecureBox.Decrypt(box, "hasło-1", out var key);
        var b3 = SecureBox.Encrypt(plain, key);
        var b4 = SecureBox.Encrypt(plain, key);
        Assert.True(SecureBox.SameKey(b3, key));
        Assert.True(SecureBox.SameKey(box, key));
        Assert.False(b3.AsSpan(33, 12).SequenceEqual(b4.AsSpan(33, 12))); // nonce świeży
        Assert.True(SecureBox.Decrypt(b3, "hasło-1").AsSpan().SequenceEqual(plain));
        key.Dispose();
    }

    [Fact]
    public void Hosts_store_migration_master_password_and_lock()
    {
        var dir = Path.Combine(_root, "cfg");
        var store = HostsStore.Load(dir);
        Assert.False(store.IsEncrypted);
        Assert.False(store.IsLocked);
        Assert.Empty(store.Database.Hosts);
        var cfg = AppConfig.CreateDefault();
        cfg.RemoteConnections.Add(new RemoteConnection { Name = "NAS", Host = "serwer-nas", User = "admin", Port = 2222, HostKeySha256 = "SHA256:x" });
        cfg.RemoteConnections.Add(new RemoteConnection { Host = "ftp.example", User = "u", Protocol = RemoteProtocol.Ftps, Port = 21 });
        Assert.Equal(2, store.MigrateFrom(cfg));
        Assert.Equal(0, store.MigrateFrom(cfg)); // drugi raz nic
        var nas = store.Database.Hosts[0];
        Assert.Equal("NAS", nas.Name);
        Assert.Equal("serwer-nas", nas.Address);
        Assert.Equal(2, nas.Methods.Count);
        Assert.Equal(HostMethodKind.Ssh, nas.Methods[1].Kind);
        Assert.Equal(2222, nas.PortFor(nas.Methods[1]));
        Assert.Single(store.Database.Hosts[1].Methods); // FTPS bez SSH
        Assert.Equal(2, store.Connections.Count);
        Assert.Equal("SHA256:x", store.Connections[0].HostKeySha256);
        Assert.True(File.Exists(store.PlainPath));
        var json = File.ReadAllText(store.PlainPath);
        Assert.Contains("\"Files\"", json);
        Assert.Contains("serwer-nas", json);
        nas.Group = "Dom";
        nas.Methods.Add(new HostMethod { Kind = HostMethodKind.Rdp });
        store.Database.Hosts[1].Group = "Praca/Klienci";
        store.Save();
        Assert.Equal(new[] { "Dom", "Praca/Klienci" }, store.Database.GroupOrder);
        Assert.Equal("explorer3000/rdp/admin@serwer-nas:3389", nas.SecretTarget(nas.Methods[2]));
        Assert.Equal(nas.Methods[0].Connection!.CredentialTarget, nas.SecretTarget(nas.Methods[0]));
        var reload = HostsStore.Load(dir);
        Assert.Equal(2, reload.Database.Hosts.Count);
        Assert.Equal(3, reload.Database.Hosts[0].Methods.Count);

        store.SetPassword("główne");
        Assert.True(store.IsEncrypted);
        Assert.False(store.IsLocked);
        Assert.False(File.Exists(store.PlainPath));
        Assert.True(File.Exists(store.EncryptedPath));
        Assert.DoesNotContain("serwer-nas", File.ReadAllText(store.EncryptedPath));
        var locked = HostsStore.Load(dir);
        Assert.True(locked.IsLocked);
        Assert.Empty(locked.Database.Hosts);
        Assert.Empty(locked.Connections);
        Assert.Throws<InvalidOperationException>(() => locked.Save());
        Assert.Throws<WrongPasswordException>(() => locked.Unlock("złe"));
        int changed = 0;
        locked.Changed += () => changed++;
        locked.Unlock("główne");
        Assert.False(locked.IsLocked);
        Assert.Equal(2, locked.Database.Hosts.Count);
        Assert.Equal(1, changed);
        locked.Database.Hosts[0].Notes = "po odblokowaniu";
        locked.Save();
        var again = HostsStore.Load(dir);
        again.Unlock("główne");
        Assert.Equal("po odblokowaniu", again.Database.Hosts[0].Notes);
        locked.Lock();
        Assert.True(locked.IsLocked);
        Assert.Empty(locked.Database.Hosts);
        again.SetPassword("nowe");
        var a3 = HostsStore.Load(dir);
        Assert.Throws<WrongPasswordException>(() => a3.Unlock("główne"));
        a3.Unlock("nowe");
        a3.RemovePassword();
        Assert.False(a3.IsEncrypted);
        Assert.True(File.Exists(a3.PlainPath));
        Assert.False(File.Exists(a3.EncryptedPath));
        Assert.Equal(2, HostsStore.Load(dir).Database.Hosts.Count);
    }

    static HostsDatabase BundleDb(string keyFile)
    {
        var db = new HostsDatabase();
        var nas = new HostEntry { Name = "NAS", Address = "serwer-nas", User = "admin", KeyPath = keyFile };
        nas.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = "serwer-nas", User = "admin", Port = 2222 } });
        nas.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh });
        nas.Methods.Add(new HostMethod { Kind = HostMethodKind.Rdp });
        var ftp = new HostEntry { Name = "ftp", Address = "ftp.example", User = "u" };
        ftp.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = "ftp.example", User = "u", Protocol = RemoteProtocol.Ftps, Port = 21 } });
        db.Hosts.AddRange(new[] { nas, ftp });
        return db;
    }

    [Fact]
    public void Bundle_collect_encrypt_restore_merge_and_backups()
    {
        var secrets = new MemSecretStore();
        var keyFile = Path.Combine(_root, "id_test");
        File.WriteAllText(keyFile, "-----BEGIN OPENSSH PRIVATE KEY-----\nAAAA\n-----END OPENSSH PRIVATE KEY-----\n");
        File.WriteAllText(keyFile + ".pub", "ssh-ed25519 AAAA test");
        var db = BundleDb(keyFile);
        var nas = db.Hosts[0];
        secrets.Set(nas.Methods[0].Connection!.CredentialTarget, "admin", "sekret-sftp");
        secrets.Set(nas.SecretTarget(nas.Methods[2]), "admin", "sekret-rdp");
        secrets.Set(nas.KeySecretTarget!, "admin", "haslo-klucza");
        var content = HostsBundle.Collect(db, secrets, includeSecrets: true);
        Assert.Equal(3, content.Secrets.Count);
        Assert.Single(content.Keys);
        Assert.NotNull(content.Keys[0].PublicKey);
        var noSec = HostsBundle.Collect(db, secrets, includeSecrets: false);
        Assert.Empty(noSec.Secrets);
        Assert.Empty(noSec.Keys);
        Assert.Equal(2, noSec.Hosts!.Hosts.Count);
        var enc = HostsBundle.Encrypt(content, "eksport");
        Assert.DoesNotContain("sekret", Encoding.UTF8.GetString(enc));
        Assert.Throws<WrongPasswordException>(() => HostsBundle.Decrypt(enc, "zle"));
        var back = HostsBundle.Decrypt(enc, "eksport");
        Assert.Equal(2, back.Hosts!.Hosts.Count);
        Assert.Equal(3, back.Secrets.Count);
        var hostsJson = HostsBundle.ExportHostsJson(db);
        Assert.DoesNotContain("sekret", Encoding.UTF8.GetString(hostsJson));
        Assert.Equal(2, HostsBundle.ImportHostsJson(hostsJson).Hosts.Count);
        Assert.Throws<InvalidDataException>(() => HostsBundle.ImportHostsJson(Encoding.UTF8.GetBytes("{zly")));

        var other = new MemSecretStore();
        Assert.Equal(3, HostsBundle.RestoreSecrets(back, other));
        Assert.Equal("sekret-rdp", other.Get(nas.SecretTarget(nas.Methods[2])));
        var ssh = Path.Combine(_root, "ssh2");
        var written = HostsBundle.RestoreKeys(back, ssh, _ => false);
        Assert.Equal(content.Keys[0].PrivateKey, File.ReadAllText(written["id_test"]));
        Assert.True(File.Exists(written["id_test"] + ".pub"));
        File.WriteAllText(Path.Combine(ssh, "id_test"), "inny klucz");
        var w2 = HostsBundle.RestoreKeys(back, ssh, _ => false);
        Assert.EndsWith("id_test-import", w2["id_test"]); // bez nadpisania - inna nazwa
        Assert.Equal("inny klucz", File.ReadAllText(Path.Combine(ssh, "id_test")));
        HostsBundle.RestoreKeys(back, ssh, _ => true);
        Assert.Equal(content.Keys[0].PrivateKey, File.ReadAllText(Path.Combine(ssh, "id_test")));
        var evil = new HostsBundleContent();
        evil.Keys.Add(new BundleKey("../../evil", "x", null));
        Assert.Equal(Path.Combine(ssh, "evil"), HostsBundle.RestoreKeys(evil, ssh, _ => false)["../../evil"]);
        HostsBundle.RemapKeyPaths(back.Hosts!, written);
        Assert.Equal(written["id_test"], back.Hosts!.Hosts[0].KeyPath);

        // Scalanie
        var target = HostsBundle.ImportHostsJson(hostsJson);
        var incoming = HostsBundle.ImportHostsJson(hostsJson);
        incoming.Hosts.Add(new HostEntry { Name = "Nowy", Address = "10.0.0.5", Group = "Lab" });
        Assert.Equal(2, HostsBundle.Duplicates(target, incoming).Count);
        var r = HostsBundle.Merge(target, incoming, DuplicatePolicy.Skip);
        Assert.Equal(new MergeResult(1, 0, 2), r);
        Assert.Equal(3, target.Hosts.Count);
        Assert.Contains("Lab", target.GroupOrder);
        var t2 = HostsBundle.ImportHostsJson(hostsJson);
        var inc2 = HostsBundle.ImportHostsJson(hostsJson);
        inc2.Hosts[0].Notes = "zmienione";
        r = HostsBundle.Merge(t2, inc2, DuplicatePolicy.Replace);
        Assert.Equal(2, r.Replaced);
        Assert.Equal(2, t2.Hosts.Count);
        Assert.Equal("zmienione", t2.Hosts[0].Notes);
        var t3 = HostsBundle.ImportHostsJson(hostsJson);
        r = HostsBundle.Merge(t3, HostsBundle.ImportHostsJson(hostsJson), DuplicatePolicy.KeepBoth);
        var ids = t3.Connections.Select(c => c.Id).ToList();
        Assert.Equal(2, r.Added);
        Assert.Equal(4, t3.Hosts.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.EndsWith("(import)", t3.Hosts[2].Name);

        // Kopie zapasowe: rotacja (nazwy z sekundą - stąd odstępy)
        var bdir = Path.Combine(_root, "kopie");
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) Thread.Sleep(1050);
            HostsBundle.WriteBackup(bdir, content, "kopia", keep: 2);
        }
        var list = HostsBundle.ListBackups(bdir);
        Assert.Equal(2, list.Count);
        Assert.Empty(Directory.EnumerateFiles(bdir, "*.tmp"));
        Assert.Equal(3, HostsBundle.Decrypt(File.ReadAllBytes(list[0]), "kopia").Secrets.Count);
        Assert.True(SecureBox.IsSecureBoxFile(list[0]));
        Assert.False(SecureBox.IsSecureBoxFile(keyFile));
    }

    [Fact]
    public void Bundle_with_webdav_http_connection_roundtrips()
    {
        // mkbak: kopia jak z desktopu 1.5 z serwerem WebDAV (HTTP, z hasłem) - rodzaj połączenia nowy w 1.5.
        var db = new HostsDatabase();
        var dav = new RemoteConnection { Protocol = RemoteProtocol.WebDavHttp, Host = "10.0.2.2", Port = 8088, User = "test", Auth = RemoteAuth.Password };
        db.Hosts.Add(new HostEntry { Name = "DAV z kopii", Address = "10.0.2.2", User = "test", Methods = { new HostMethod { Kind = HostMethodKind.Files, Connection = dav } } });
        var content = new HostsBundleContent { Hosts = db };
        content.Secrets.Add(new BundleSecret(dav.CredentialTarget, "test", "test123"));
        var back = HostsBundle.Decrypt(HostsBundle.Encrypt(content, "kopia-haslo-123"), "kopia-haslo-123");
        var c = back.Hosts!.Hosts.Single().Methods.Single().Connection!;
        Assert.Equal(RemoteProtocol.WebDavHttp, c.Protocol);
        Assert.Equal(8088, c.Port);
        Assert.Equal("test123", Assert.Single(back.Secrets).Secret);
    }

    // ================================================================ savedpw-test

    static HostsDatabase SampleDb(out HostEntry nas, out HostEntry win, out HostEntry dup)
    {
        var db = new HostsDatabase();
        nas = new HostEntry { Name = "NAS", Address = "nas.lan", Group = "Dom", User = "admin", KeyPath = "/home/x/.ssh/id_ed25519" };
        nas.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = "nas.lan", User = "admin", Port = 22 } });
        nas.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh });
        nas.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Name = "FTP anonimowo", Connection = new RemoteConnection { Protocol = RemoteProtocol.Ftp, Host = "nas.lan", Port = 21, User = "anonymous", Auth = RemoteAuth.Anonymous } });
        win = new HostEntry { Name = "Serwer", Address = "10.0.0.5", Group = "Klienci/ACME", User = "jan" };
        win.Methods.Add(new HostMethod { Kind = HostMethodKind.Rdp });
        win.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Protocol = RemoteProtocol.Sftp, Host = "10.0.0.5", User = "jan", Port = 2222, Auth = RemoteAuth.Key, KeyPath = "/k" } });
        dup = new HostEntry { Name = "NAS kopia", Address = "nas.lan", User = "admin" };
        dup.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = "nas.lan", User = "admin", Port = 22 } });
        db.Hosts.AddRange(new[] { nas, win, dup });
        return db;
    }

    const string Secret = "TAJNE-haslo-123!";

    [Fact]
    public void Saved_password_candidates_and_target_descriptions()
    {
        var db = SampleDb(out var nas, out var win, out _);
        var extra = new List<RemoteConnection> { new() { Name = "Stare", Host = "old.lan", User = "u", Port = 22 } };
        var c = SavedPasswords.Candidates(db, extra);
        var nasFiles = nas.Methods[0].Connection!.CredentialTarget;
        Assert.Single(c, x => x.Target == nasFiles);
        Assert.Equal("NAS, NAS kopia", c.First(x => x.Target == nasFiles).HostName);
        Assert.DoesNotContain(c, x => x.Target.StartsWith("explorer3000/ftp/anonymous"));
        Assert.Contains(c, x => x.Kind == SavedPasswordKind.Ssh && x.Target == nas.SecretTarget(nas.Methods[1]));
        Assert.Contains(c, x => x.Kind == SavedPasswordKind.Key && x.Target == nas.KeySecretTarget && x.KindName.Contains("id_ed25519"));
        var rdp = c.Single(x => x.Kind == SavedPasswordKind.Rdp);
        Assert.Equal("explorer3000/rdp/jan@10.0.0.5:3389", rdp.Target);
        Assert.Equal("Klienci/ACME", rdp.Group);
        Assert.Equal(win.Id, rdp.HostId);
        Assert.Equal(win.Methods[0].Id, rdp.MethodId);
        Assert.Contains(c, x => x.Kind == SavedPasswordKind.Files && x.KindName.Contains("hasło do klucza") && x.User == "jan");
        Assert.Contains(c, x => x.HostName == "Stare" && x.KindName.Contains("z ustawień"));
        Assert.Single(c, x => x.Section == SavedPasswordSection.Backup && x.Target == HostsVault.BackupSecretTarget);

        var d = SavedPasswords.DescribeTarget("explorer3000/rdp/jan@10.0.0.9:3389");
        Assert.Equal(SavedPasswordKind.Rdp, d.Kind);
        Assert.Equal("jan@10.0.0.9:3389", d.Name);
        Assert.Equal("Pliki (FTPS)", SavedPasswords.DescribeTarget("explorer3000/ftps/a@b:21").KindName);
        Assert.Equal(SavedPasswordKind.Key, SavedPasswords.DescribeTarget("explorer3000/key/c:/x/id").Kind);
        Assert.Equal(SavedPasswordKind.Backup, SavedPasswords.DescribeTarget("Explorer3000/hosts-backup").Kind);
        Assert.Equal(SavedPasswordKind.Other, SavedPasswords.DescribeTarget("explorer3000/dziwne").Kind);
        Assert.True(SavedPasswords.IsOwnTarget("Explorer3000/x"));
        Assert.True(SavedPasswords.IsOwnTarget("explorer3000/x"));
        Assert.False(SavedPasswords.IsOwnTarget("TERMSRV/x"));
        Assert.False(SavedPasswords.IsOwnTarget(null));
    }

    [Fact]
    public void Saved_passwords_scan_and_forget_in_plain_database()
    {
        var hosts = HostsStore.Load(NewDir());
        var db = SampleDb(out var nas, out var win, out _);
        hosts.Update(x => x.Hosts.AddRange(db.Hosts));
        var mem = new MemSecretStore(listable: true);
        var nasFiles = nas.Methods[0].Connection!.CredentialTarget;
        mem.Set(nasFiles, "admin", Secret);
        mem.Set(win.SecretTarget(win.Methods[0]), "jan", Secret);
        mem.Set(HostsVault.BackupSecretTarget, "", Secret);
        mem.Set("explorer3000/rdp/stary@usuniety.lan:3389", "stary", Secret);
        mem.Set("TERMSRV/10.0.0.5", "jan", Secret); // nie nasze
        mem.Set("Inny/program", "x", Secret);
        var cand = SavedPasswords.Candidates(hosts.Database);
        mem.GetCalls = 0;
        var scan = SavedPasswords.Scan(cand, hosts, mem, "Magazyn testowy");
        Assert.Equal(0, mem.GetCalls); // bez czytania haseł
        Assert.True(scan.SystemChecked && scan.SystemListed && scan.SystemError == null);
        Assert.Equal(4, scan.Items.Count);
        Assert.Contains(scan.Items, i => i.Target == nasFiles && i.Section == SavedPasswordSection.Hosts && i.Location == SecretLocation.System && i.LocationName == "Magazyn testowy");
        var orphan = scan.Items.SingleOrDefault(i => i.IsOrphan);
        Assert.NotNull(orphan);
        Assert.Equal(SavedPasswordKind.Rdp, orphan!.Kind);
        Assert.Equal("stary", orphan.User);
        Assert.Equal("stary@usuniety.lan:3389", orphan.HostName);
        Assert.DoesNotContain(scan.Items, i => i.Target.StartsWith("TERMSRV") || i.Target.StartsWith("Inny"));
        Assert.True(scan.Items.Last().IsOrphan);
        Assert.Equal(SavedPasswordSection.Backup, scan.Items[^2].Section);
        Assert.DoesNotContain(scan.Items, i => typeof(SavedPassword).GetProperties().Any(p => p.GetValue(i) is string s && s.Contains(Secret)));
        var text = SavedPasswords.ConfirmText(scan.Items);
        Assert.DoesNotContain(Secret, text);
        Assert.Contains("Serwer", text);
        Assert.Contains("(4)", text);

        var nolist = new MemSecretStore(listable: false, ownExists: false);
        foreach (var (k, v) in mem.Data) nolist.Data[k] = v;
        var scan2 = SavedPasswords.Scan(cand, hosts, nolist, "M");
        Assert.False(scan2.SystemListed);
        Assert.Equal(3, scan2.Items.Count);
        Assert.DoesNotContain(scan2.Items, i => i.IsOrphan);
        Assert.True(nolist.GetCalls > 0);

        var broken = new MemSecretStore(listable: true) { ThrowOnList = true };
        foreach (var (k, v) in mem.Data) broken.Data[k] = v;
        var scan3 = SavedPasswords.Scan(cand, hosts, broken, "M");
        Assert.NotNull(scan3.SystemError);
        Assert.Equal(3, scan3.Items.Count);

        var scan4 = SavedPasswords.Scan(cand, hosts, null, "M");
        Assert.False(scan4.SystemChecked);
        Assert.Empty(scan4.Items);

        var toForget = scan.Items.Where(i => i.IsOrphan || i.Kind == SavedPasswordKind.Rdp).ToList();
        var seen = new List<string>();
        var res = SavedPasswords.Forget(hosts, mem, toForget, i => seen.Add(i.Target));
        Assert.Equal(2, res.Removed.Count);
        Assert.Empty(res.Failed);
        Assert.False(mem.Data.ContainsKey("explorer3000/rdp/stary@usuniety.lan:3389"));
        Assert.False(mem.Data.ContainsKey(win.SecretTarget(win.Methods[0])));
        Assert.True(mem.Data.ContainsKey(nasFiles));
        Assert.True(mem.Data.ContainsKey("TERMSRV/10.0.0.5"));
        Assert.Equal(2, seen.Count);
        Assert.Contains(win.SecretTarget(win.Methods[0]).ToUpperInvariant(), res.RemovedTargets);

        var sticky = new MemSecretStore(listable: true) { IgnoreDelete = true };
        sticky.Set(nasFiles, "admin", Secret);
        var item = SavedPasswords.Scan(cand, hosts, sticky, "M").Items.Single(i => i.Target == nasFiles);
        var res2 = SavedPasswords.Forget(hosts, sticky, new[] { item });
        Assert.Empty(res2.Removed);
        Assert.Contains("nadal", Assert.Single(res2.Failed).Error);
        Assert.Single(SavedPasswords.Forget(hosts, null, new[] { item }).Failed);

        var using1 = SavedPasswords.ConnectionsUsing(hosts.Connections, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { nasFiles.ToUpperInvariant() });
        Assert.Equal(2, using1.Count);
        Assert.All(using1, x => Assert.Equal(nasFiles, x.CredentialTarget));
    }

    [Fact]
    public void Cancelled_master_password_silences_background_threads_but_not_a_click()
    {
        var hosts = HostsStore.Load(NewDir());
        var vault = new VaultSecretStore(hosts, new MemSecretStore());
        vault.EnablePassword("haslo-glowne-testowe", []);
        vault.Set("explorer3000/x", "jan", Secret);
        hosts.Lock();
        int asked = 0;
        vault.UnlockHook = () => { asked++; return false; };

        Assert.Null(vault.Get("explorer3000/x"));
        Assert.Null(vault.Get("explorer3000/x")); // np. druga sesja FTP: okno nie wyskakuje od nowa
        Assert.Equal(1, asked);

        Assert.False(vault.EnsureUnlocked()); // „Zapisz” w oknie udostępnienia: pyta mimo świeżego anulowania
        Assert.Equal(2, asked);
        vault.UnlockHook = () => { hosts.Unlock("haslo-glowne-testowe"); return true; };
        Assert.True(vault.EnsureUnlocked());
        Assert.Equal(Secret, vault.Get("explorer3000/x"));
    }

    [Fact]
    public void Saved_passwords_with_master_password_vault()
    {
        var dir = NewDir();
        var hosts = HostsStore.Load(dir);
        var db = SampleDb(out var nas, out var win, out _);
        hosts.Update(x => x.Hosts.AddRange(db.Hosts));
        var sys = new MemSecretStore(listable: true);
        var nasFiles = nas.Methods[0].Connection!.CredentialTarget;
        var rdpT = win.SecretTarget(win.Methods[0]);
        sys.Set(nasFiles, "admin", Secret);
        sys.Set(rdpT, "jan", Secret);
        var vault = new VaultSecretStore(hosts, sys);
        int used = 0;
        vault.Used += () => used++;
        Assert.Equal(2, vault.EnablePassword("haslo-glowne-testowe", HostsVault.KnownTargets(hosts.Database)));
        Assert.Empty(sys.Data); // przeniesione do bazy
        vault.Set("explorer3000/vnc/x@gone:5900", "x", Secret); // osierocony w bazie
        sys.Set(nasFiles, "admin", Secret); // resztka w magazynie systemu
        Assert.True(vault.Exists(rdpT));
        Assert.False(vault.Exists("explorer3000/nic"));
        Assert.Equal(0, used);
        Assert.True(vault.Quiet.Exists(rdpT));
        Assert.Equal(3, vault.List()!.Count);
        var cand = SavedPasswords.Candidates(hosts.Database);
        var scan = SavedPasswords.Scan(cand, hosts, vault.System, "Magazyn");
        Assert.Equal(4, scan.Items.Count); // 3 w bazie + 1 w systemie
        Assert.Equal(2, scan.Items.Count(i => i.Target == nasFiles));
        Assert.Contains(scan.Items, i => i.Target == nasFiles && i.Location == SecretLocation.Vault && i.LocationName == SavedPasswords.VaultPlace);
        var orphan = scan.Items.Single(i => i.IsOrphan);
        Assert.Equal(SecretLocation.Vault, orphan.Location);
        Assert.Equal("x", orphan.User);
        Assert.Equal(0, used); // skan nie jest użyciem hasła

        var vaultItems = scan.Items.Where(i => i.Location == SecretLocation.Vault && (i.IsOrphan || i.Kind == SavedPasswordKind.Rdp)).ToList();
        var res = SavedPasswords.Forget(hosts, vault.System, vaultItems);
        Assert.Equal(2, res.Removed.Count);
        Assert.False(hosts.HasSecret(rdpT));
        Assert.True(hosts.HasSecret(nasFiles));
        var again = HostsStore.Load(dir);
        again.Unlock("haslo-glowne-testowe");
        Assert.False(again.HasSecret(rdpT));
        Assert.True(again.HasSecret(nasFiles));
        Assert.Equal(1, again.SecretCount);

        var sysItem = scan.Items.Single(i => i.Target == nasFiles && i.Location == SecretLocation.System);
        Assert.Single(SavedPasswords.Forget(hosts, vault.System, new[] { sysItem }).Removed);
        Assert.False(sys.Data.ContainsKey(nasFiles));
        Assert.True(hosts.HasSecret(nasFiles));

        hosts.Lock();
        var locked = SavedPasswords.Scan(SavedPasswords.Candidates(hosts.Database), hosts, vault.System, "M");
        Assert.Empty(locked.Items);
        Assert.False(locked.SystemChecked);
        var vaultNas = scan.Items.Single(i => i.Target == nasFiles && i.Location == SecretLocation.Vault);
        var res3 = SavedPasswords.Forget(hosts, vault.System, new[] { vaultNas });
        Assert.Contains("zablokowana", Assert.Single(res3.Failed).Error);
        Assert.False(hosts.HasSecret(nasFiles));
        Assert.False(vault.Exists(nasFiles));
    }

    // ================================================================ batchtest (bez serwera)

    static HostEntry Sftp(string name, string group, string user, string addr = "localhost", RemoteAuth auth = RemoteAuth.Password, string? key = null)
    {
        var h = new HostEntry { Name = name, Address = addr, Group = group, User = user, KeyPath = key };
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = addr, User = user, Port = 22, Auth = auth, KeyPath = auth == RemoteAuth.Key ? key : null } });
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh });
        return h;
    }

    static HostEntry SshOnly(string name, string group, string user, string addr = "localhost", int? port = null, string? methodUser = null)
    {
        var h = new HostEntry { Name = name, Address = addr, Group = group, User = user };
        h.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh, Port = port, User = methodUser });
        return h;
    }

    [Fact]
    public void Ssh_key_picker_tree_selection_and_targets()
    {
        var db = new HostsDatabase { GroupOrder = { "A", "A/B", "Pusta" } };
        var h1 = Sftp("h1", "A", "u1");
        var h2 = SshOnly("h2", "A/B", "u2", port: 2222, methodUser: "root");
        var h3 = new HostEntry { Name = "h3", Address = "ftp.x", User = "f" };
        h3.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Protocol = RemoteProtocol.Ftp, Host = "ftp.x", User = "f", Port = 21 } });
        var h4 = Sftp("h4", "A/B", "u4");
        var h5 = new HostEntry { Name = "h5", Address = "rdp.x" };
        h5.Methods.Add(new HostMethod { Kind = HostMethodKind.Rdp });
        var h6 = Sftp("h6", "", "u6", addr: "zeta.example");
        h6.Notes = "notatka specjalna";
        db.Hosts.AddRange(new[] { h1, h2, h3, h4, h5, h6 });
        var p = new SshKeyPicker(db);
        Assert.Equal(4, p.Count); // tylko hosty z SFTP albo SSH
        var tree = p.Tree(null);
        Assert.Equal("A", Assert.Single(tree.Groups).Name);
        Assert.Same(h6, Assert.Single(tree.Hosts));
        var a = tree.Groups[0];
        var ab = a.Groups[0];
        Assert.False(p.State(a));
        p.Toggle(a);
        Assert.True(p.Selected.SetEquals(new[] { h1.Id, h2.Id, h4.Id }));
        Assert.True(p.State(a) == true && p.State(ab) == true);
        p.Set(h2.Id, false);
        Assert.Null(p.State(a));
        Assert.Null(p.State(ab));
        p.Toggle(a);
        Assert.True(p.State(a));
        p.Toggle(a);
        Assert.Empty(p.Selected);
        p.Set(h3.Id, true);
        Assert.Empty(p.Selected); // FTP nie daje się zaznaczyć
        var filtered = p.Tree("h2");
        Assert.Same(h2, SshKeyPicker.HostsIn(filtered).Single());
        Assert.Same(h6, SshKeyPicker.HostsIn(p.Tree("specjalna")).Single());
        Assert.Same(h2, SshKeyPicker.HostsIn(p.Tree("root")).Single());
        p.Set(h4.Id, true);
        p.Set(filtered, true);
        Assert.True(p.Selected.SetEquals(new[] { h2.Id, h4.Id }));
        p.Set(filtered.Groups[0], false);
        Assert.True(p.Selected.SetEquals(new[] { h4.Id }));
        p.Set(h1.Id, true); p.Set(h2.Id, true); p.Set(h6.Id, true);
        Assert.Equal("h2,h4,h1,h6", string.Join(",", p.SelectedTargets().Select(t => t.Host.Name)));
        var t2 = p.TargetOf(h2.Id)!;
        Assert.True(t2.OneOff);
        Assert.Equal(2222, t2.Connection.Port);
        Assert.Equal("root", t2.Connection.User);
        Assert.Equal("localhost", t2.Connection.Host);
        Assert.Equal(RemoteProtocol.Sftp, t2.Connection.Protocol);
        Assert.Equal(RemoteAuth.Password, t2.Connection.Auth);
        Assert.Equal("hasło", t2.Login(null));
        Assert.DoesNotContain(db.Connections, c => c.Id == t2.Connection.Id);
        var t4 = p.TargetOf(h4.Id)!;
        Assert.False(t4.OneOff);
        Assert.Same(h4.Methods[0].Connection, t4.Connection);
        var tmpKey = Path.Combine(_root, "klucz");
        File.WriteAllText(tmpKey, "x");
        h2.KeyPath = tmpKey;
        var t2k = SshKeyTarget.For(h2)!;
        Assert.Equal(RemoteAuth.Key, t2k.Connection.Auth);
        Assert.Equal("ten klucz", t2k.Login(tmpKey));
        Assert.Equal("klucz klucz", t2k.Login("/inny/plik"));
        h2.KeyPath = "/nie/ma/takiego";
        Assert.Equal(RemoteAuth.Password, SshKeyTarget.For(h2)!.Connection.Auth);
    }

    [Fact]
    public void Switching_hosts_to_key_and_back_and_host_key_storage()
    {
        var db = new HostsDatabase();
        var h1 = Sftp("h1", "", "u1");
        var h4 = Sftp("h4", "", "u4", auth: RemoteAuth.Password);
        h4.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = "localhost", User = "backup", Port = 22, Auth = RemoteAuth.Password } });
        h4.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Host = "localhost", User = "u4", Port = 2200, Auth = RemoteAuth.Key, KeyPath = "/stary" } });
        h4.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = new RemoteConnection { Protocol = RemoteProtocol.Ftp, Host = "localhost", User = "u4", Port = 21 } });
        var h2 = SshOnly("h2", "", "u2");
        var h7 = Sftp("h7", "", "u7", auth: RemoteAuth.Key, key: "/nowy");
        db.Hosts.AddRange(new[] { h1, h4, h2, h7 });
        var p = new SshKeyPicker(db);
        var targets = new[] { h1, h4, h2, h7 }.Select(h => p.TargetOf(h.Id)!).ToList();
        var r = SshKeyBatch.SwitchToKey(db, targets, "/nowy");
        var c1 = h1.Methods[0].Connection!;
        Assert.Equal(4, r.Hosts);
        Assert.Equal(RemoteAuth.Key, c1.Auth);
        Assert.Equal("/nowy", c1.KeyPath);
        Assert.Equal("/nowy", h1.KeyPath);
        Assert.Equal(RemoteAuth.Key, h4.Methods[0].Connection!.Auth);
        Assert.Equal(RemoteAuth.Password, h4.Methods[2].Connection!.Auth); // inny użytkownik zostaje na haśle
        Assert.Equal("/nowy", h4.Methods[3].Connection!.KeyPath);
        Assert.Equal(RemoteAuth.Key, h4.Methods[3].Connection!.Auth);
        Assert.Equal(RemoteAuth.Password, h4.Methods[4].Connection!.Auth); // FTP bez zmian
        Assert.Equal("/nowy", h2.KeyPath);
        Assert.Equal(3, r.Changed.Count);
        Assert.DoesNotContain(h7.Methods[0].Connection!, r.Changed);
        Assert.Contains(c1.CredentialTarget, r.SecretTargets);
        Assert.Contains(h4.Methods[3].Connection!.CredentialTarget, r.SecretTargets);
        Assert.DoesNotContain(h4.Methods[2].Connection!.CredentialTarget, r.SecretTargets);
        Assert.DoesNotContain(h7.Methods[0].Connection!.CredentialTarget, r.SecretTargets);
        var back = SshKeyBatch.SwitchToPassword(db, h4.Id);
        Assert.Equal(2, back.Changed.Count);
        Assert.Equal(RemoteAuth.Password, h4.Methods[0].Connection!.Auth);
        Assert.Equal(RemoteAuth.Password, h4.Methods[3].Connection!.Auth);
        Assert.Equal("/nowy", h4.KeyPath);
        var gone = SshKeyBatch.SwitchToKey(db, new[] { new SshKeyTarget { Host = new HostEntry(), Method = new HostMethod(), Connection = new RemoteConnection() } }, "/x");
        Assert.Equal(0, gone.Hosts);

        var t2 = p.TargetOf(h2.Id)!;
        t2.Connection.HostKeyAlgorithm = "ssh-ed25519";
        t2.Connection.HostKeySha256 = "SHA256:abc";
        Assert.True(SshKeyBatch.StoreHostKey(db, t2));
        Assert.Equal("SHA256:abc", h2.Methods[0].HostKeySha256);
        Assert.Equal("SHA256:abc", SshKeyTarget.For(h2)!.Connection.HostKeySha256);
        var json = JsonSerializer.Serialize(db, HostsStore.Json);
        var back2 = JsonSerializer.Deserialize<HostsDatabase>(json, HostsStore.Json)!;
        Assert.Equal("SHA256:abc", back2.Hosts.First(h => h.Id == h2.Id).Methods[0].HostKeySha256);
        Assert.DoesNotContain("HostKey", JsonSerializer.Serialize(new HostMethod(), HostsStore.Json));
        var before = h2.Clone();
        var edited = h2.Clone();
        edited.Name = "inna nazwa";
        HostEdit.Prepare(edited, before);
        Assert.Equal("SHA256:abc", edited.Methods[0].HostKeySha256);
        edited.Methods[0].Port = 2022;
        HostEdit.Prepare(edited, before);
        Assert.Null(edited.Methods[0].HostKeySha256);
        var edited2 = h2.Clone();
        edited2.Address = "inny.host";
        HostEdit.Prepare(edited2, before);
        Assert.Null(edited2.Methods[0].HostKeySha256);
        Assert.Equal(OperatingSystem.IsWindows(), SshKeyBatch.SamePath("C:/a/b", "c:\\A\\B"));
    }
}
