using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

public sealed class SshfsMountTests
{
    static RemoteConnection C(string host = "nas.lan", string user = "ola", int port = 22, RemoteAuth auth = RemoteAuth.Password) =>
        new() { Name = "NAS", Host = host, User = user, Port = port, Auth = auth, KeyPath = "/home/ola/.ssh/id_ed25519" };

    [Theory]
    [InlineData("-oProxyCommand=x", "ola")]
    [InlineData("nas.lan\nx", "ola")]
    [InlineData("nas lan", "ola")]
    [InlineData("nas.lan", "-x")]
    [InlineData("nas.lan", "o la")]
    public void Rejects_option_like_fields(string host, string user) => Assert.NotNull(SshfsMount.Validate(C(host, user), "/"));

    [Fact]
    public void Accepts_normal_fields()
    {
        Assert.Null(SshfsMount.Validate(C(), "/mnt/tank/dane"));
        Assert.NotNull(SshfsMount.Validate(C(), "/a\nb"));
    }

    [Fact]
    public void Pinned_arguments_are_strict()
    {
        var a = SshfsMount.Arguments(C(port: 2222), "/dane", "/home/ola/Serwery/NAS", SshfsTrust.Pinned, null, "/k/known_hosts");
        Assert.Equal("ola@nas.lan:/dane", a[0]);
        Assert.Equal("/home/ola/Serwery/NAS", a[1]);
        var o = a[3].Split(',');
        Assert.Contains("StrictHostKeyChecking=yes", o);
        Assert.Contains("UserKnownHostsFile=/k/known_hosts", o);
        Assert.Contains("GlobalKnownHostsFile=/dev/null", o);
        Assert.Contains("port=2222", o);
        Assert.Contains("password_stdin", o);
        Assert.Contains("NumberOfPasswordPrompts=1", o);
        Assert.Contains("PreferredAuthentications=password", o);
        Assert.DoesNotContain(o, x => x.Contains("StrictHostKeyChecking=no"));
    }

    [Fact]
    public void Ssh_config_profile_uses_alias_and_system_known_hosts()
    {
        var c = C(auth: RemoteAuth.Key);
        var alias = SshfsMount.SshConfigAlias(c, ["NAS", "*.lan"]);
        Assert.Equal("NAS", alias);
        var a = SshfsMount.Arguments(c, "", "/m", SshfsTrust.SshConfig, alias, null);
        Assert.Equal("NAS:", a[0]);
        Assert.DoesNotContain("UserKnownHostsFile", a[3]);
        Assert.Contains("BatchMode=yes", a[3]);
        Assert.Null(SshfsMount.SshConfigAlias(C(host: "inny"), ["*.lan"]));
    }

    [Fact]
    public void Known_hosts_replaces_only_this_host()
    {
        var key = new byte[] { 0, 0, 0, 11, 1, 2, 3 };
        var text = SshfsMount.UpdateKnownHosts("[nas.lan]:2222 ssh-ed25519 OLD\nother ssh-rsa X\n", "nas.lan", 2222, "ssh-ed25519", key);
        Assert.Equal($"other ssh-rsa X\n[nas.lan]:2222 ssh-ed25519 {Convert.ToBase64String(key)}\n", text);
        Assert.Equal("nas.lan", SshfsMount.KnownHostsName("nas.lan", 22));
        Assert.StartsWith("SHA256:", SshfsMount.Fingerprint(key));
        Assert.DoesNotContain("=", SshfsMount.Fingerprint(key));
    }

    [Fact]
    public void Key_type_from_blob()
    {
        var blob = new byte[] { 0, 0, 0, 7 }.Concat("ssh-rsa"u8.ToArray()).Concat(new byte[] { 0, 0, 0, 1, 1 }).ToArray();
        Assert.Equal("ssh-rsa", SshfsMount.KeyType(blob));
        Assert.Contains(" ssh-rsa ", SshfsMount.UpdateKnownHosts(null, "h", 22, "rsa-sha2-512", blob));
    }

    [Fact]
    public void Mount_point_under_serwery() =>
        Assert.Equal("/home/ola/Serwery/NAS", SshfsMount.MountPoint("/home/ola", C()));

    [Theory]
    [InlineData("No ED25519 host key is known for 127.0.0.1 and you have requested strict checking.\nHost key verification failed.", SshfsFailure.HostKey)]
    [InlineData("e3ktest@127.0.0.1: Permission denied (publickey,password,keyboard-interactive).", SshfsFailure.Auth)]
    [InlineData("ssh: Could not resolve hostname nas.invalid: Name or service not known", SshfsFailure.Network)]
    [InlineData("ssh: connect to host 127.0.0.1 port 2299: Connection refused", SshfsFailure.Network)]
    [InlineData("ola@nas:/nie/ma: No such file or directory", SshfsFailure.NoPath)]
    [InlineData("read: Connection reset by peer", SshfsFailure.Other)]
    [InlineData(null, SshfsFailure.Other)]
    public void Diagnoses_ssh_log(string? log, SshfsFailure expected) => Assert.Equal(expected, SshfsMount.Diagnose(log));

    [Fact]
    public void Ssh_log_goes_to_ssh_command_only_when_safe()
    {
        var a = SshfsMount.Arguments(C(), "/", "/m", SshfsTrust.Pinned, null, "/k", "/run/user/1000/e3k.log");
        Assert.Contains("ssh_command=ssh -E /run/user/1000/e3k.log", a[3].Split(','));
        foreach (var bad in new[] { "/run/user/1000/a b.log", "/run/a,b.log", "względna.log", "/run/a'b.log", "" })
            Assert.DoesNotContain("ssh_command", string.Join(" ", SshfsMount.Arguments(C(), "/", "/m", SshfsTrust.Pinned, null, "/k", bad)));
    }

    [Theory]
    [InlineData("e3ktest@127.0.0.1: Permission denied (publickey,password,keyboard-interactive).", false)]
    [InlineData("ola@nas: Permission denied (publickey,keyboard-interactive).", true)]
    [InlineData("ola@nas: Permission denied (publickey).", false)]
    [InlineData("Host key verification failed.", false)]
    public void Keyboard_interactive_retry_only_when_server_lacks_password(string log, bool expected) =>
        Assert.Equal(expected, SshfsMount.NeedsKeyboardInteractive(log));

    [Fact]
    public void Keyboard_interactive_variant()
    {
        var o = SshfsMount.Arguments(C(), "/", "/m", SshfsTrust.Pinned, null, "/k", null, keyboardInteractive: true)[3].Split(',');
        Assert.Contains("PreferredAuthentications=keyboard-interactive", o);
        Assert.DoesNotContain("PreferredAuthentications=password", o);
        var key = SshfsMount.Arguments(C(auth: RemoteAuth.Key), "/", "/m", SshfsTrust.Pinned, null, "/k")[3];
        Assert.DoesNotContain("PreferredAuthentications", key);
    }
}
