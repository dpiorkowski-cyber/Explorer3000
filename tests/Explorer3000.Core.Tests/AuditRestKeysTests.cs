using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Rewizja „reszta”: klucze SSH i polecenia dla serwera. <see cref="SshKeys.Folder"/> jest statyczny -
/// kolekcja bez równoległości.
/// </summary>
[Collection("HostLaunchers")]
public sealed class AuditRestKeysTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-rest-keys-").FullName;
    readonly string _oldFolder = SshKeys.Folder;

    public AuditRestKeysTests() => SshKeys.Folder = Path.Combine(_root, "ssh");

    public void Dispose()
    {
        SshKeys.Folder = _oldFolder;
        try { Directory.Delete(_root, true); } catch { }
    }

    static (int Code, string Out) Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o + err.Result);
    }

    /// <summary>Klucz RSA w starym formacie PEM (bez klucza publicznego w pliku) w osobnym folderze.</summary>
    string PemKey(string folder, string name, bool keepPub, string passphrase = "")
    {
        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        Assert.Equal(0, Run(SshKeys.FindSshKeygen()!, "-q", "-t", "rsa", "-b", "2048", "-m", "PEM", "-f", path, "-N", passphrase, "-C", folder).Code);
        if (!keepPub) File.Delete(path + ".pub");
        return path;
    }

    static byte[] BlobOf(string pubFile) => SshKeys.ParsePublicLine(File.ReadAllLines(pubFile)[0])!.Blob;

    /// <summary>Z hasłem: klucza publicznego nie da się odczytać z pliku, a .pub przy celu jest od poprzedniego klucza.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("hasło klucza")]
    public void Replacing_a_key_does_not_leave_the_old_public_key(string passphrase)
    {
        if (SshKeys.FindSshKeygen() == null) return;
        var first = PemKey("pierwszy", "id_x", keepPub: true);
        var oldBlob = BlobOf(first + ".pub");
        var target = SshKeys.Import(first, "id_x", overwrite: false);

        // Nowy klucz pod tą samą nazwą, bez pliku .pub obok („Zastąp”).
        var second = PemKey("drugi", "id_x", keepPub: false, passphrase);
        SshKeys.Import(second, "id_x", overwrite: true);

        // „Zainstaluj na serwerach” nie może wgrać klucza publicznego poprzedniego klucza.
        Assert.False(File.Exists(target + ".pub") && BlobOf(target + ".pub").AsSpan().SequenceEqual(oldBlob));
        if (passphrase.Length == 0) Assert.NotEqual(oldBlob, SshKeys.ReadPublicKey(target).Blob);
    }

    [Fact]
    public void Importing_the_same_key_again_keeps_the_public_file()
    {
        if (SshKeys.FindSshKeygen() == null) return;
        var first = PemKey("pierwszy", "id_x", keepPub: true);
        var target = SshKeys.Import(first, "id_x", overwrite: false);
        var blob = BlobOf(target + ".pub");

        File.Delete(first + ".pub");
        SshKeys.Import(first, "id_x", overwrite: true);

        Assert.Equal(blob, BlobOf(target + ".pub"));
    }

    [Fact]
    public void Orphan_public_file_of_another_key_is_not_taken_over()
    {
        if (SshKeys.FindSshKeygen() == null) return;
        // Sam plik .pub bez klucza prywatnego (np. klucz z agenta 1Password, wskazany w ssh_config).
        var other = PemKey("inny", "id_y", keepPub: true);
        Directory.CreateDirectory(SshKeys.Folder);
        var target = Path.Combine(SshKeys.Folder, "id_x");
        File.Copy(other + ".pub", target + ".pub");
        var source = PemKey("nowy", "id_x", keepPub: false);

        Assert.NotNull(SshKeys.Conflict(source, "id_x"));
        Assert.Throws<IOException>(() => SshKeys.Import(source, "id_x", overwrite: false));
        Assert.False(File.Exists(target));
        Assert.Equal(BlobOf(other + ".pub"), BlobOf(target + ".pub"));
    }

    [Fact]
    public void Public_line_from_a_comment_with_a_newline_stays_one_line()
    {
        var key = new SshKeys.PublicKey("ssh-ed25519", new byte[] { 0, 0, 0, 1, 1 }, "jan\nssh-rsa AAAAcudzy obcy");
        Assert.DoesNotContain('\n', key.Line);
        Assert.DoesNotContain('\r', key.Line);
    }

    [Theory]
    [InlineData("/srv/www")]
    [InlineData("/home/jan/it's")]
    [InlineData("/tmp/x\\' ; echo WSTRZYKNIETE ; '")]
    [InlineData("/tmp/a\\\\b\\")]
    [InlineData("/tmp/$(echo WSTRZYKNIETE) `id` \"q\"\nnowa linia")]
    public void Shell_quoting_is_literal_in_sh_and_fish(string value)
    {
        if (OperatingSystem.IsWindows()) return;
        var quoted = SshCommand.ShellQuote(value);
        foreach (var shell in new[] { "/bin/sh", "/usr/bin/fish" })
        {
            if (!File.Exists(shell)) continue;
            var args = shell.EndsWith("fish") ? new[] { "--no-config", "-c", "printf %s " + quoted } : new[] { "-c", "printf %s " + quoted };
            Assert.Equal(value, Run(shell, args).Out);
        }
    }

    [Fact]
    public void Listing_keys_skips_a_fifo()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(SshKeys.Folder);
        var fifo = Path.Combine(SshKeys.Folder, "potok");
        Assert.Equal(0, Run("mkfifo", fifo).Code);

        var task = Task.Run(() => (SshKeys.List().Count, SshKeys.CheckPrivateKeyFile(fifo)));
        if (!task.Wait(TimeSpan.FromSeconds(10)))
        {
            try { using var w = new FileStream(fifo, FileMode.Open, FileAccess.ReadWrite); Thread.Sleep(200); } catch { }
            Assert.Fail("lista kluczy zawisła na potoku");
        }
        Assert.Equal(0, task.Result.Count);
        Assert.NotNull(task.Result.Item2);
    }

    [Fact]
    public void Import_over_a_fifo_does_not_hang()
    {
        if (OperatingSystem.IsWindows() || SshKeys.FindSshKeygen() == null) return;
        var source = PemKey("obcy", "klucz", keepPub: true);
        Directory.CreateDirectory(SshKeys.Folder);
        var target = Path.Combine(SshKeys.Folder, "klucz");
        Assert.Equal(0, Run("mkfifo", target).Code);

        var task = Task.Run(() => SshKeys.Import(source, "klucz", overwrite: true));
        if (!task.Wait(TimeSpan.FromSeconds(10)))
        {
            try { using var w = new FileStream(target, FileMode.Open, FileAccess.ReadWrite); Thread.Sleep(200); } catch { }
            Assert.Fail("import klucza zawisł na potoku");
        }
        Assert.Equal(File.ReadAllText(source), File.ReadAllText(task.Result));
    }

    [Fact]
    public void Host_name_cannot_become_an_option_of_the_launched_program()
    {
        var host = new HostEntry { Name = " --fullscreen", Address = "10.0.0.1" };
        var method = new HostMethod { Kind = HostMethodKind.Vnc };
        host.Methods.Add(method);
        var target = HostCommand.Target(host, method);
        Assert.False(target.Name.StartsWith('-'));
    }

    [Fact]
    public void Path_with_a_control_character_is_not_typed_into_another_window()
    {
        Assert.True(Explorer3000.Services.Portal.X11Keys.CanType("/home/jan/Zdjęcia 2026"));
        Assert.False(Explorer3000.Services.Portal.X11Keys.CanType("/tmp/a\nb"));
        Assert.False(Explorer3000.Services.Portal.X11Keys.CanType("/tmp/a\tb"));
    }
}
