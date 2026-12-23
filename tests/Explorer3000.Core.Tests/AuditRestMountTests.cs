using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Rewizja „reszta”: montowania (sshfs, rclone, dysk WebDAV).</summary>
public sealed class AuditRestMountTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-rest-mnt-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Second_host_with_the_same_name_gets_its_own_mount_point()
    {
        var admin = new RemoteConnection { Name = "NAS", Host = "nas.lan", User = "admin", Port = 22 };
        var jan = new RemoteConnection { Name = "NAS", Host = "nas.lan", User = "jan", Port = 22 };
        var adminSource = SshfsMount.Source(admin, "", SshfsTrust.Pinned, null);
        var janSource = SshfsMount.Source(jan, "", SshfsTrust.Pinned, null);
        var taken = SshfsMount.MountPoint(_root, admin);
        var mounts = new[] { new MountLine(adminSource, taken, "fuse.sshfs", "rw") };

        // Ten sam dysk: ten sam folder („już podłączony, wejdź”).
        Assert.Equal(taken, SshfsMount.MountPointFor(_root, admin, adminSource, mounts));
        // Inne konto pod tą samą nazwą: nie wolno otworzyć ani odłączyć dysku admina.
        Assert.Equal(taken + " (2)", SshfsMount.MountPointFor(_root, jan, janSource, mounts));
        Assert.Equal(taken, SshfsMount.MountPointFor(_root, jan, janSource, Array.Empty<MountLine>()));
        Assert.Equal(SshfsMount.Arguments(jan, "", taken, SshfsTrust.Pinned, null, "/x")[0], janSource);
    }

    [Fact]
    public void Pending_upload_with_large_metadata_is_counted()
    {
        // Plik zapisywany w wielu miejscach ma w metadanych długą listę zakresów.
        var ranges = string.Join(",", Enumerable.Range(0, 5000).Select(i => $"{{\"Pos\":{i * 8192},\"Size\":4096}}"));
        File.WriteAllText(Path.Combine(_root, "baza.db"), $"{{\"Size\":40960000,\"Rs\":[{ranges}],\"Dirty\":true}}");

        Assert.Equal(1, Rclone.PendingUploads(_root));
    }

    static X509Certificate2 Certificate(bool authority)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=serwer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(authority, false, 0, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    [Fact]
    public void Certificate_that_can_sign_other_certificates_is_recognised()
    {
        using var authority = Certificate(true);
        using var leaf = Certificate(false);
        Assert.True(WebDavDrive.CanSignCertificates(authority));
        Assert.False(WebDavDrive.CanSignCertificates(leaf));
    }

    [Fact]
    public void Mount_table_decodes_every_escaped_character()
    {
        // Jądro koduje w źródle też „#” (\043): bez tego dysk „a#b” nie był rozpoznawany jako już podłączony.
        var line = MountTable.Parse(new[] { @"jan@serwer:/srv/a\043b\040c\134040 /home/jan/Serwery/nas fuse.sshfs rw 0 0" }).Single();
        Assert.Equal(@"jan@serwer:/srv/a#b c\040", line.Source);
    }
}
