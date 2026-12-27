using System.Diagnostics;
using Explorer3000.Services;
using Explorer3000.Services.Portal;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Rewizja operacji roota: skrypty uruchamiane przez pkexec, tu bez roota - na plikach
/// w folderze tymczasowym i z atrapami narzędzi systemowych w PATH.
/// </summary>
public sealed class AuditRootTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-audit-root-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _bin;

    public AuditRootTests()
    {
        _bin = Path.Combine(_dir, "bin");
        Directory.CreateDirectory(_bin);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    void Stub(string name, string body)
    {
        if (OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_bin, name);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    (int Code, string Out) Run(string[] command, string? input = null, params (string Name, string Value)[] env)
    {
        var psi = new ProcessStartInfo(command[0])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in command.Skip(1)) psi.ArgumentList.Add(a);
        psi.Environment["PATH"] = _bin + ":" + Environment.GetEnvironmentVariable("PATH");
        foreach (var (n, v) in env) psi.Environment[n] = v;
        using var p = Process.Start(psi)!;
        try
        {
            if (input != null) p.StandardInput.Write(input);
            p.StandardInput.Close();
        }
        catch (IOException) { } // polecenie skończyło, zanim przyszła reszta: wynik jest w kodzie i na stderr
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(20000));
        return (p.ExitCode, output + err.Result);
    }

    static string Mode(string path) => OperatingSystem.IsWindows() ? "" : Convert.ToString((int)File.GetUnixFileMode(path), 8);

    // ---------------------------------------------------------- P10: plik .portal bez pośrednika w katalogu użytkownika

    [Fact]
    public void P10_PortalFile_GoesThroughStdin_AndReplacesLinkInsteadOfFollowing()
    {
        if (!OperatingSystem.IsLinux()) return;
        var victim = Path.Combine(_dir, "shadow");
        File.WriteAllText(victim, "tajne");
        var target = Path.Combine(_dir, "usr", "portals", "explorer3000.portal");

        var command = PortalFiles.RootWrite(target);
        Assert.Equal("/bin/sh", command[0]);
        Assert.Equal((0, ""), Run(command, "[portal]\n"));
        Assert.Equal("[portal]\n", File.ReadAllText(target));
        Assert.Equal("644", Mode(target));

        File.Delete(target);
        File.CreateSymbolicLink(target, victim);
        Assert.Equal((0, ""), Run(command, "nowy\n"));
        Assert.Equal("tajne", File.ReadAllText(victim));
        Assert.Null(new FileInfo(target).LinkTarget);
        Assert.Equal("nowy\n", File.ReadAllText(target));
    }

    // ---------------------------------------------------------- P11: „Zamontuj na stałe” (fstab)

    const string Line = "UUID=1234 /mnt/dysk ext4 defaults,nofail 0 2";

    (int Code, string Out, string Fstab) Fstab(string? current, string line = Line, string? mountPoint = null, params (string, string)[] env)
    {
        var etc = Path.Combine(_dir, "etc");
        Directory.CreateDirectory(etc);
        var fstab = Path.Combine(etc, "fstab");
        if (current != null) File.WriteAllText(fstab, current);
        // findmnt --verify: błąd, gdy sprawdzany plik ma „BROKEN”.
        Stub("findmnt", "while [ $# -gt 1 ]; do shift; done\nif grep -q BROKEN \"$1\"; then echo 'zły wiersz'; exit 1; fi");
        Stub("systemctl", "[ \"$1\" = daemon-reload ] && exit ${STUB_RELOAD:-0}\nexit ${STUB_START:-0}");
        Stub("systemd-escape", "echo mnt-dane.automount");
        Stub("mount", "exit ${STUB_MOUNT:-0}");
        var script = BlockDevices.FstabScript.Replace("\r", "").Replace("/etc/", etc + "/");
        var (code, output) = Run(["/bin/sh", "-c", script, "sh", mountPoint ?? Path.Combine(_dir, "mnt", "dane"), line], null, env);
        Assert.Empty(Directory.GetFiles(etc, ".fstab.*"));
        return (code, output, File.Exists(fstab) ? File.ReadAllText(fstab) : "");
    }

    [Theory]
    [InlineData("UUID=a / ext4 defaults 0 1\n", "UUID=a / ext4 defaults 0 1\n" + Line + "\n")]
    [InlineData("UUID=a / ext4 defaults 0 1", "UUID=a / ext4 defaults 0 1\n" + Line + "\n")] // bez nowej linii na końcu
    [InlineData("", Line + "\n")]
    [InlineData(null, Line + "\n")]                                                     // brak /etc/fstab
    [InlineData("BROKEN stary wpis\n", "BROKEN stary wpis\n" + Line + "\n")]            // cudzy błąd nie blokuje
    public void P11_Fstab_AppendsOwnLine(string? current, string expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        var (code, output, fstab) = Fstab(current);
        Assert.True(code == 0, output);
        Assert.Equal(expected, fstab);
    }

    [Fact]
    public void P11_Fstab_RejectsBadNewLine()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (code, output, fstab) = Fstab("stary\n", "BROKEN");
        Assert.Equal(BlockDevices.FstabVerifyExit, code);
        Assert.Contains("zły wiersz", output);
        Assert.Equal("stary\n", fstab);
    }

    [Theory]
    [InlineData("STUB_RELOAD", 0)]
    [InlineData("STUB_MOUNT", BlockDevices.FstabMountExit)]
    public void P11_Fstab_FailureAfterSave_IsNotReportedAsNotSaved(string failing, int expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        var env = failing == "STUB_MOUNT" ? new[] { ("STUB_START", "1"), (failing, "32") } : [(failing, "1")];
        var (code, output, fstab) = Fstab("", env: env);
        Assert.True(code == expected, $"{code} {output}");
        Assert.Equal(Line + "\n", fstab);
    }

    /// <summary>Fedora Silverblue, Bazzite: /mnt to dowiązanie do /var/mnt.</summary>
    [Fact]
    public void P11_MountPoint_UnderLinkedMnt_GetsRealPath()
    {
        Assert.Equal("/var/mnt/moje dane", BlockDevices.RealMountPoint("/mnt/moje dane", p => p == "/mnt" ? "/var/mnt" : p));
        Assert.Equal("/media/a/b", BlockDevices.RealMountPoint("/media/a/b", p => p));
    }

    [Fact]
    public void P11_Fstab_MountPointThroughLink_IsRefused()
    {
        if (!OperatingSystem.IsLinux()) return;
        Directory.CreateDirectory(Path.Combine(_dir, "mnt"));
        Directory.CreateDirectory(Path.Combine(_dir, "system"));
        Directory.CreateSymbolicLink(Path.Combine(_dir, "mnt", "dane"), Path.Combine(_dir, "system"));
        var (code, _, fstab) = Fstab("stary\n");
        Assert.Equal(BlockDevices.FstabPathExit, code);
        Assert.Equal("stary\n", fstab);
    }

    [Theory]
    [InlineData("/mnt//dane")]
    [InlineData("/mnt/dysk/.")]
    public void P11_MountPoint_MustBeNormalized(string path) => Assert.False(BlockDevices.IsSafeMountPoint(path));

    // ---------------------------------------------------------- P12: „Przejmij dysk” nie idzie za dowiązaniem

    [Fact]
    public void P12_Takeover_ChangesOwnerOfTheMountItself_Only()
    {
        if (!OperatingSystem.IsLinux()) return;
        var log = Path.Combine(_dir, "chown.log");
        Stub("mountpoint", "exit ${STUB_NOT_MOUNTED:-0}");
        Stub("chown", $"echo \"$@ $(pwd -P)\" >> '{log}'");
        var disk = Path.Combine(_dir, "media", "a", "dysk");
        Directory.CreateDirectory(disk);

        var command = DriveTakeover.ChownCommand(disk, 1000, 1001);
        Assert.Equal((0, ""), Run(command));
        Assert.Equal($"-- 1000:1001 . {disk}\n", File.ReadAllText(log));

        // Nie jest punktem montowania (dysk odłączony w trakcie) - nic.
        File.Delete(log);
        Assert.Equal(DriveTakeover.ChownPathExit, Run(command, null, ("STUB_NOT_MOUNTED", "32")).Code);

        // Folder nadrzędny albo sam punkt podmieniony na dowiązanie, gdy czekało okno hasła.
        Directory.Move(Path.Combine(_dir, "media", "a"), Path.Combine(_dir, "media", "b"));
        Directory.CreateDirectory(Path.Combine(_dir, "system", "dysk"));
        Directory.CreateSymbolicLink(Path.Combine(_dir, "media", "a"), Path.Combine(_dir, "system"));
        Assert.Equal(DriveTakeover.ChownPathExit, Run(command).Code);
        Assert.False(File.Exists(log));
    }

    // ---------------------------------------------------------- P13: instalator pomocnika roota

    static string HelperDir
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "packaging", "linux", "root-helper"))) d = d.Parent;
            return Path.Combine(d!.FullName, "packaging", "linux", "root-helper");
        }
    }

    (int Code, string Out) Install(params string[] args) => InstallOn("btrfs", args);

    (int Code, string Out) InstallOn(string fs, params string[] args)
    {
        var root = Path.Combine(_dir, "system");
        Directory.CreateDirectory(Path.Combine(root, "etc", "polkit-1", "rules.d"));
        Stub("btrfs", "exit 0");
        Stub("stat", "[ \"$1\" = -f ] && { echo \"$STUB_FS\"; exit 0; }\nexec /usr/bin/stat \"$@\"");
        return Run(["bash", Path.Combine(HelperDir, "install-root-helper.sh"), .. args], null, ("E3K_INSTALL_TEST_ROOT", root), ("STUB_FS", fs));
    }

    string Rule => Path.Combine(_dir, "system", "etc", "polkit-1", "rules.d", "49-explorer3000-root-helper.rules");

    string Config => Path.Combine(_dir, "system", "etc", "explorer3000", "root-helper.conf");

    [Fact]
    public void P13_ReinstallWithoutUser_RemovesPasswordlessRule()
    {
        if (!OperatingSystem.IsLinux()) return;
        var first = Install("--user", Environment.UserName, "--source", "/");
        Assert.True(first.Code == 0, first.Out);
        Assert.True(File.Exists(Rule), first.Out);

        var second = Install("--source", "/");
        Assert.True(second.Code == 0, second.Out);
        Assert.False(File.Exists(Rule), "reguła bez hasła została");
    }

    [Theory]
    [InlineData("root")]
    [InlineData("link")]
    [InlineData("files")]
    [InlineData("notBtrfs")]
    [InlineData("comment")]
    [InlineData("newline")]
    [InlineData("trailingSpace")]
    public void P13_Installer_RefusesUnsafeTarget(string kind)
    {
        if (!OperatingSystem.IsLinux()) return;
        var target = Path.Combine(_dir, "kopie");
        Directory.CreateDirectory(target);
        if (kind == "files") File.WriteAllText(Path.Combine(target, "moje.txt"), "x");
        var argument = kind switch
        {
            "root" => "/",
            "link" => Path.Combine(_dir, "skrot"),
            "comment" => target + " #2",
            "newline" => target + "\nsource=/home",
            "trailingSpace" => target + " ",
            _ => target,
        };
        if (kind == "link") Directory.CreateSymbolicLink(argument, target);
        var before = Mode(target);

        var (code, output) = InstallOn(kind == "notBtrfs" ? "ext2/ext3" : "btrfs", "--source", "/", "--target", argument);

        Assert.True(code != 0, output);
        Assert.False(File.Exists(Config), output);
        Assert.Equal(before, Mode(target));
    }

    [Fact]
    public void P13_HashInPath_SurvivesConfig()
    {
        if (!OperatingSystem.IsLinux()) return;
        var target = Path.Combine(_dir, "kopie#2 ą");
        Directory.CreateDirectory(target);
        var (code, output) = Install("--source", "/", "--target", target);
        Assert.True(code == 0, output);

        var helper = Run(["bash", Path.Combine(HelperDir, "explorer3000-root-helper"), "config"], null, ("E3K_HELPER_TEST_CONF", Config));
        Assert.Equal((0, $"source=/\ntarget={target}\n"), helper);
    }

    // ---------------------------------------------------------- P14: usuwanie odebranej kopii po podmianie folderu wyżej

    [Fact]
    public void P14_DeleteReceived_StaysInItsOwnFolder()
    {
        if (!OperatingSystem.IsLinux()) return;
        var disk = Path.Combine(_dir, "dysk");
        var target = Path.Combine(disk, "btrfs");
        var other = Path.Combine(_dir, "inne");
        Directory.CreateDirectory(Path.Combine(target, "7", "snapshot"));
        Directory.CreateDirectory(Path.Combine(other, "btrfs", "7"));
        var config = Path.Combine(_dir, "helper.conf");
        File.WriteAllText(config, $"target={target}\n");

        // Atrapa btrfs (funkcja ze środowiska): usuwa „podwolumen” i w tym momencie podmienia folder nad celem.
        var stub = $"() {{ rmdir \"$4\"; mv '{disk}' '{disk}.old'; ln -s '{other}' '{disk}'; }}";
        var (code, output) = Run(["bash", Path.Combine(HelperDir, "explorer3000-root-helper"), "delete-received", target, "7"], null,
            ("E3K_HELPER_TEST_CONF", config), ("BASH_FUNC_btrfs%%", stub));

        Assert.True(code == 0, output);
        Assert.True(Directory.Exists(Path.Combine(other, "btrfs", "7")), "usunięto folder spoza celu");
        Assert.False(Directory.Exists(Path.Combine(disk + ".old", "btrfs", "7")));
    }

    // ---------------------------------------------------------- P21: „Przerwij” zatrzymuje operację roota

    /// <summary>Pomocnik bez roota z atrapą btrfs (funkcja ze środowiska); „send” trwa <paramref name="seconds"/> s.</summary>
    ProcessStartInfo SendCommand(int seconds, out string target)
    {
        var source = Path.Combine(_dir, "src");
        target = Path.Combine(_dir, "dst");
        Directory.CreateDirectory(Path.Combine(source, ".snapshots", "1", "snapshot"));
        Directory.CreateDirectory(target);
        var config = Path.Combine(_dir, "send.conf");
        File.WriteAllText(config, $"source={source}\ntarget={target}\n");
        var psi = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { Path.Combine(HelperDir, "explorer3000-root-helper"), "send", Path.Combine(source, ".snapshots", "1", "snapshot"), "-", target })
            psi.ArgumentList.Add(a);
        psi.Environment["E3K_HELPER_TEST_CONF"] = config;
        psi.Environment["BASH_FUNC_btrfs%%"] = "() { case \"$1\" in send) sleep " + seconds + "; echo dane ;; receive) mkdir \"$3/vol\" && cat >/dev/null ;; subvolume) rmdir \"$4\" ;; esac; }";
        return psi;
    }

    [Theory]
    [InlineData(1000)] // w trakcie przesyłania
    [InlineData(0)]    // zanim pomocnik zaczął przesyłać
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public void P21_Cancel_StopsTransfer_AndRemovesPartialCopy(int afterMs)
    {
        if (!OperatingSystem.IsLinux()) return;
        var psi = SendCommand(30, out var target);
        // Przerywa osobny wątek: zajęta pula wątków (inne testy) opóźniłaby licznik CancellationTokenSource.
        using var cts = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        var cancel = new Thread(() => { Thread.Sleep(afterMs); cts.Cancel(); });
        cancel.Start();
        // Zabicie drzewa procesów na prawdziwym roocie się nie udaje - tu nie może być potrzebne.
        Assert.Throws<OperationCanceledException>(() => RootHelper.RunCancellable(psi, cts.Token, killAfter: TimeSpan.FromSeconds(60)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        cancel.Join();
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    /// <summary>
    /// Limit czasu <c>read</c> mija w połowie słowa (obciążony komputer): „can” i „cel” to nadal „cancel”. Wcześniej
    /// taki wiersz przepadał i kopia szła do końca mimo „Przerwij”.
    /// </summary>
    [Fact]
    public void P21_Cancel_SplitByTheReadTimeout_StillStops()
    {
        if (!OperatingSystem.IsLinux()) return;
        var psi = SendCommand(15, out var target);
        psi.RedirectStandardInput = true;
        var watch = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        Thread.Sleep(700);
        p.StandardInput.Write("can");
        p.StandardInput.Flush();
        Thread.Sleep(1300);
        p.StandardInput.Write("cel\n");
        p.StandardInput.Flush();
        Assert.True(p.WaitForExit(60_000));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(12), watch.Elapsed.ToString());
        Assert.NotEqual(0, p.ExitCode);
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void P21_Transfer_WithoutCancel_Finishes_AlsoWithoutInput()
    {
        if (!OperatingSystem.IsLinux()) return;
        var psi = SendCommand(1, out var target);
        var (code, output, error) = RootHelper.RunCancellable(psi, default);
        Assert.True(code == 0, error);
        Assert.Equal(Path.Combine(target, "1") + "\n", output);
        Assert.True(Directory.Exists(Path.Combine(target, "1", "vol")));

        Directory.Delete(Path.Combine(target, "1"), recursive: true);
        psi.RedirectStandardInput = true; // harmonogram: wejście od razu się kończy
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        Assert.True(p.WaitForExit(15000));
        Assert.Equal(0, p.ExitCode);
    }
}
