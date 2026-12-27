using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

// ---------------------------------------------------------------- bez serwera: ssh -G, known_hosts, agent

public sealed class SshConfigParseTests
{
    [Fact]
    public void Parses_alias_with_explicit_key()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var info = SshConfig.Parse("""
            user jan
            hostname 10.0.0.40
            port 2222
            identitiesonly yes
            identityfile ~/.ssh/klucz_vm
            identityagent SSH_AUTH_SOCK
            hostkeyalias none
            userknownhostsfile ~/.ssh/known_hosts ~/.ssh/known_hosts2
            globalknownhostsfile /etc/ssh/ssh_known_hosts /etc/ssh/ssh_known_hosts2
            hashknownhosts yes
            proxyjump none
            """, "moja-vm");
        Assert.Equal("10.0.0.40", info.HostName);
        Assert.Equal(2222, info.Port);
        Assert.Equal("jan", info.User);
        Assert.True(info.IdentitiesOnly);
        Assert.True(info.ExplicitIdentities);
        Assert.Equal(Path.Combine(home, ".ssh/klucz_vm"), info.IdentityFiles.Single());
        Assert.Null(info.HostKeyAlias);
        Assert.Null(info.Proxy);
        Assert.True(info.HashKnownHosts);
        Assert.True(info.IsConfigured);
        Assert.Equal(Path.Combine(home, ".ssh/known_hosts"), info.UserKnownHostsFiles[0]);
    }

    [Fact]
    public void Default_identity_list_is_not_explicit()
    {
        var info = SshConfig.Parse("hostname nas.lan\nport 22\nidentityfile ~/.ssh/id_rsa\nidentityfile ~/.ssh/id_ecdsa\nidentityfile ~/.ssh/id_ed25519\nproxycommand ssh -W %h:%p jump\n", "nas.lan");
        Assert.False(info.ExplicitIdentities);
        Assert.Null(info.ExplicitKey);
        Assert.Equal("ProxyCommand ssh -W %h:%p jump", info.Proxy);
    }

    [Fact]
    public void Real_ssh_resolves_alias_from_config_file()
    {
        if (SshConfig.FindSsh() == null) return;
        var dir = Directory.CreateTempSubdirectory("e3k-sshcfg").FullName;
        try
        {
            var cfg = Path.Combine(dir, "config");
            File.WriteAllText(cfg, "Host moja-vm\n  HostName 10.1.2.3\n  Port 2200\n  User ola\n  IdentityFile ~/.ssh/klucz_vm\n  IdentitiesOnly yes\n");
            SshConfig.ConfigFile = cfg;
            SshConfig.ClearCache();
            var info = SshConfig.Resolve("moja-vm");
            Assert.NotNull(info);
            Assert.Equal("10.1.2.3", info!.HostName);
            Assert.Equal(2200, info.Port);
            Assert.Equal("ola", info.User);
            Assert.True(info.IdentitiesOnly);
            Assert.EndsWith("klucz_vm", info.IdentityFiles.Single());
            // Port i użytkownik wpisane w programie wygrywają (jak -p i -l w terminalu).
            var forced = SshConfig.Resolve("moja-vm", 22, "jan");
            Assert.Equal(22, forced!.Port);
            Assert.Equal("jan", forced.User);
            Assert.Null(SshConfig.Resolve("-oProxyCommand=x"));
        }
        finally
        {
            SshConfig.ConfigFile = null;
            SshConfig.ClearCache();
            Directory.Delete(dir, true);
        }
    }
}

public sealed class KnownHostsTests
{
    static byte[] Blob(string type, byte fill)
    {
        var t = Encoding.ASCII.GetBytes(type);
        var b = new List<byte>();
        b.AddRange(new byte[] { 0, 0, 0, (byte)t.Length });
        b.AddRange(t);
        b.AddRange(new byte[] { 0, 0, 0, 4, fill, fill, fill, fill });
        return b.ToArray();
    }

    static string Line(string hosts, byte[] blob, string? marker = null) =>
        (marker != null ? marker + " " : "") + $"{hosts} {SshAgent.KeyTypeOf(blob)} {Convert.ToBase64String(blob)}";

