using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Odzyskane testy udostępniania bez serwera (sharetest - część logiczna, systest): filtr sieci lokalnej, blokada
/// zgadywania hasła, hasła, certyfikat, ustawienia udostępnień, odczyt konfiguracji usług systemu.
/// </summary>
[Collection("SyncState")]
public sealed class RecoveredSharingTests : SyncTestBase
{
    [Theory]
    [InlineData("192.168.1.10", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("169.254.3.4", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("100.64.1.1", false)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd12::1", true)]
    [InlineData("2001:db8::1", false)]
    [InlineData("::ffff:192.168.1.10", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("11.0.0.1", false)]
    [InlineData("192.169.0.1", false)]
    public void Lan_filter(string address, bool local) => Assert.Equal(local, LanFilter.IsLocal(IPAddress.Parse(address)));

    [Fact]
    public void Login_guard_delay_block_and_expiry()
    {
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var now = t0;
        var g = new LoginGuard(() => now);
        var ip = IPAddress.Parse("10.0.0.50");
        var d1 = g.Failed(ip);
        Assert.Equal(TimeSpan.FromSeconds(1), d1.Delay);
        Assert.False(d1.Blocked);
        for (int i = 0; i < 3; i++) g.Failed(ip);
        var d5 = g.Failed(ip);
        Assert.True(d5.Blocked);
        Assert.True(g.IsBlocked(ip));
        Assert.False(g.IsBlocked(IPAddress.Parse("10.0.0.51")));
        Assert.True(g.IsBlocked(IPAddress.Parse("::ffff:10.0.0.50"))); // IPv4 jako IPv6
        now = t0.AddMinutes(16);
        Assert.False(g.IsBlocked(ip));
        var g2 = new LoginGuard(() => now);
        for (int i = 0; i < 4; i++) g2.Failed(ip);
        now = now.AddMinutes(11);
        Assert.False(g2.Failed(ip).Blocked); // stare próby wygasają
    }

    [Fact]
    public void Share_passwords_generate_and_compare()
    {
        var p = SharePasswords.Generate();
        Assert.Equal(16, p.Length);
        Assert.DoesNotContain(p, c => "0O1lI".Contains(c));
        Assert.True(SharePasswords.Matches("abc", "abc"));
        Assert.False(SharePasswords.Matches("abc", "abd"));
        Assert.False(SharePasswords.Matches("abc", null));
    }

    [Fact]
    public void Certificate_is_created_with_password_in_store_and_reloads()
    {
        var store = new MemSecretStore();
        ShareCertificate.Reset(store); // certyfikat w pamięci z innego testu (inny folder ustawień)
        var c1 = ShareCertificate.Get(store);
        Assert.True(c1.HasPrivateKey);
        Assert.True(File.Exists(ShareCertificate.FilePath));
        Assert.NotNull(store.Get(ShareCertificate.SecretTarget));
        var raw = File.ReadAllBytes(ShareCertificate.FilePath);
        Assert.ThrowsAny<Exception>(() => X509CertificateLoader.LoadPkcs12(raw, null)); // PFX wymaga hasła
        Assert.False(SavedPasswords.IsOwnTarget(ShareCertificate.SecretTarget));
        Assert.False(SavedPasswords.IsOwnTarget("explorer3000/share/abc"));
        Assert.True(SavedPasswords.IsOwnTarget("explorer3000/rdp/x"));
        using var again = X509CertificateLoader.LoadPkcs12(raw, store.Get(ShareCertificate.SecretTarget));
        Assert.Equal(ShareCertificate.Fingerprint(c1), ShareCertificate.Fingerprint(again));
    }

    [Fact]
    public void Shared_folders_normalized_and_computed_fields_not_serialized()
    {
        var root = Dir("udostępniony");
        var conf = new AppConfig { SharedFolders = new() { new SharedFolder { Path = root, Id = "", Port = 99999 }, null!, new SharedFolder { Path = " " } } };
        conf.Normalize();
        var s = Assert.Single(conf.SharedFolders);
        Assert.Equal(12, s.Id.Length);
        Assert.Equal(0, s.Port);
        Assert.Equal(2121, s.EffectivePort);
        var json = JsonSerializer.Serialize(s);
        Assert.DoesNotContain("SecretTarget", json);
        Assert.DoesNotContain("Writable", json);
        Assert.DoesNotContain("EffectivePort", json);
        Assert.False(new SharedFolder { Name = "Gość", Path = root, Login = ShareLogin.Guest, ReadOnly = false }.Writable); // gość nigdy nie zapisuje
    }

    [Fact]
    public void Drop_box_rules_and_validation()
    {
        var dir = Dir("skrzynka");
        Assert.Contains("tylko wysyłanie", ShareEdit.AccessText(new SharedFolder { Protocol = ShareProtocol.Https, User = "jan", UploadOnly = true, ReadOnly = true }));
        Assert.NotNull(ShareEdit.Validate(new SharedFolder { Name = "x", Path = dir, Protocol = ShareProtocol.Ftps, User = "jan", UploadOnly = true, ReadOnly = true }, []));
        Assert.Null(ShareEdit.Validate(new SharedFolder { Name = "x", Path = dir, Protocol = ShareProtocol.Https, User = "jan", UploadOnly = true, ReadOnly = true, Port = 18001 }, []));
        var ftps = new SharedFolder { Protocol = ShareProtocol.Ftps, UploadOnly = true, ReadOnly = true };
        Assert.False(ftps.Writable);
        Assert.False(ftps.DropBox);
    }

    [Fact]
    public void Qr_code_is_png()
    {
        var qr = ShareQr.Png("https://10.0.0.23:8443/?k=" + SharePasswords.Generate(20));
        Assert.True(qr.Length > 100);
        Assert.Equal("PNG", System.Text.Encoding.ASCII.GetString(qr, 1, 3));
    }

    // ---------------------------------------------------------------- systest: usługi systemu

    [Fact]
    public void Vsftpd_and_proftpd_configs()
    {
        var v = SystemServices.Vsftpd("""
            listen=YES
            listen_port=2122
            anonymous_enable=NO
            local_enable=YES
            write_enable=YES
            pasv_min_port=40000
            pasv_max_port=40100
            ssl_enable=YES
            force_local_logins_ssl=NO
            force_local_data_ssl=NO
            """);
        Assert.Equal(2122, v.Port);
        Assert.Equal("40000:40100", v.ExtraPorts);
        Assert.Null(v.Path);
        Assert.NotNull(v.PathNote);
        Assert.Contains("nieobowiązkowe", Assert.Single(v.Warnings));
        Assert.False(v.ReadOnly);
        Assert.Equal("2122,40000:40100", SystemServices.Ports(v));
        var v0 = SystemServices.Vsftpd("# pusty\n"); // domyślne: anonimowy, bez TLS
        Assert.Equal(21, v0.Port);
        Assert.Equal(2, v0.Warnings.Count);
        Assert.Equal("/srv/ftp", v0.Path);
        var v1 = SystemServices.Vsftpd("anonymous_enable=NO\nlocal_enable=YES\nssl_enable=YES\nlocal_root=/srv/pliki\n");
        Assert.Empty(v1.Warnings);
        Assert.Equal("/srv/pliki", v1.Path);

        var p = SystemServices.Proftpd("Port 2021\nDefaultRoot ~\nPassivePorts 49152 65534\n<IfModule mod_tls.c>\nInclude /etc/proftpd/tls.conf\n</IfModule>\n", "TLSEngine on\nTLSRequired off\n");
        Assert.Equal(2021, p.Port);
        Assert.NotNull(p.PathNote);
        Assert.Equal("49152:65534", p.ExtraPorts);
        Assert.Contains("nieobowiązkowe", Assert.Single(p.Warnings));
    }

    [Fact]
    public void Sshd_config_first_value_wins()
    {
        var s = SystemServices.Sshd(new[] { "PasswordAuthentication no", "# Port 22", "Port 2200", "Port 22", "PasswordAuthentication yes", "PermitRootLogin yes" });
        Assert.Equal(2200, s.Port);
        Assert.Contains("tylko kluczem", s.Info[0]);
        Assert.Empty(s.Warnings);
        var s2 = SystemServices.Sshd(new[] { "PermitRootLogin yes" });
        Assert.Equal(22, s2.Port);
        Assert.Single(s2.Warnings);
    }

    [Fact]
    public void Samba_usershares_and_nfs_exports()
    {
        var conf = SystemServices.SmbConf("""
            [global]
               workgroup = WORKGROUP
               usershare max shares = 100
            [homes]
               comment = Home Directories
               browseable = no
               read only = yes
            [printers]
               printable = yes
            [print$]
               path = /var/lib/samba/printers
            [Muzyka]
               path = /srv/muzyka
               writable = yes
               guest ok = yes
            ; komentarz
            [Stare]
               path = /srv/stare
               available = no
            """, true);
        Assert.Equal(2, conf.Count);
        Assert.Equal("homes", conf[0].Name);
        Assert.Null(conf[0].Path);
        Assert.True(conf[0].ReadOnly);
        Assert.Equal("/srv/muzyka", conf[1].Path);
        Assert.False(conf[1].ReadOnly);
        Assert.True(conf[1].Guest);
        Assert.Single(conf[1].Warnings);
        Assert.False(conf[1].Adoptable);

        var us = SystemServices.Usershares("""
            [nemo share]
            path=/home/u/Publiczny
            comment=
            usershare_acl=Everyone:R,
            guest_ok=y

            [SHARE]
            path=/home/u/SHARE
            comment=Explorer3000 0c634f9a1cac
            usershare_acl=Everyone:F,
            guest_ok=n

            [rw]
            path=/home/u/rw
            comment=coś
            usershare_acl=S-1-1-0:F,
            guest_ok=n
            """, true);
        Assert.Equal(2, us.Count); // bez udziałów programu
        Assert.Equal("nemo share", us[0].Name);
        Assert.True(us[0].ReadOnly && us[0].Guest && us[0].Adoptable);
        Assert.False(us[1].ReadOnly);
        Assert.False(us[1].Guest);

        var ex = SystemServices.Exports("""
            # /etc/exports
            /srv/nfs   10.0.0.0/24(rw,sync,no_subtree_check)
            "/srv/z spacją" *(ro,no_root_squash)
            /srv/dlugi 10.0.0.1(ro) \
               10.0.0.2(rw)
            """, false);
        Assert.Equal(3, ex.Count);
        Assert.False(ex[0].ReadOnly);
        Assert.Empty(ex[0].Warnings);
        Assert.Equal("nfs", ex[0].Name);
        Assert.Equal("/srv/z spacją", ex[1].Path);
        Assert.Equal(2, ex[1].Warnings.Count);
        Assert.True(ex[1].ReadOnly);
        Assert.False(ex[2].ReadOnly); // linia kontynuowana
    }

    [Fact]
    public void Windows_shares_addresses_and_firewall_commands()
    {
        var w = SystemServices.WindowsShare("Projekty", @"C:\Projekty", new[] { @"PC\domin|Read|Allow", "Everyone|Full|Deny" });
        Assert.True(w.ReadOnly && w.Adoptable);
        Assert.Contains("domin", w.Info[0]);
        var w2 = SystemServices.WindowsShare("Wsp", @"C:\W", new[] { "Everyone|Change|Allow" });
        Assert.False(w2.ReadOnly);
        Assert.Contains("Wszyscy", w2.Info[0]);

        var lan = new[] { new LanAddress(IPAddress.Parse("192.168.1.10"), "eth0", true) };
        var v = SystemServices.Vsftpd("listen_port=2122\npasv_min_port=40000\npasv_max_port=40100\n");
        Assert.Equal("ftp://192.168.1.10:2122", SystemServices.Addresses(v, lan)[0]);
        Assert.Equal("sftp://192.168.1.10", SystemServices.Addresses(SystemServices.Sshd(new[] { "PermitRootLogin yes" }), lan)[0]);
        Assert.Equal("192.168.1.10:/srv/nfs", SystemServices.Addresses(SystemServices.Exports("/srv/nfs 10.0.0.0/24(rw)\n", false)[0], lan)[0]);
        Assert.Contains(OperatingSystem.IsWindows() ? @"\\192.168.1.10\Projekty" : "smb://192.168.1.10/Projekty", SystemServices.Addresses(w, lan));
        var fw = SystemServices.FirewallCommand(v, lan);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("localport=2122,40000-40100", fw);
            Assert.Contains("remoteip=localsubnet", fw);
        }
        else Assert.Equal("sudo ufw allow proto tcp from 192.168.0.0/16 to any port 2122,40000:40100", fw); // Linux: ufw zamiast netsh
        Assert.Equal("sudo ufw allow proto tcp from 192.168.0.0/16 to any port 2122,40000:40100", ShareEdit.UfwCommand("2122,40000:40100", lan));
    }
}
