using System.Diagnostics;
using System.Text;
using Explorer3000.Services.Sync;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Skrypty serwera dla klucza kopii (na tymczasowym HOME) i odmowy pomocnika w trybie klucza. Bez Podmana i sshd.
/// </summary>
public sealed class AppKeySetupTests : IDisposable
{
    readonly string _home = Directory.CreateTempSubdirectory("e3k-klucz").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_home, true); } catch { }
    }

    static bool Available => OperatingSystem.IsLinux() && File.Exists("/bin/bash");

    static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    (int Code, string Out, string Err) Bash(string script, IEnumerable<string> args, string? original = null)
    {
        var psi = new ProcessStartInfo("/bin/bash") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-s", "--" }.Concat(args)) psi.ArgumentList.Add(a);
        psi.Environment["HOME"] = _home;
        if (original != null) psi.Environment["SSH_ORIGINAL_COMMAND"] = original;
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        try
        {
            p.StandardInput.Write(script);
            p.StandardInput.Close();
        }
        catch (IOException) { } // skrypt odmówił, zanim przyszła reszta: wynik jest w kodzie i na stderr
        p.WaitForExit();
        return (p.ExitCode, o.Result, e.Result);
    }

    const string Key = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIGVxYW1wbGUtcHJ6eWtsYWRvd3kta2x1Y3otZTNrMDAw e3k-kopie";

    string Keys => Path.Combine(_home, ".ssh", "authorized_keys");
    string Allowed => Path.Combine(_home, ".config", "e3k-kopie", "dozwolone");
    string Helper => Path.Combine(_home, ".local", "lib", "explorer3000", "pomocnik-kopii.sh");

    [Fact]
    public void Install_adds_one_restricted_line_and_remove_takes_back_only_ours()
    {
        if (!Available) return;
        Directory.CreateDirectory(Path.Combine(_home, ".ssh"));
        File.WriteAllText(Keys, "ssh-ed25519 AAAAOBCY jan@laptop"); // bez końca wiersza
        for (int i = 0; i < 2; i++) // druga instalacja niczego nie dubluje
        {
            var r = Bash(AppKeySetup.InstallScript(), new[] { B64("sklep"), B64(Key) });
            Assert.True(r.Code == 0, r.Err);
        }
        var lines = File.ReadAllLines(Keys);
        Assert.Equal(2, lines.Length);
        Assert.Equal("ssh-ed25519 AAAAOBCY jan@laptop", lines[0]);
        Assert.Equal($"restrict,command=\"'{Helper}' --klucz\" {Key}", lines[1]);
        Assert.Equal(new[] { "sklep" }, File.ReadAllLines(Allowed));
        Assert.Equal(AppHost.Script().TrimEnd('\n'), File.ReadAllText(Helper).TrimEnd('\n'));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Helper));

        var removed = Bash(AppKeySetup.RemoveScript(), new[] { B64("sklep"), B64(Key) });
        Assert.True(removed.Code == 0, removed.Err);
        Assert.Equal(new[] { "ssh-ed25519 AAAAOBCY jan@laptop" }, File.ReadAllLines(Keys));
        Assert.False(File.Exists(Helper));
        Assert.False(File.Exists(Allowed));
    }

    [Fact]
    public void Remove_keeps_the_link_and_mode_and_changes_nothing_when_grep_fails()
    {
        if (!Available) return;
        var real = Path.Combine(_home, "konfiguracja", "klucze");
        Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        Directory.CreateDirectory(Path.Combine(_home, ".ssh"));
        File.WriteAllText(real, "ssh-ed25519 AAAAOBCY jan@laptop\n");
        File.CreateSymbolicLink(Keys, real);
        Assert.Equal(0, Bash(AppKeySetup.InstallScript(), new[] { B64("sklep"), B64(Key) }).Code);
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(real, mode);
        var before = File.ReadAllText(real);

        // grep -v pada w połowie (pełny dysk): plik zostaje, jaki był.
        var bin = Path.Combine(_home, "zly");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "grep"), "#!/bin/bash\n[[ $1 == -vF ]] && { echo polowa; exit 2; }\nexec /usr/bin/grep \"$@\"\n");
        File.SetUnixFileMode(Path.Combine(bin, "grep"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var failed = Bash("PATH='" + bin + "':$PATH\n" + AppKeySetup.RemoveScript(), new[] { B64("sklep"), B64(Key) });
        Assert.Equal(65, failed.Code);
        Assert.Equal(before, File.ReadAllText(real));
        Assert.True(File.Exists(Helper));
        Assert.False(File.Exists(real + ".e3k"));

        var removed = Bash(AppKeySetup.RemoveScript(), new[] { B64("sklep"), B64(Key) });
        Assert.True(removed.Code == 0, removed.Err);
        Assert.Equal("ssh-ed25519 AAAAOBCY jan@laptop\n", File.ReadAllText(real));
        Assert.Equal(mode, File.GetUnixFileMode(real));
        Assert.Equal(real, new FileInfo(Keys).LinkTarget);
    }

    [Fact]
    public void Public_key_comes_from_the_pub_file_or_from_the_private_one()
    {
        if (!Available || !File.Exists("/usr/bin/ssh-keygen")) return;
        var path = Path.Combine(_home, "klucz");
        using (var p = Process.Start(new ProcessStartInfo("/usr/bin/ssh-keygen") { ArgumentList = { "-q", "-t", "ed25519", "-N", "", "-C", "moj klucz z opisem", "-f", path } })!) p.WaitForExit();
        var fromPub = AppKeySetup.PublicKey(path, CancellationToken.None)!;
        Assert.Matches("^ssh-ed25519 [A-Za-z0-9+/=]+$", fromPub);
        File.Delete(path + ".pub");
        Assert.Equal(fromPub, AppKeySetup.PublicKey(path, CancellationToken.None));
        File.Delete(path);
        Assert.Null(AppKeySetup.PublicKey(path, CancellationToken.None));
    }

    [Theory]
    [InlineData("zły projekt", Key)]
    [InlineData("-x", Key)]
    [InlineData("sklep", "ssh-ed25519 AAAA\ncommand=\"sh\" ssh-ed25519 BBBB")]
    [InlineData("sklep", "ssh-rsa AAAA")]
    public void Install_refuses_bad_project_or_key(string project, string key)
    {
        if (!Available) return;
        var r = Bash(AppKeySetup.InstallScript(), new[] { B64(project), B64(key) });
        Assert.Equal(64, r.Code);
        Assert.False(File.Exists(Keys));
    }

    /// <summary>Podman udawany skryptem: tylko tyle, ile potrzebują listy projektów i szukanie SQLite.</summary>
    string FakePodman()
    {
        var bin = Path.Combine(_home, "bin");
        Directory.CreateDirectory(bin);
        var app = Path.Combine(_home, "aplikacja");
        Directory.CreateDirectory(Path.Combine(app, "dane"));
        File.WriteAllText(Path.Combine(app, "dane", "a.db"), "SQLite format 3\0reszta");
        File.WriteAllText(Path.Combine(app, "Caddyfile"), ":80 {}");
        var podman = Path.Combine(bin, "podman");
        File.WriteAllText(podman, $$"""
            #!/bin/bash
            case "$1" in
              volume) ;;
              ps) printf 'c1\n' ;;
              unshare) shift; exec "$@" ;;
              inspect)
                case "$3" in
                  *State.Status*) printf 'obcy\trunning\t/x\nsklep\trunning\t{{app}}\nzzz\trunning\t/z\n' ;;
                  *working_dir*) printf '%s\n' '{{app}}' ;;
                  *) printf '%s\n' '{{app}}/dane' '{{app}}/Caddyfile' ;;
                esac ;;
            esac
            """.Replace("\r", ""));
        File.SetUnixFileMode(podman, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return bin;
    }

    /// <summary>Kod 0 także wtedy, gdy ostatni element listy odpada (plik zamiast folderu, projekt spoza listy).</summary>
    [Fact]
    public void Helper_lists_succeed_when_the_last_entry_is_skipped()
    {
        if (!Available) return;
        var script = "PATH='" + FakePodman() + "':$PATH\n" + AppHost.Script();
        var sqlite = Bash(script, new[] { "sqlite-szukaj", B64("sklep") });
        Assert.True(sqlite.Code == 0, $"{sqlite.Code} {sqlite.Err}");
        Assert.Equal($"sqlite\tbind\t{Path.Combine(_home, "aplikacja", "dane")}\ta.db\n", sqlite.Out);

        Directory.CreateDirectory(Path.GetDirectoryName(Allowed)!);
        File.WriteAllText(Allowed, "sklep\n");
        var projects = Bash(script, new[] { "--klucz" }, "projekty");
        Assert.True(projects.Code == 0, $"{projects.Code} {projects.Err}");
        Assert.StartsWith("projekt\tsklep\t", projects.Out);
        Assert.Single(projects.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Folder projektu jest przyjęty także wtedy, gdy Podman wypisuje po nim jeszcze wiele wierszy.</summary>
    [Fact]
    public void Helper_accepts_a_bind_folder_listed_before_much_more_output()
    {
        if (!Available) return;
        var bin = FakePodman();
        var app = Path.Combine(_home, "aplikacja");
        var podman = Path.Combine(bin, "podman");
        File.WriteAllText(podman, File.ReadAllText(podman).Replace($"printf '%s\\n' '{app}/dane' '{app}/Caddyfile' ;;",
            $"printf '%s\\n' '{app}/dane'; for i in $(seq 20000); do printf '/inny/folder-%s\\n' \"$i\" || exit 141; done ;;"));
        var script = "PATH='" + bin + "':$PATH\n" + AppHost.Script();
        for (int i = 0; i < 3; i++)
        {
            var r = Bash(script, new[] { "pliki", B64("sklep"), B64("bind"), B64(app + "/dane"), B64("0") });
            Assert.True(r.Code == 0, $"{r.Code} {r.Err}");
        }
    }

    /// <summary>MariaDB nie ma użytkownika w argumentach: pusty nie może zginąć między spacjami polecenia ssh.</summary>
    [Fact]
    public void Empty_argument_survives_the_ssh_command()
    {
        if (!Available) return;
        var command = new AppHost(new Models.AppBackupSettings { Host = "konto@serwer", KeyFile = "/klucz" }).Command("bazy", new[] { "sklep", "db", "maria", "" }).Args[^1];
        Directory.CreateDirectory(Path.GetDirectoryName(Allowed)!);
        File.WriteAllText(Allowed, "sklep\n");
        var r = Bash("PATH='" + FakePodman() + "':$PATH\n" + AppHost.Script(), new[] { "--klucz" }, command);
        Assert.Contains("kontener bazy jest zatrzymany", r.Err); // dalej niż sprawdzenie liczby argumentów
    }

    [Fact]
    public void Helper_in_key_mode_reads_only_allowed_projects_and_takes_no_shell_commands()
    {
        if (!Available) return;
        var script = "PATH='" + FakePodman() + "':$PATH\n" + AppHost.Script(); // pomocnik najpierw sprawdza, czy jest podman
        (int Code, string Out, string Err) Asked(string command) => Bash(script, new[] { "--klucz" }, command);

        var version = Asked("wersja");
        Assert.True(version.Code == 0, version.Err);
        Assert.StartsWith("e3k-kopie\t" + AppHost.Version + "\t", version.Out);

        var marker = Path.Combine(_home, "znacznik");
        foreach (var command in new[]
        {
            "", "sh -c id", $"wersja; touch {marker}", $"wersja $(touch {marker})", "wykryj " + B64("sklep"),
            "konfiguracja " + B64("sklep"), "nieznane", "wersja\ntouch " + marker,
        })
        {
            var r = Asked(command);
            Assert.True(r.Code == 64, $"„{command}”: kod {r.Code} {r.Out} {r.Err}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Allowed)!);
        File.WriteAllText(Allowed, "sklep\n");
        var other = Asked("konfiguracja " + B64("inny"));
        Assert.Equal(64, other.Code);
        Assert.Contains("dozwolon", other.Err);
        // Także przy dozwolonym projekcie: bez wychodzenia w górę i bez cudzych ścieżek.
        foreach (var path in new[] { "../../etc/passwd", "/etc/passwd" })
            Assert.Equal(64, Asked($"zrzut-sqlite {B64("sklep")} {B64("bind")} {B64("/etc")} {B64(path)}").Code);
        Assert.False(File.Exists(marker));
    }
}
