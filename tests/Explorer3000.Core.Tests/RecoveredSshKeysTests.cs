using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Odzyskane testy kluczy SSH (a3f-keys, tryb „keys”): generowanie, lista, klucz publiczny bez .pub, PEM z hasłem,
/// import, authorized_keys. Zamiast ACL Windows - uprawnienia 600. Tryby „server”/„transfer” (serwer SSH w WSL) pominięte.
/// <see cref="SshKeys.Folder"/> jest statyczny - kolekcja bez równoległości.
/// </summary>
[Collection("HostLaunchers")]
public sealed class RecoveredSshKeysTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-keys-").FullName;
    readonly string _oldFolder = SshKeys.Folder;

    public void Dispose()
    {
        SshKeys.Folder = _oldFolder;
        try { Directory.Delete(_root, true); } catch { }
    }

    static string Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return o.Trim();
    }

    [Fact]
    public async Task Generate_list_read_public_key_import_and_authorized_keys()
    {
        var keygen = SshKeys.FindSshKeygen();
        if (keygen == null) return; // bez ssh-keygen w systemie nie ma czego sprawdzać
        var dir = Path.Combine(_root, "sshdir");
        SshKeys.Folder = dir;

        // 1. Generowanie z hasłem (znaki specjalne i polskie litery) i bez.
        const string pass = "ab&c!12%3\"x zażółć ^|<>";
        var k1 = await SshKeys.GenerateAsync("id_test", "komentarz test", pass);
        var k2 = await SshKeys.GenerateAsync(SshKeys.FreeName("id_test"), "bez hasla", null);
        Assert.Equal("id_test_2", Path.GetFileName(k2));
        Assert.True(Remote.KeyNeedsPassphrase(k1));
        Assert.False(Remote.KeyNeedsPassphrase(k2));
        Assert.StartsWith("ssh-ed25519 ", Run(keygen, "-y", "-f", k1, "-P", pass));
        Assert.False(Run(keygen, "-y", "-f", k1, "-P", "zle").StartsWith("ssh-ed25519"));
        _ = new Renci.SshNet.PrivateKeyFile(k1, pass); // SSH.NET otwiera klucz z hasłem w UTF-8
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(k1));

        var list = SshKeys.List();
        Assert.Equal(2, list.Count);
        Assert.Contains(list[0].Fingerprint, Run(keygen, "-lf", k1));
        Assert.Equal("ED25519", list[0].Type);
        Assert.Equal("komentarz test", list[0].Comment);

        // 2. Klucz publiczny bez pliku .pub (format OpenSSH: bez hasła).
        var pubText = File.ReadAllText(k1 + ".pub").Trim();
        File.Delete(k1 + ".pub");
        Assert.False(SshKeys.PublicKeyNeedsPassphrase(k1));
        var pk = SshKeys.ReadPublicKey(k1);
        Assert.StartsWith(pk.Type + " " + Convert.ToBase64String(pk.Blob), pubText);
        Assert.Equal("komentarz test", SshKeys.ReadPublicKey(k1, pass).Comment);
        var d1 = SshKeys.Describe(k1)!;
        Assert.Equal(list[0].Fingerprint, d1.Fingerprint);
        Assert.False(d1.HasPublicFile);

        // 3. PEM RSA z hasłem, bez .pub.
        var pemDir = Path.Combine(_root, "src");
        Directory.CreateDirectory(pemDir);
        var pem = Path.Combine(pemDir, "rsa_pem");
        Run(keygen, "-q", "-t", "rsa", "-b", "2048", "-m", "PEM", "-f", pem, "-N", "pemhaslo", "-C", "pemkey");
        var pemPub = File.ReadAllText(pem + ".pub").Trim();
        File.Delete(pem + ".pub");
        Assert.True(SshKeys.PublicKeyNeedsPassphrase(pem));
        Assert.Throws<SshKeyPassphraseRequiredException>(() => SshKeys.ReadPublicKey(pem));
        Assert.ThrowsAny<InvalidOperationException>(() => SshKeys.ReadPublicKey(pem, "zle"));
        var pemKey = SshKeys.ReadPublicKey(pem, "pemhaslo");
        Assert.StartsWith(pemKey.Type + " " + Convert.ToBase64String(pemKey.Blob), pemPub);

        // 4. Import: PEM do folderu, uprawnienia, brak nadpisania, PuTTY i klucz publiczny odrzucone.
        var imported = SshKeys.Import(pem, "rsa_pem", overwrite: false);
        Assert.True(File.Exists(imported));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(imported));
        Assert.StartsWith("ssh-rsa ", Run(keygen, "-y", "-f", imported, "-P", "pemhaslo")); // ssh-keygen przyjmuje uprawnienia
        Assert.Throws<IOException>(() => SshKeys.Import(pem, "rsa_pem", overwrite: false));
        SshKeys.Import(pem, "rsa_pem", overwrite: true);
        var ppk = Path.Combine(pemDir, "klucz.ppk");
        File.WriteAllText(ppk, "PuTTY-User-Key-File-3: ssh-ed25519\nEncryption: none\n");
        Assert.Contains("PuTTY", SshKeys.CheckPrivateKeyFile(ppk));
        var pubOnly = Path.Combine(pemDir, "tylko.pub");
        File.WriteAllText(pubOnly, pemPub + "\n");
        Assert.Contains("publiczny", SshKeys.CheckPrivateKeyFile(pubOnly));
        Assert.False(SshKeys.IsValidName("a/b"));
        Assert.False(SshKeys.IsValidName("x.pub"));
        Assert.False(SshKeys.IsValidName("config"));
        Assert.True(SshKeys.IsValidName("id_x"));
        await Assert.ThrowsAsync<IOException>(() => SshKeys.GenerateAsync("id_test", "x", null)); // nie nadpisuje

        // 5. authorized_keys: opcje, komentarze, duplikaty.
        var ak = "# komentarz\nfrom=\"10.0.0.1,host b\",no-pty " + pk.Type + " " + Convert.ToBase64String(pk.Blob) + " inny komentarz\n";
        Assert.True(SshKeys.ContainsKey(ak, pk));
        Assert.False(SshKeys.ContainsKey(ak, pemKey));
        Assert.Equal("RSA 2048", SshKeys.TypeOf(pemKey.Blob));
    }
}
