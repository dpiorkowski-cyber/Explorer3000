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
}
