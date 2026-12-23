using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Decyzja 13: „Zastąp” przy imporcie klucza zostawia poprzedni jako „.przed-importem”. Klucze powstają w folderze
/// tymczasowym; <see cref="SshKeys.Folder"/> jest statyczny - kolekcja bez równoległości.
/// </summary>
[Collection("HostLaunchers")]
public sealed class KeyImportBackupTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("e3k-key-backup-").FullName;
    readonly string _oldFolder = SshKeys.Folder;
    readonly string _ssh;

    public KeyImportBackupTests() => SshKeys.Folder = _ssh = Path.Combine(_root, "ssh");

    public void Dispose()
    {
        SshKeys.Folder = _oldFolder;
        try { Directory.Delete(_root, true); } catch { }
    }

    /// <summary>Nowy klucz ed25519 w osobnym folderze (poza „~/.ssh” testu) albo null bez ssh-keygen.</summary>
    string? NewKey(string folder, string name = "id_x")
    {
        if (SshKeys.FindSshKeygen() is not { } keygen) return null;
        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        var psi = new ProcessStartInfo(keygen) { UseShellExecute = false, RedirectStandardInput = true };
        foreach (var a in new[] { "-q", "-t", "ed25519", "-f", path, "-N", "", "-C", folder }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    string In(string name) => Path.Combine(_ssh, name);
    string[] Files() => Directory.GetFiles(_ssh).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();

    static void Same(string expected, string actual) => Assert.Equal(File.ReadAllText(expected), File.ReadAllText(actual));

    static void OwnerOnly(string path)
    {
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }

    [Fact]
    public void Replaced_key_stays_as_a_backup_that_is_not_a_key_of_the_program()
    {
        if (NewKey("pierwszy") is not { } first || NewKey("drugi") is not { } second) return;
        SshKeys.Import(first, "id_x", overwrite: false, out var none);
        Assert.Null(none);
        // prawa sprzed importu (np. po rozpakowaniu) nie przechodzą na kopię
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(In("id_x"), (UnixFileMode)420); // 644

        SshKeys.Import(second, "id_x", overwrite: true, out var previous);

        Assert.Equal(In("id_x.przed-importem"), previous);
        Assert.Equal(["id_x", "id_x.przed-importem", "id_x.pub", "id_x.pub.przed-importem"], Files());
        Same(first, In("id_x.przed-importem"));
        Same(first + ".pub", In("id_x.pub.przed-importem"));
        Same(second, In("id_x"));
        Same(second + ".pub", In("id_x.pub"));
        OwnerOnly(In("id_x.przed-importem"));
        var listed = Assert.Single(SshKeys.List());
        Assert.Equal("id_x", listed.Name);
        Assert.True(SshKeys.IsBackup("id_x.przed-importem"));
        Assert.True(SshKeys.IsBackup("id_x.pub.przed-importem"));
        Assert.False(SshKeys.IsValidName("id_x.przed-importem"));
        Assert.True(SshKeys.IsValidName("przed-importem"));
    }

    [Fact]
    public void Earlier_backup_is_never_overwritten()
    {
        if (NewKey("pierwszy") is not { } first || NewKey("drugi") is not { } second || NewKey("trzeci") is not { } third) return;
        SshKeys.Import(first, "id_x", overwrite: false);
        SshKeys.Import(second, "id_x", overwrite: true);
        SshKeys.Import(third, "id_x", overwrite: true, out var previous);

        Assert.NotEqual(In("id_x.przed-importem"), previous);
        Assert.Matches(@"id_x\.przed-importem-\d{4}-\d{2}-\d{2}_\d{6}$", previous);
        Same(first, In("id_x.przed-importem"));
        Same(second, previous!);
        var date = previous![previous.IndexOf(".przed-importem", StringComparison.Ordinal)..];
        Same(second + ".pub", In("id_x.pub" + date)); // para pod tą samą datą
        Same(first + ".pub", In("id_x.pub.przed-importem"));
        Assert.Single(SshKeys.List());

        // ten sam klucz jeszcze raz niczego nie zmienia, więc niczego nie odkłada
        var files = Files();
        SshKeys.Import(third, "id_x", overwrite: true, out var again);
        Assert.Null(again);
        Assert.Equal(files, Files());
    }

    [Fact]
    public void Same_files_are_not_copied_twice()
    {
        if (NewKey("pierwszy") is not { } first || NewKey("drugi") is not { } second) return;
        SshKeys.Import(first, "id_x", overwrite: false);
        SshKeys.Import(second, "id_x", overwrite: true);
        SshKeys.Import(first, "id_x", overwrite: true);  // odkłada drugi (z datą)
        var files = Files();
        SshKeys.Import(second, "id_x", overwrite: true, out var previous); // pierwszy już leży w „.przed-importem”

        Assert.Equal(In("id_x.przed-importem"), previous);
        Assert.Equal(files, Files());
    }

    /// <summary>Kopię można zaimportować z powrotem: proponowana nazwa bez przyrostka, .pub z pary.</summary>
    [Fact]
    public void Backup_can_be_imported_back()
    {
        if (NewKey("pierwszy") is not { } first || NewKey("drugi") is not { } second) return;
        SshKeys.Import(first, "id_x", overwrite: false);
        SshKeys.Import(second, "id_x", overwrite: true);
        var backup = In("id_x.przed-importem");
        Assert.Equal("id_x", SshKeys.ImportName(backup));
        Assert.Equal(In("id_x"), SshKeys.Conflict(backup, "id_x"));

        SshKeys.Import(backup, SshKeys.ImportName(backup), overwrite: true, out var previous);

        Same(first, In("id_x"));
        Same(first + ".pub", In("id_x.pub"));
        Same(first, backup); // źródło zostaje
        Same(second, previous!);
        Assert.NotEqual(backup, previous);
    }

    /// <summary>Sam .pub innego klucza (np. klucz z agenta): „Zastąp” też go nie gubi.</summary>
    [Fact]
    public void Lone_public_key_of_another_key_is_kept()
    {
        if (NewKey("pierwszy") is not { } first || NewKey("drugi") is not { } second) return;
        Directory.CreateDirectory(_ssh);
        File.Copy(first + ".pub", In("id_x.pub"));
        Assert.Equal(In("id_x.pub"), SshKeys.Conflict(second, "id_x"));

        SshKeys.Import(second, "id_x", overwrite: true, out var previous);

        Assert.Equal(In("id_x.pub.przed-importem"), previous);
        Same(first + ".pub", previous!);
        Same(second + ".pub", In("id_x.pub"));
    }

    [Fact]
    public void Nothing_to_replace_leaves_no_backup()
    {
        if (NewKey("pierwszy") is not { } first) return;
        SshKeys.Import(first, "id_x", overwrite: true, out var previous);
        Assert.Null(previous);
        // import pliku, który już leży w folderze, pod jego nazwą
        SshKeys.Import(In("id_x"), "id_x", overwrite: true, out previous);
        Assert.Null(previous);
        Assert.Equal(["id_x", "id_x.pub"], Files());
    }

    [Fact]
    public void Failed_backup_stops_the_import()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
        if (NewKey("pierwszy") is not { } first || NewKey("drugi") is not { } second) return;
        SshKeys.Import(first, "id_x", overwrite: false);
        File.SetUnixFileMode(_ssh, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.ThrowsAny<Exception>(() => SshKeys.Import(second, "id_x", overwrite: true));
        }
        finally
        {
            File.SetUnixFileMode(_ssh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Same(first, In("id_x"));
        Same(first + ".pub", In("id_x.pub"));
    }

    /// <summary>Import hostów z „Nadpisz istniejące pliki kluczy” - ta sama zasada.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Hosts_import_keeps_the_overwritten_key(bool publicKeyInBundle)
    {
        if (NewKey("pierwszy") is not { } first || NewKey("drugi") is not { } second) return;
        SshKeys.Import(first, "id_x", overwrite: false);
        var content = new HostsBundleContent();
        content.Keys.Add(new BundleKey("id_x", File.ReadAllText(second), publicKeyInBundle ? File.ReadAllText(second + ".pub") : null));

        var kept = new List<string>();
        HostsBundle.RestoreKeys(content, _ssh, _ => true, kept: kept);

        Assert.Equal([In("id_x.przed-importem")], kept);
        Same(first, In("id_x.przed-importem"));
        Same(first + ".pub", In("id_x.pub.przed-importem"));
        OwnerOnly(In("id_x.przed-importem"));
        Same(second, In("id_x"));
        // bez .pub w paczce stary klucz publiczny nie zostaje przy nowym prywatnym
        Assert.Equal(publicKeyInBundle, File.Exists(In("id_x.pub")));
        if (publicKeyInBundle) Same(second + ".pub", In("id_x.pub"));
    }
}
