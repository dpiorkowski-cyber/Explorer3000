using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Cztery drobiazgi okna hosta i kluczy SSH (znaleziska audytu 2, 3, 5 i ścieżki sshfs).</summary>
public sealed class AuditHostKeyDialogTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("e3k-host-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    static HostMethod Files(string? user, RemoteAuth auth = RemoteAuth.Password, RemoteProtocol protocol = RemoteProtocol.Sftp) =>
        new() { Kind = HostMethodKind.Files, User = user, Connection = new RemoteConnection { Protocol = protocol, Auth = auth } };

    // ---------------------------------------------------------- „Klucze…”: tylko ten sam użytkownik

    [Fact]
    public void Picked_key_switches_only_connections_of_the_same_user()
    {
        var own = Files(null);
        var same = Files("jan");
        var other = Files("root");
        var ftps = Files(null, protocol: RemoteProtocol.Ftps);
        var h = new HostEntry { Address = "nas", User = "stary", Methods = { own, same, other, ftps } };

        HostEdit.PasswordToKey(h, "jan"); // w polu „Użytkownik” jest już „jan”

        Assert.Equal(RemoteAuth.Key, own.Connection!.Auth);
        Assert.Equal(RemoteAuth.Key, same.Connection!.Auth);
        Assert.Equal(RemoteAuth.Password, other.Connection!.Auth);
        Assert.Equal(RemoteAuth.Password, ftps.Connection!.Auth);
    }

    // ---------------------------------------------------------- klucz serwera zaufany w trakcie edycji

    static HostEntry Host(out HostMethod files, out HostMethod ssh)
    {
        files = Files(null);
        files.Connection!.Host = "nas";
        ssh = new HostMethod { Kind = HostMethodKind.Ssh };
        return new HostEntry { Address = "nas", User = "jan", Methods = { files, ssh } };
    }

    [Fact]
    public void Server_key_trusted_while_the_window_was_open_survives_save()
    {
        var before = Host(out _, out _);
        var result = before.Clone(); // kopia w oknie
        var now = before.Clone();    // baza: instalacja klucza z okna zapisała zaufane klucze
        now.Methods[0].Connection!.HostKeySha256 = "SHA256:pliki";
        now.Methods[0].Connection!.HostKeyAlgorithm = "ssh-ed25519";
        now.Methods[1].HostKeySha256 = "SHA256:terminal";
        now.Methods[1].HostKeyAlgorithm = "ssh-ed25519";

        HostEdit.KeepLearnedTrust(result, before, now);

        Assert.Equal(("ssh-ed25519", "SHA256:pliki"), (result.Methods[0].Connection!.HostKeyAlgorithm, result.Methods[0].Connection!.HostKeySha256));
        Assert.Equal(("ssh-ed25519", "SHA256:terminal"), (result.Methods[1].HostKeyAlgorithm, result.Methods[1].HostKeySha256));
    }

    [Fact]
    public void Trust_forgotten_in_the_window_or_for_a_changed_address_does_not_come_back()
    {
        var before = Host(out var f, out var s);
        f.Connection!.HostKeySha256 = "SHA256:stary";
        s.HostKeySha256 = "SHA256:stary";
        var now = before.Clone();

        var forgotten = before.Clone(); // „Klucze serwerów…” → zapomnij
        forgotten.Methods[0].Connection!.HostKeySha256 = null;
        forgotten.Methods[1].HostKeySha256 = null;
        HostEdit.KeepLearnedTrust(forgotten, before, now);
        Assert.Null(forgotten.Methods[0].Connection!.HostKeySha256);
        Assert.Null(forgotten.Methods[1].HostKeySha256);

        // Klucz poznany pod starym adresem nie przechodzi na nowy.
        before = Host(out _, out _);
        now = before.Clone();
        now.Methods[0].Connection!.HostKeySha256 = "SHA256:poznany";
        now.Methods[1].HostKeySha256 = "SHA256:poznany";
        var moved = before.Clone();
        moved.Address = moved.Methods[0].Connection!.Host = "inny";
        HostEdit.KeepLearnedTrust(moved, before, now);
        Assert.Null(moved.Methods[0].Connection!.HostKeySha256);
        Assert.Null(moved.Methods[1].HostKeySha256);
    }

    // ---------------------------------------------------------- UserKnownHostsFile ze spacją

    [Fact]
    public void Known_hosts_path_with_spaces_is_not_split()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var info = SshConfig.Parse("userknownhostsfile /srv/Moje  Pliki/known hosts ~/.ssh/known_hosts2\nglobalknownhostsfile /etc/ssh/ssh_known_hosts /etc/ssh/ssh_known_hosts2\n", "h");
        Assert.Equal(["/srv/Moje  Pliki/known hosts", Path.Combine(home, ".ssh/known_hosts2")], info.UserKnownHostsFiles);
        Assert.Equal(["/etc/ssh/ssh_known_hosts", "/etc/ssh/ssh_known_hosts2"], info.GlobalKnownHostsFiles);
        Assert.Empty(SshConfig.Parse("userknownhostsfile none\n", "h").UserKnownHostsFiles);
    }

    [Fact]
    public void Known_hosts_path_with_spaces_from_real_ssh()
    {
        if (!OperatingSystem.IsLinux() || SshConfig.FindSsh() == null) return;
        var file = Path.Combine(_dir, "Moje Pliki", "known_hosts");
        var config = Path.Combine(_dir, "config");
        File.WriteAllText(config, $"Host *\n  UserKnownHostsFile \"{file}\" /dev/null\n");
        var old = SshConfig.ConfigFile;
        SshConfig.ConfigFile = config;
        SshConfig.ClearCache();
        try { Assert.Equal([file, "/dev/null"], SshConfig.Resolve("e3k-test")!.UserKnownHostsFiles); }
        finally
        {
            SshConfig.ConfigFile = old;
            SshConfig.ClearCache();
        }
    }

    // ---------------------------------------------------------- sshfs: ścieżki ze spacją i przecinkiem

    static string Output(string program, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEndAsync();
        var text = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(20000));
        _ = err.Result;
        return text;
    }

    /// <summary>Prawdziwe sshfs z atrapą ssh (zapisuje argumenty), a potem prawdziwe ssh czyta te opcje.</summary>
    [Theory]
    [InlineData("Moje Pliki")]
    [InlineData("a,b")]
    [InlineData("dane 100%, kopia \"x\"")]
    public void Sshfs_passes_key_and_known_hosts_paths_to_ssh_whole(string folder)
    {
        const string sshfs = "/usr/bin/sshfs";
        if (!OperatingSystem.IsLinux() || !File.Exists(sshfs) || SshConfig.FindSsh() is not { } ssh) return;
        var known = Path.Combine(_dir, folder, "known_hosts");
        var key = Path.Combine(_dir, folder, "klucz");
        var log = Path.Combine(_dir, "args.txt");
        var dump = Path.Combine(_dir, "ssh.sh");
        File.WriteAllText(dump, $"#!/bin/sh\nfor a in \"$@\"; do printf '%s\\n' \"$a\"; done > '{log}'\nexit 1\n");
        File.SetUnixFileMode(dump, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var c = new RemoteConnection { Protocol = RemoteProtocol.Sftp, Host = "host", User = "u", Auth = RemoteAuth.Key, KeyPath = key };
        Assert.Null(SshfsMount.Validate(c, "/"));
        var args = SshfsMount.Arguments(c, "/", Directory.CreateDirectory(Path.Combine(_dir, "mnt")).FullName, SshfsTrust.Pinned, null, known);
        args[^1] += ",ssh_command=" + dump;

        Output(sshfs, args);

        var options = File.ReadAllLines(log).Where(a => a.StartsWith("-o", StringComparison.Ordinal))
            .Where(a => a.StartsWith("-oUserKnownHostsFile", StringComparison.Ordinal) || a.StartsWith("-oIdentityFile", StringComparison.Ordinal));
        var seen = Output(ssh, new[] { "-F", "/dev/null", "-G" }.Concat(options).Append("host")).Split('\n');
        Assert.Contains("userknownhostsfile " + known, seen);
        // ssh -G nie rozwija „%%” w IdentityFile (robi to przy łączeniu).
        Assert.Contains("identityfile " + key.Replace("%", "%%"), seen);
    }
}