    [Fact]
    public void Entry_names_follow_ssh()
    {
        Assert.Equal("nas.lan", KnownHosts.EntryName("NAS.lan", 22));
        Assert.Equal("[nas.lan]:2222", KnownHosts.EntryName("nas.lan", 2222));
        Assert.Equal("[::1]:2222", KnownHosts.EntryName("[::1]", 2222));
        Assert.Equal("alias", KnownHosts.EntryName("nas.lan", 2222, "alias"));
    }

    [Fact]
    public void Verdicts_plain_hashed_wildcard_and_revoked()
    {
        var dir = Directory.CreateTempSubdirectory("e3k-kh").FullName;
        try
        {
            var file = Path.Combine(dir, "known_hosts");
            var good = Blob("ssh-ed25519", 1);
            var other = Blob("ssh-ed25519", 2);
            var rsa = Blob("ssh-rsa", 3);
            var bad = Blob("ssh-ed25519", 9);
            File.WriteAllLines(file, new[]
            {
                "# komentarz",
                Line("nas.lan,10.0.0.5", good),
                Line(KnownHosts.HashName("[vm.lan]:2222"), good),
                Line("*.office,!secret.office", rsa),
                Line("*", bad, "@revoked"),
                Line("*.lan", good, "@cert-authority"),
            });
            string[] files = { file, Path.Combine(dir, "brak") };
            Assert.Equal(HostKeyVerdict.Trusted, KnownHosts.Check(files, "nas.lan", good).Verdict);
            Assert.Equal(HostKeyVerdict.Trusted, KnownHosts.Check(files, "10.0.0.5", good).Verdict);
            var changed = KnownHosts.Check(files, "nas.lan", other);
            Assert.Equal(HostKeyVerdict.Changed, changed.Verdict);
            Assert.Equal(SshKeys.Fingerprint(good), changed.Known.Single());
            Assert.Equal(HostKeyVerdict.Trusted, KnownHosts.Check(files, "[vm.lan]:2222", good).Verdict);
            Assert.Equal(HostKeyVerdict.Unknown, KnownHosts.Check(files, "vm.lan", good).Verdict); // inny port
            Assert.Equal(HostKeyVerdict.Trusted, KnownHosts.Check(files, "pc.office", rsa).Verdict);
            Assert.Equal(HostKeyVerdict.Unknown, KnownHosts.Check(files, "secret.office", rsa).Verdict);
            // Klucz innego typu niż zapisany: nieznany (pytanie), a nie „zmieniony”.
            Assert.Equal(HostKeyVerdict.Unknown, KnownHosts.Check(files, "nas.lan", rsa).Verdict);
            Assert.Equal(HostKeyVerdict.Revoked, KnownHosts.Check(files, "cokolwiek", bad).Verdict);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Add_and_replace_keep_other_hosts_and_backup()
    {
        var dir = Directory.CreateTempSubdirectory("e3k-kh").FullName;
        try
        {
            var file = Path.Combine(dir, "sub", "known_hosts");
            var first = Blob("ssh-ed25519", 1);
            var second = Blob("ssh-ed25519", 2);
            KnownHosts.Add(file, "[vm]:2222", first, hash: false);
            KnownHosts.Add(file, "other", first, hash: true);
            Assert.Equal(HostKeyVerdict.Trusted, KnownHosts.Check(new[] { file }, "other", first).Verdict);
            Assert.StartsWith("|1|", File.ReadAllLines(file)[1]);
            KnownHosts.Add(file, "[vm]:2222", second, hash: false, replace: true);
            Assert.Equal(HostKeyVerdict.Trusted, KnownHosts.Check(new[] { file }, "[vm]:2222", second).Verdict);
            Assert.Equal(HostKeyVerdict.Changed, KnownHosts.Check(new[] { file }, "[vm]:2222", first).Verdict);
            Assert.Equal(HostKeyVerdict.Trusted, KnownHosts.Check(new[] { file }, "other", first).Verdict);
            Assert.True(File.Exists(file + ".old"));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Hash_matches_ssh_keygen()
    {
        var keygen = SshKeys.FindSshKeygen();
        if (keygen == null) return;
        var dir = Directory.CreateTempSubdirectory("e3k-kh").FullName;
        try
        {
            var file = Path.Combine(dir, "known_hosts");
            var key = Blob("ssh-ed25519", 7);
            KnownHosts.Add(file, "[vm.lan]:2222", key, hash: true);
            // ssh-keygen -F znajduje nasz zahaszowany wpis - ten sam format co HashKnownHosts.
            var psi = new ProcessStartInfo(keygen) { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var a in new[] { "-F", "[vm.lan]:2222", "-f", file }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
            Assert.Contains("ssh-ed25519", output);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Agent_address_from_identity_agent()
    {
        string? Env(string n) => n switch { "SSH_AUTH_SOCK" => "/run/user/1000/ssh-agent.socket", "MOJ" => "/tmp/moj.sock", _ => null };
        Assert.Equal("/run/user/1000/ssh-agent.socket", SshAgent.AddressFor(null, Env));
        Assert.Equal("/run/user/1000/ssh-agent.socket", SshAgent.AddressFor("SSH_AUTH_SOCK", Env));
        Assert.Equal("/tmp/moj.sock", SshAgent.AddressFor("$MOJ", Env));
        Assert.Equal("/tmp/inny.sock", SshAgent.AddressFor("/tmp/inny.sock", Env));
        Assert.Null(SshAgent.AddressFor("none", Env));
        if (!OperatingSystem.IsWindows()) Assert.Null(SshAgent.AddressFor(null, _ => null));
    }
}

// ---------------------------------------------------------------- z prawdziwym sshd i ssh-agent

/// <summary>
/// Prywatny sshd (bez roota, tylko 127.0.0.1, wyłącznie klucze, hasła odrzucane) i ssh-agent
/// z własnym gniazdem. Brak sshd / ssh-agent (Windows, Android) = testy nic nie robią.
/// </summary>
public sealed class SshServerFixture : IDisposable
{
    public string Dir { get; } = "";
    public int Port { get; }
    public string AgentSocket { get; } = "";
    public bool Available { get; }
    public string User { get; } = Environment.UserName;
    public const string Passphrase = "tajne hasło 123";
    readonly Process? _sshd, _agent;

    /// <summary>Gdzie indziej niż w Archu (np. /usr/sbin/sshd w Ubuntu) testy ruszają dopiero po wskazaniu serwera.</summary>
    public static string Sshd => Environment.GetEnvironmentVariable("E3K_TEST_SSHD") ?? "/usr/bin/sshd";

    public string Key(string name) => Path.Combine(Dir, name);

    public SshServerFixture()
    {
        if (OperatingSystem.IsWindows() || !File.Exists(Sshd) || !File.Exists("/usr/bin/ssh-agent") || SshKeys.FindSshKeygen() == null) return;
        Dir = Directory.CreateTempSubdirectory("e3k-sshd").FullName;
        Keygen("host_ed25519", "ed25519", "");
        Keygen("host2_ed25519", "ed25519", "");
        Keygen("user_enc", "ed25519", Passphrase);
        Keygen("user_rsa", "rsa", "");
        Keygen("user_other", "ed25519", "");
        File.WriteAllText(Key("authorized_keys"), File.ReadAllText(Key("user_enc.pub")) + File.ReadAllText(Key("user_rsa.pub")));
        Port = TestPorts.Free();
        File.WriteAllText(Key("sshd_config"), $"""
            Port {Port}
            ListenAddress 127.0.0.1
            HostKey {Key("host_ed25519")}
            AuthorizedKeysFile {Key("authorized_keys")}
            PasswordAuthentication no
            KbdInteractiveAuthentication no
            UsePAM no
            StrictModes no
            PidFile {Key("sshd.pid")}
            PerSourcePenalties no
            MaxStartups 100
            Subsystem sftp internal-sftp
            """);
        // OpenSSH starszy niż 9.8 nie zna tej opcji i z nią nie rusza.
        using (var check = Start(Sshd, "-t", "-f", Key("sshd_config")))
        {
            check.WaitForExit();
            if (check.ExitCode != 0) File.WriteAllLines(Key("sshd_config"), File.ReadAllLines(Key("sshd_config")).Where(l => !l.StartsWith("PerSourcePenalties", StringComparison.Ordinal)));
        }
        _sshd = Start(Sshd, "-D", "-e", "-f", Key("sshd_config"));
        AgentSocket = Key("agent.sock");
        _agent = Start("/usr/bin/ssh-agent", "-D", "-a", AgentSocket);
        for (int i = 0; i < 50 && !(File.Exists(AgentSocket) && PortOpen()); i++) Thread.Sleep(100);
        Available = File.Exists(AgentSocket) && PortOpen();
    }

    bool PortOpen()
    {
        try
        {
            using var c = new TcpClient();
            c.Connect(IPAddress.Loopback, Port);
            return true;
        }
        catch
        {
            return false;
        }
    }

    void Keygen(string name, string type, string passphrase)
    {
        var args = new List<string> { "-q", "-t", type, "-N", passphrase, "-C", name, "-f", Key(name) };
        if (type == "rsa") args.InsertRange(3, new[] { "-b", "2048" });
        Run(SshKeys.FindSshKeygen()!, null, args.ToArray());
    }

    static Process Start(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        p.ErrorDataReceived += (_, _) => { };
        p.OutputDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        return p;
    }

    public static void Run(string exe, Dictionary<string, string>? env, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"{exe} {string.Join(' ', args)}: {err.Result}");
    }

    /// <summary>ssh-add do agenta testu; hasło przez SSH_ASKPASS (skrypt wypisuje zmienną), jak przy odblokowaniu w KWallet.</summary>
    public void AgentAdd(string name, string? passphrase = null)
    {
        var askpass = Key("askpass.sh");
        File.WriteAllText(askpass, "#!/bin/sh\nprintf '%s\\n' \"$E3K_TEST_PASS\"\n");
        File.SetUnixFileMode(askpass, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Run("/usr/bin/ssh-add", new() { ["SSH_AUTH_SOCK"] = AgentSocket, ["SSH_ASKPASS"] = askpass, ["SSH_ASKPASS_REQUIRE"] = "force", ["DISPLAY"] = ":0", ["E3K_TEST_PASS"] = passphrase ?? "" }, Key(name));
    }

    public void AgentClear() => Run("/usr/bin/ssh-add", new() { ["SSH_AUTH_SOCK"] = AgentSocket }, "-D");

    /// <summary>~/.ssh/config testu: alias „devtest” na ten sshd, własny known_hosts i agent.</summary>
    public void Config(string extra = "", bool agent = true)
    {
        File.WriteAllText(Key("config"), $"""
            Host devtest
              HostName 127.0.0.1
              Port {Port}
              User {User}
              UserKnownHostsFile {Key("known_hosts")}
              GlobalKnownHostsFile /dev/null
              IdentityAgent {(agent ? AgentSocket : "none")}
            {extra}
            """);
        SshConfig.ConfigFile = Key("config");
        SshConfig.ClearCache();
    }

    public void Dispose()
    {
        foreach (var p in new[] { _sshd, _agent })
        {
            try { p?.Kill(true); } catch { }
            p?.Dispose();
        }
        SshConfig.ConfigFile = null;
        SshConfig.ClearCache();
        if (Dir.Length > 0)
        {
            try { Directory.Delete(Dir, true); } catch { }
        }
    }
}

[CollectionDefinition("SshServer", DisableParallelization = true)]
public sealed class SshServerCollection : ICollectionFixture<SshServerFixture>;

/// <summary>Magazyn haseł w pamięci: test widzi, czy program coś zapisał.</summary>
sealed class MemorySecrets : ISecretStore
{
    public readonly Dictionary<string, string> Items = new();
    public string? Get(string target) => Items.TryGetValue(target, out var s) ? s : null;
    public void Set(string target, string user, string secret) => Items[target] = secret;
    public void Delete(string target) => Items.Remove(target);
}

[Collection("SshServer")]
public sealed class SftpLoginTests : IDisposable
{
    readonly SshServerFixture _s;
    readonly MemorySecrets _secrets = new();
    readonly List<HostKeyQuestion> _hostKeyQuestions = new();
    readonly List<SecretQuestion> _secretQuestions = new();
    bool _trust = true;
    string? _answer;

    public SftpLoginTests(SshServerFixture s)
    {
        _s = s;
        Remote.Secrets = _secrets;
        Remote.ConfirmHostKey = q =>
        {
            _hostKeyQuestions.Add(q);
            return _trust;
        };
        Remote.AskSecret = q =>
        {
            _secretQuestions.Add(q);
            return _answer == null ? null : new SecretAnswer(_answer, false);
        };
        Remote.ConnectionChanged = null;
        if (!s.Available) return;
        s.AgentClear();
        File.Delete(s.Key("known_hosts"));
        File.Delete(s.Key("known_hosts.old"));
        s.Config();
    }

    public void Dispose()
    {
        Remote.Secrets = null;
        Remote.ConfirmHostKey = null;
        Remote.AskSecret = null;
        Remote.Connections = null;
    }

    RemoteConnection Conn(RemoteAuth auth, string? key = null) => new()
    {
        Name = "devtest", Protocol = RemoteProtocol.Sftp, Host = "devtest", Port = _s.Port, User = _s.User, Auth = auth, KeyPath = key,
    };

    async Task<string> Whoami(RemoteConnection c)
    {
        using var client = await Remote.ConnectOnceAsync(c, null);
        Assert.True(client.IsConnected);
        return client.WorkingDirectory;
    }

    [Fact]
    public void Server_runs_where_sshd_is_installed()
    {
        // Pozostałe testy na Linuksie z sshd nie mogą się cicho pomijać.
        if (!OperatingSystem.IsWindows() && File.Exists(SshServerFixture.Sshd) && File.Exists("/usr/bin/ssh-agent")) Assert.True(_s.Available);
    }

    [Fact]
    public async Task Auto_uses_agent_key_with_passphrase_without_asking()
    {
        if (!_s.Available) return;
        _s.AgentAdd("user_enc", SshServerFixture.Passphrase);
        var c = Conn(RemoteAuth.Auto);
        Assert.Equal("/", (await Whoami(c))[..1]);
        Assert.Empty(_secretQuestions); // klucz z hasłem podpisał agent
        // Pierwsze połączenie: pytanie o nieznany klucz, odcisk SHA256, zapis do known_hosts.
        var q = Assert.Single(_hostKeyQuestions);
        Assert.False(q.Changed);
        Assert.StartsWith("SHA256:", q.Sha256);
        Assert.Equal("127.0.0.1", q.Address);
        Assert.Equal(_s.Key("known_hosts"), q.KnownHostsFile);
        Assert.Contains($"[127.0.0.1]:{_s.Port} ssh-ed25519 ", File.ReadAllText(_s.Key("known_hosts")));
        Assert.Equal(q.Sha256, c.HostKeySha256);
        // Nowe połączenie (bez klucza w programie) zna serwer z known_hosts: bez pytania.
        await Whoami(Conn(RemoteAuth.Auto));
        Assert.Single(_hostKeyQuestions);
    }

    [Fact]
    public async Task Default_port_takes_port_from_ssh_config()
    {
        if (!_s.Available) return;
        _s.AgentAdd("user_rsa");
        var c = Conn(RemoteAuth.Auto);
        c.Port = 22; // nowe połączenie z aliasem: port z ~/.ssh/config, jak ssh bez -p
        await Whoami(c);
        Assert.Equal($"127.0.0.1:{_s.Port}", Assert.Single(_hostKeyQuestions).Where);
    }

    [Fact]
    public async Task Agent_rsa_key_signs_with_sha2()
    {
        if (!_s.Available) return;
        _s.AgentAdd("user_rsa");
        await Whoami(Conn(RemoteAuth.Agent)); // sshd 10 odrzuca ssh-rsa (SHA-1): przejdzie tylko rsa-sha2-512
        Assert.Empty(_secretQuestions);
    }

    [Fact]
    public async Task Agent_mode_explains_missing_keys()
    {
        if (!_s.Available) return;
        var empty = await Assert.ThrowsAsync<InvalidOperationException>(() => Whoami(Conn(RemoteAuth.Agent)));
        Assert.Contains("ssh-add", empty.Message);
        _s.Config(agent: false);
        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => Whoami(Conn(RemoteAuth.Agent)));
        Assert.Contains("SSH_AUTH_SOCK", none.Message);
    }

    [Fact]
    public async Task Identities_only_limits_agent_keys()
    {
        if (!_s.Available) return;
        _s.AgentAdd("user_rsa");
        _s.Config($"  IdentityFile {_s.Key("user_other")}\n  IdentitiesOnly yes");
        // Agent ma pasujący klucz RSA, ale konfiguracja pozwala tylko na user_other (którego serwer nie zna).
        _answer = null;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Whoami(Conn(RemoteAuth.Auto)));
        Assert.Contains("publickey", ex.Message); // serwer przyjmuje tylko klucze - bez pytania o hasło konta
        Assert.Empty(_secretQuestions);
    }

    [Fact]
    public async Task Key_file_with_passphrase_is_asked_and_never_stored()
    {
        if (!_s.Available) return;
        _s.Config(agent: false);
        _answer = "złe hasło";
        var c = Conn(RemoteAuth.Key, _s.Key("user_enc"));
        Remote.AskSecret = q =>
        {
            _secretQuestions.Add(q);
            return new SecretAnswer(_secretQuestions.Count == 1 ? "złe hasło" : SshServerFixture.Passphrase, false);
        };
        await Whoami(c);
        Assert.Equal(2, _secretQuestions.Count);
        Assert.All(_secretQuestions, q => Assert.True(q.ForKey));
        Assert.Contains("Złe hasło", _secretQuestions[1].Error);
        Assert.Empty(_secrets.Items); // bez „Zapamiętaj” nic nie trafia do magazynu
        // Ani w zapisie połączenia (hosts.json / config.json / eksport).
        var json = JsonSerializer.Serialize(c) + JsonSerializer.Serialize(new HostEntry { Methods = { new HostMethod { Kind = HostMethodKind.Files, Connection = c } } });
        Assert.DoesNotContain(SshServerFixture.Passphrase, json);
        Assert.DoesNotContain("złe hasło", json);
    }

    [Fact]
    public async Task Key_file_in_agent_is_used_without_question()
    {
        if (!_s.Available) return;
        _s.AgentAdd("user_enc", SshServerFixture.Passphrase);
        await Whoami(Conn(RemoteAuth.Key, _s.Key("user_enc")));
        Assert.Empty(_secretQuestions);
    }

    [Fact]
    public async Task Auto_asks_for_passphrase_of_configured_key_not_in_agent()
    {
        if (!_s.Available) return;
        _s.Config($"  IdentityFile {_s.Key("user_enc")}", agent: false);
        _answer = SshServerFixture.Passphrase;
        await Whoami(Conn(RemoteAuth.Auto));
        var q = Assert.Single(_secretQuestions);
        Assert.True(q.ForKey);
        Assert.False(q.CanRemember); // automatycznie: hasło klucza tylko do tego połączenia
        Assert.Equal(_s.Key("user_enc"), q.KeyPath);
    }

    [Fact]
    public async Task Auto_without_usable_key_on_key_only_server_does_not_ask_password()
    {
        if (!_s.Available) return;
        _s.Config($"  IdentityFile {_s.Key("user_other")}", agent: false);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Whoami(Conn(RemoteAuth.Auto)));
        Assert.Contains("ssh-add", ex.Message);
        Assert.Empty(_secretQuestions);
    }

    [Fact]
    public async Task Changed_host_key_needs_explicit_consent()
    {
        if (!_s.Available) return;
        _s.AgentAdd("user_rsa");
        var name = $"[127.0.0.1]:{_s.Port}";
        var old = File.ReadAllText(_s.Key("host2_ed25519.pub")).Split(' ');
        File.WriteAllText(_s.Key("known_hosts"), $"{name} {old[0]} {old[1]}\n");
        // Odmowa: połączenie zablokowane, known_hosts bez zmian.
        _trust = false;
        await Assert.ThrowsAsync<HostKeyChangedException>(() => Whoami(Conn(RemoteAuth.Auto)));
        var q = Assert.Single(_hostKeyQuestions);
        Assert.True(q.Changed);
        Assert.Equal(SshKeys.Fingerprint(Convert.FromBase64String(old[1])), q.Previous!.Single());
        Assert.Contains(old[1], File.ReadAllText(_s.Key("known_hosts")));
        // Zgoda: nowy klucz zastępuje stary, stary w known_hosts.old.
        _trust = true;
        await Whoami(Conn(RemoteAuth.Auto));
        Assert.DoesNotContain(old[1], File.ReadAllText(_s.Key("known_hosts")));
        Assert.Contains(old[1], File.ReadAllText(_s.Key("known_hosts.old")));
        await Whoami(Conn(RemoteAuth.Auto));
        Assert.Equal(2, _hostKeyQuestions.Count);
    }

    [Fact]
    public async Task Changed_key_against_program_pin_is_reported()
    {
        if (!_s.Available) return;
        _s.AgentAdd("user_rsa");
        var c = Conn(RemoteAuth.Auto);
        c.HostKeyAlgorithm = "ssh-ed25519";
        c.HostKeySha256 = "SHA256:" + new string('A', 43);
        _trust = false;
        await Assert.ThrowsAsync<HostKeyChangedException>(() => Whoami(c));
        Assert.True(Assert.Single(_hostKeyQuestions).Changed);
        Assert.Equal("SHA256:" + new string('A', 43), c.HostKeySha256);
    }

    /// <summary>Rada przy wyłączonym agencie pasuje do systemu: na Windows nie ma systemctl ani SSH_AUTH_SOCK.</summary>
    [Fact]
    public void Missing_agent_message_fits_the_system()
    {
        var windows = SshAgent.NotRunning(windows: true);
        Assert.Contains("Start-Service ssh-agent", windows);
        Assert.DoesNotContain("systemctl", windows);
        Assert.DoesNotContain("SSH_AUTH_SOCK", windows);
        Assert.Contains("SSH_AUTH_SOCK", SshAgent.NotRunning(windows: false));
    }

    [Fact]
    public async Task Files_through_alias_list_copy_rename_delete()
    {
        if (!_s.Available) return;
        _s.AgentAdd("user_enc", SshServerFixture.Passphrase);
        var work = Directory.CreateDirectory(Path.Combine(_s.Dir, "dane")).FullName;
        File.WriteAllText(Path.Combine(work, "istniejacy.txt"), "x");
        var c = Conn(RemoteAuth.Auto);
        c.StartPath = work;
        Remote.Connections = () => new[] { c };
        try
        {
            var start = await Remote.StartUriAsync(c);
            Assert.EndsWith(work, start.TrimEnd('/'));
            Assert.Contains((await Remote.ListAsync(start)), e => e.Name == "istniejacy.txt");
            // Wysłanie, pobranie, zmiana nazwy i usunięcie pliku testowego.
            var uri = RemotePath.Format(c, work + "/test-e3k.txt");
            await Remote.UploadAsync(new MemoryStream(Encoding.UTF8.GetBytes("zażółć")), uri, false, null);
            Assert.Equal("zażółć", File.ReadAllText(Path.Combine(work, "test-e3k.txt")));
            var back = new MemoryStream();
            await Remote.DownloadAsync(uri, back, null);
            Assert.Equal("zażółć", Encoding.UTF8.GetString(back.ToArray()));
            var renamed = RemotePath.Format(c, work + "/test-e3k-2.txt");
            await Remote.RenameAsync(uri, renamed);
            Assert.True(File.Exists(Path.Combine(work, "test-e3k-2.txt")));
            await Remote.DeleteAsync(renamed);
            Assert.False(File.Exists(Path.Combine(work, "test-e3k-2.txt")));
            Assert.Empty(_secretQuestions);
        }
        finally
        {
            Remote.Disconnect(c);
        }
    }
}
