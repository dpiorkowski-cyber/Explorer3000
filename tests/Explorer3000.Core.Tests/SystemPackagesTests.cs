using Explorer3000.Models;
using Explorer3000.Services.Sync;
using System.Diagnostics;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Pakiety systemowe na wszystkich rodzinach: rozpoznanie, polecenia instalacji i podpowiedzi, odczyt odpowiedzi
/// repozytoriów, komendy Samby i SELinux. To samo na prawdziwych dystrybucjach: <see cref="SystemPackagesContainerTests"/>.
/// </summary>
public sealed class SystemPackagesTests
{
    static PackageFamily Detect(string osRelease, params string[] files) => SystemPackages.Detect(files.Contains, osRelease);

    [Theory]
    [InlineData("ID=debian\n", PackageFamily.Apt, "/usr/bin/apt", "/usr/bin/apt-get")]
    [InlineData("ID=ubuntu\nID_LIKE=debian\n", PackageFamily.Apt, "/usr/bin/apt")]
    [InlineData("ID=linuxmint\nID_LIKE=\"ubuntu debian\"\n", PackageFamily.Apt, "/usr/bin/apt-get")]
    [InlineData("NAME=\"CachyOS Linux\"\nID=cachyos\nID_LIKE=arch\n", PackageFamily.Pacman, "/usr/bin/pacman")]
    [InlineData("ID=manjaro\nID_LIKE=arch\n", PackageFamily.Pacman, "/usr/bin/pacman")]
    [InlineData("ID=fedora\n", PackageFamily.Dnf, "/usr/bin/dnf")]
    [InlineData("ID=\"almalinux\"\nID_LIKE=\"rhel centos fedora\"\n", PackageFamily.Dnf, "/usr/bin/dnf")]
    [InlineData("ID=\"opensuse-tumbleweed\"\nID_LIKE=\"opensuse suse\"\n", PackageFamily.Zypper, "/usr/bin/zypper")]
    [InlineData("ID=\"opensuse-leap\"\nID_LIKE=\"suse opensuse\"\n", PackageFamily.Zypper, "/usr/bin/zypper")]
    [InlineData("ID=nixos\n", PackageFamily.Unknown)]
    // Obce menedżery w systemie nie zmieniają rodziny (Fedora z pakietem apt, Arch z dnf i apt, Debian z pacmanem).
    [InlineData("ID=fedora\n", PackageFamily.Dnf, "/usr/bin/apt", "/usr/bin/dnf")]
    [InlineData("ID=cachyos\nID_LIKE=arch\n", PackageFamily.Pacman, "/usr/bin/apt", "/usr/bin/pacman", "/usr/bin/dnf")]
    [InlineData("ID=debian\n", PackageFamily.Apt, "/usr/bin/apt", "/usr/bin/pacman")]
    // Nieznana dystrybucja: po programach.
    [InlineData("ID=cos\n", PackageFamily.Zypper, "/usr/bin/zypper")]
    [InlineData("", PackageFamily.Pacman, "/usr/bin/pacman")]
    public void Detect_Family(string osRelease, PackageFamily expected, params string[] files) =>
        Assert.Equal(expected, Detect(osRelease, files));

    [Fact]
    public void Detect_Ostree_NeverDnf()
    {
        const string silverblue = "ID=fedora\nVARIANT_ID=silverblue\n";
        Assert.Equal(PackageFamily.Ostree, Detect(silverblue, "/run/ostree-booted", "/usr/bin/rpm-ostree", "/usr/bin/dnf"));
        Assert.Equal(PackageFamily.Unknown, Detect("ID=endless\nID_LIKE=debian\n", "/run/ostree-booted", "/usr/bin/apt"));
        // Zwykła Fedora z doinstalowanym rpm-ostree to dalej dnf.
        Assert.Equal(PackageFamily.Dnf, Detect("ID=fedora\n", "/usr/bin/rpm-ostree", "/usr/bin/dnf"));
        Assert.Null(SystemPackages.InstallCommand(PackageFamily.Ostree, ["samba"]));
        Assert.Null(SystemPackages.InstallCommand(PackageFamily.Unknown, ["samba"]));
        Assert.False(SystemPackages.CanInstall(PackageFamily.Ostree));
    }

    [Fact]
    public void InstallCommand_FullPathsPerFamily()
    {
        Assert.Equal(new[] { "/usr/bin/apt", "install", "-y", "libsecret-tools" },
            SystemPackages.InstallCommand(PackageFamily.Apt, ["libsecret-tools"], p => p == "/usr/bin/apt"));
        Assert.Equal(new[] { "/usr/bin/apt-get", "install", "-y", "x" },
            SystemPackages.InstallCommand(PackageFamily.Apt, ["x"], _ => false));
        var pacman = SystemPackages.InstallCommand(PackageFamily.Pacman, ["libsecret"])!;
        Assert.Equal(new[] { "/usr/bin/env", "LC_ALL=C", "/usr/bin/pacman", "-S", "--needed", "--noconfirm", "libsecret" }, pacman);
        Assert.DoesNotContain(pacman, a => a.StartsWith("-Sy", StringComparison.Ordinal)); // częściowa aktualizacja
        Assert.Equal(new[] { "/usr/bin/dnf", "install", "-y", "samba", "samba-usershares" },
            SystemPackages.InstallCommand(PackageFamily.Dnf, ["samba", "samba-usershares"]));
        Assert.Equal(new[] { "/usr/bin/zypper", "--non-interactive", "install", "secret-tool" },
            SystemPackages.InstallCommand(PackageFamily.Zypper, ["secret-tool"]));
    }

    [Theory]
    [InlineData(PackageFamily.Apt)]
    [InlineData(PackageFamily.Pacman)]
    [InlineData(PackageFamily.Dnf)]
    [InlineData(PackageFamily.Zypper)]
    public void InstallCommand_RejectsOptionsAndEmpty(PackageFamily family)
    {
        Assert.Throws<ArgumentException>(() => SystemPackages.InstallCommand(family, ["--overwrite=*"]));
        Assert.Throws<ArgumentException>(() => SystemPackages.InstallCommand(family, []));
        Assert.Throws<ArgumentException>(() => SystemPackages.InstallCommand(family, [""]));
    }

    [Fact]
    public void Hint_PerFamily()
    {
        Assert.Equal("sudo apt install libsecret-tools", SystemPackages.Hint(PackageFamily.Apt, SystemPackages.SecretTool));
        Assert.Equal("sudo pacman -S libsecret", SystemPackages.Hint(PackageFamily.Pacman, SystemPackages.SecretTool));
        Assert.Equal("sudo dnf install libsecret", SystemPackages.Hint(PackageFamily.Dnf, SystemPackages.SecretTool));
        Assert.Equal("sudo zypper install secret-tool", SystemPackages.Hint(PackageFamily.Zypper, SystemPackages.SecretTool));
        Assert.Equal("sudo rpm-ostree install fuse-sshfs", SystemPackages.Hint(PackageFamily.Ostree, SystemPackages.Sshfs));
        Assert.Equal("sudo apt install remmina remmina-plugin-rdp", SystemPackages.Hint(PackageFamily.Apt, SystemPackages.RemminaRdp));
        // Bez menedżera (NixOS): nazwa pakietu zamiast polecenia.
        Assert.Contains("sshfs", SystemPackages.Hint(PackageFamily.Unknown, SystemPackages.Sshfs));
        Assert.DoesNotContain("sudo", SystemPackages.Hint(PackageFamily.Unknown, SystemPackages.Sshfs));
        Assert.Contains("remmina, freerdp", SystemPackages.Hint(PackageFamily.Unknown, SystemPackages.RemminaRdp));
    }

    [Fact]
    public void IsAvailable_ReadsEachTool()
    {
        const string policy = "7zip:\n  Installed: (none)\n  Candidate: 25.01\n";
        Assert.True(SystemPackages.IsAvailable(PackageFamily.Apt, "7zip", 0, policy));
        Assert.False(SystemPackages.IsAvailable(PackageFamily.Apt, "libfuse2", 0, "libfuse2:\n  Candidate: (none)\n"));
        Assert.False(SystemPackages.IsAvailable(PackageFamily.Apt, "x", 0, ""));
        Assert.True(SystemPackages.IsAvailable(PackageFamily.Pacman, "meld", 0, ""));
        Assert.False(SystemPackages.IsAvailable(PackageFamily.Pacman, "meld", 1, "error: package 'meld' was not found"));
        Assert.True(SystemPackages.IsAvailable(PackageFamily.Dnf, "meld", 0, "meld\n"));
        Assert.False(SystemPackages.IsAvailable(PackageFamily.Dnf, "nie-ma", 0, "\n"));
        Assert.True(SystemPackages.IsAvailable(PackageFamily.Dnf, "meld", 1, "Cache-only enabled but no cache")); // bez spisów: próbujemy
        Assert.True(SystemPackages.IsAvailable(PackageFamily.Zypper, "meld", 0, ""));
        Assert.False(SystemPackages.IsAvailable(PackageFamily.Zypper, "nie-ma", 104, "No matching items found."));
        Assert.Null(SystemPackages.AvailabilityQuery(PackageFamily.Ostree, "meld"));
    }

    [Theory]
    // Prawdziwe wyjścia pacmana (kontener z bazą z archive.archlinux.org i bez bazy).
    [InlineData("error: failed retrieving file '7zip-24.09-3-x86_64.pkg.tar.zst' from fastly.mirror.pkgbuild.com : The requested URL returned error: 404\nerror: failed to commit transaction (failed to retrieve some files)", true)]
    [InlineData("warning: database file for 'extra' does not exist (use '-Sy' to download)\nerror: target not found: 7zip", true)]
    [InlineData("error: failed to prepare transaction (could not satisfy dependencies)", true)]
    // Brak sieci albo anulowanie to nie stara baza.
    [InlineData("error: failed retrieving file 'x.pkg.tar.zst' from a : Could not resolve host: a\nerror: failed to commit transaction (failed to retrieve some files)", false)]
    [InlineData("error: failed to init transaction (unable to lock database)", false)]
    public void PacmanOutOfDate_FromRealMessages(string errors, bool expected) =>
        Assert.Equal(expected, SystemPackages.PacmanOutOfDate(errors));

    // ---------------------------------------------------------- Samba

    [Fact]
    public void FixCommands_Debian_Unchanged()
    {
        // Dokładnie lista sprzed obsługi innych rodzin.
        Assert.Equal(string.Join("\n",
            "sudo apt install samba",
            "sudo groupadd -f sambashare",
            "sudo mkdir -p /var/lib/samba/usershares",
            "sudo chown root:sambashare /var/lib/samba/usershares",
            "sudo chmod 1770 /var/lib/samba/usershares",
            "sudo usermod -aG sambashare ala",
            "sudo sed -i '/^\\[global\\]/a \\   usershare max shares = 100' /etc/samba/smb.conf",
            "sudo systemctl enable smbd",
            "sudo systemctl restart smbd"), SambaSetup.FixCommands(PackageFamily.Apt, "ala", "sambashare", false, false));
        Assert.DoesNotContain("map to guest", SambaSetup.FixCommands(PackageFamily.Apt, "ala", null, true, false));
    }

    [Fact]
    public void FixCommands_PerFamily()
    {
        var arch = SambaSetup.FixCommands(PackageFamily.Pacman, "ala", null, false, false);
        Assert.Contains("sudo pacman -S --needed samba", arch);
        Assert.DoesNotContain("pacman -Sy", arch);
        Assert.Contains("test -f /etc/samba/smb.conf || printf", arch);
        Assert.Contains("systemctl restart smb\n", arch + "\n");

        var fedora = SambaSetup.FixCommands(PackageFamily.Dnf, "ala", null, false, true);
        Assert.Contains("sudo dnf install samba samba-usershares", fedora);
        Assert.Contains("sudo usermod -aG usershares ala", fedora);
        Assert.Contains("sudo setsebool -P samba_enable_home_dirs on", fedora);
        Assert.DoesNotContain("groupadd", fedora);

        var suse = SambaSetup.FixCommands(PackageFamily.Zypper, "ala", "users", true, false);
        Assert.Contains("sudo zypper install samba", suse);
        Assert.Contains("sudo chown root:users /var/lib/samba/usershares", suse);
        Assert.Contains("map to guest = Bad User", suse);

        var ostree = SambaSetup.FixCommands(PackageFamily.Ostree, "ala", null, false, false);
        Assert.Contains("sudo rpm-ostree install samba samba-usershares", ostree);
        Assert.DoesNotContain("dnf", ostree);

        var nixos = SambaSetup.FixCommands(PackageFamily.Unknown, "ala", null, false, false);
        Assert.Contains("samba", nixos);
        Assert.StartsWith("# ", nixos);
    }

    /// <summary>Decyzja 21: bez wiedzy i zgody użytkownika żadnych udziałów dla gości - nowy smb.conf na Archu też.</summary>
    [Fact]
    public void FixCommands_Arch_GuestSettingsOnlyForGuestShare()
    {
        var arch = SambaSetup.FixCommands(PackageFamily.Pacman, "ala", null, false, false);
        Assert.DoesNotContain("guest", arch);
        var guest = SambaSetup.FixCommands(PackageFamily.Pacman, "ala", null, true, false);
        Assert.Contains("usershare allow guests = yes", guest);
        Assert.Contains("map to guest = Bad User", guest);
        // Wiersz tworzący plik (printf) nie dopuszcza gości: dopisują to dopiero osobne polecenia po nim.
        var create = guest.Split('\n').Single(l => l.StartsWith("test -f /etc/samba/smb.conf", StringComparison.Ordinal));
        Assert.DoesNotContain("guest", create);
    }

    /// <summary>Skrypt dla roota: ustawienia gości tylko w gałęzi GUEST=1, a nie w pliku tworzonym od zera.</summary>
    [Theory]
    [InlineData(SambaSetup.FixScript)]
    [InlineData(SambaSetup.SetupScript)]
    public void RootScripts_NewSmbConfHasNoGuestSettings(string script)
    {
        var create = script.Split('\n').Single(l => l.Contains("printf '%s\\n' '# Created by Explorer3000", StringComparison.Ordinal));
        Assert.DoesNotContain("guest", create);
        var guestBlock = script[script.IndexOf("if [ \"$GUEST\" = 1 ]; then", StringComparison.Ordinal)..];
        Assert.Contains("set_param 'usershare allow guests' yes", guestBlock[..guestBlock.IndexOf("fi\n", StringComparison.Ordinal)]);
    }

    [Fact]
    public void AsGroup_SgThenNewgrpAsSg()
    {
        var sg = SambaSetup.AsGroup("sambashare", "net usershare info", _ => true)!.Value;
        Assert.Equal("/usr/bin/sg", sg.Program);
        Assert.Equal(new[] { "sambashare", "-c", "net usershare info" }, sg.Args);
        var arch = SambaSetup.AsGroup("sambashare", "net usershare info", p => p != "/usr/bin/sg")!.Value;
        Assert.Equal("/usr/bin/bash", arch.Program);
        Assert.Equal(new[] { "sambashare", "net usershare info" }, arch.Args[^2..]); // polecenie jako argument, nie w skrypcie
        Assert.Contains("exec -a sg /usr/bin/newgrp", arch.Args[1]);
        Assert.Null(SambaSetup.AsGroup("sambashare", "x", _ => false));
    }

    [Theory]
    [InlineData("/home/ala/Zdjęcia", "ext4", "user_home_t", "samba_enable_home_dirs")]
    [InlineData("/home/ala", "btrfs", "user_home_dir_t", "samba_enable_home_dirs")]
    [InlineData("/home/ala/serwer", "fuse.sshfs", "fusefs_t", "samba_share_fusefs")]
    [InlineData("/mnt/nas", "nfs4", "nfs_t", "samba_share_nfs")]
    [InlineData("/run/media/ala/USB", "exfat", "exfat_t", "samba_export_all_rw")]
    public void Selinux_Boolean(string path, string fs, string label, string boolean)
    {
        Assert.Equal($"sudo setsebool -P {boolean} on", SambaSetup.SelinuxCommands(path, "/home/ala", fs, $"system_u:object_r:{label}:s0", _ => false));
        Assert.Null(SambaSetup.SelinuxCommands(path, "/home/ala", fs, label, n => n == boolean)); // już włączony
        Assert.Null(SambaSetup.SelinuxCommands(path, "/home/ala", fs, label, _ => null)); // stanu nie znamy
    }

    [Fact]
    public void Selinux_LabelOutsideHome()
    {
        var cmd = SambaSetup.SelinuxCommands("/mnt/dysk/Ala's (1)/", "/home/ala", "ext4", "unconfined_u:object_r:mnt_t:s0", _ => false)!;
        // Wzorzec semanage to wyrażenie regularne (nawiasy z nazwy z ukośnikiem), restorecon dostaje zwykłą ścieżkę.
        Assert.Equal("sudo semanage fcontext -a -t samba_share_t '/mnt/dysk/Ala'\\''s \\(1\\)(/.*)?'\n" +
                     "sudo restorecon -R '/mnt/dysk/Ala'\\''s (1)'", cmd);
        Assert.Null(SambaSetup.SelinuxCommands("/mnt/dysk", "/home/ala", "ext4", "system_u:object_r:samba_share_t:s0", _ => false));
        Assert.Null(SambaSetup.SelinuxCommands("/mnt/dysk", "/home/ala", "ext4", "system_u:object_r:public_content_rw_t:s0", _ => false));
        Assert.Null(SambaSetup.SelinuxCommands("/etc/nginx", "/home/ala", "ext4", "system_u:object_r:etc_t:s0", _ => false));
        Assert.Null(SambaSetup.SelinuxCommands("/", "/home/ala", "ext4", "system_u:object_r:root_t:s0", _ => false));
        Assert.Null(SambaSetup.SelinuxCommands("/mnt/dysk", "/home/ala", "ext4", "system_u:object_r:mnt_t:s0", n => n == "samba_export_all_rw"));
    }

    [Theory]
    [InlineData(SambaSetup.FixScript)]
    [InlineData(SambaSetup.SetupScript)]
    public void RootScripts_AreValidShell(string script)
    {
        if (!OperatingSystem.IsLinux()) return;
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true, RedirectStandardInput = true };
        psi.ArgumentList.Add("-n");
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(script.Replace("\r", ""));
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
    }

    [Fact]
    public void RootCommands_KeepUserDataOutOfScript()
    {
        var setup = SambaSetup.SetupCommand("ala", PackageFamily.Pacman, "udzialy; rm -rf /", disconnect: true);
        Assert.Equal(new[] { "/bin/sh", "-c" }, setup[..2]);
        Assert.Equal(new[] { "sh", "ala", "pacman", "0", "udzialy; rm -rf /", "1" }, setup[3..]);
        Assert.DoesNotContain("udzialy; rm", setup[2]);
        Assert.Equal(new[] { "sh", "ala", "-", "1" }, SambaSetup.FixCommand("ala", PackageFamily.Ostree, guest: true)[3..]);
    }

    // ---------------------------------------------------------- pakiety łączone i brakujące

    [Fact]
    public void Remmina_PluginsAndCombined()
    {
        Assert.Equal("sudo apt install remmina remmina-plugin-rdp remmina-plugin-vnc",
            SystemPackages.Hint(PackageFamily.Apt, SystemPackages.RemminaRdp.With(SystemPackages.RemminaVncPlugin)));
        Assert.Equal("sudo pacman -S remmina freerdp libvncserver",
            SystemPackages.Hint(PackageFamily.Pacman, SystemPackages.RemminaRdp.With(SystemPackages.RemminaVncPlugin)));
        Assert.Equal("sudo apt install remmina-plugin-vnc", SystemPackages.Hint(PackageFamily.Apt, SystemPackages.RemminaVncPlugin));
        Assert.Equal("", SystemPackages.GVncViewer.Name(PackageFamily.Dnf));
    }

    // ---------------------------------------------------------- firewalld

    static LanAddress Lan(string ip) => new(System.Net.IPAddress.Parse(ip), "eth0", true);

    [Fact]
    public void Firewalld_Ftps_PortsAndRange_RuntimeAndPermanent()
    {
        var cmd = ShareEdit.FirewalldCommand("2121,40000:40100", [Lan("192.168.1.10")]);
        const string Rules =
            "--add-rich-rule='rule family=\"ipv4\" source address=\"192.168.0.0/16\" port port=\"2121\" protocol=\"tcp\" accept' " +
            "--add-rich-rule='rule family=\"ipv4\" source address=\"192.168.0.0/16\" port port=\"40000-40100\" protocol=\"tcp\" accept'";
        Assert.Equal($"sudo firewall-cmd {Rules}\nsudo firewall-cmd --permanent {Rules}", cmd);
    }

    [Fact]
    public void Firewalld_EachNetworkAndPort_SameRangesAsUfw()
    {
        LanAddress[] lan = [Lan("10.1.2.3"), Lan("192.168.1.10")];
        var lines = ShareEdit.FirewalldCommand("139,445", lan).Split('\n');
        Assert.Equal(2, lines.Length);
        foreach (var net in new[] { "10.0.0.0/8", "192.168.0.0/16" })
            foreach (var port in new[] { "139", "445" })
                Assert.Contains($"source address=\"{net}\" port port=\"{port}\"", lines[1]);
        // Bez prywatnego adresu - typowa sieć domowa, jak w ufw.
        Assert.Contains("192.168.0.0/16", ShareEdit.FirewalldCommand("21", []));
        Assert.DoesNotContain("--reload", ShareEdit.FirewalldCommand("21", lan));
    }

    // ---------------------------------------------------------- programy do kopii

    /// <summary>„Brak programu restic - zainstaluj go” nie mówiło, jak: komunikat ma gotowe polecenie.</summary>
    [Fact]
    public void Missing_program_comes_with_a_command()
    {
        foreach (var program in new[] { "restic", "podman", "virsh", "ssh" })
        {
            var package = SystemPackages.ForProgram(program)!;
            foreach (var family in new[] { PackageFamily.Apt, PackageFamily.Pacman, PackageFamily.Dnf, PackageFamily.Zypper })
                Assert.False(string.IsNullOrWhiteSpace(package.Name(family)));
        }
        Assert.Null(SystemPackages.ForProgram("tar"));
        if (SystemPackages.Current != PackageFamily.Unknown || OperatingSystem.IsWindows())
            Assert.Contains(SystemPackages.InstallHint("restic")!, SystemPackages.Missing("restic"));
        Assert.Contains("nieznany-program", SystemPackages.Missing("nieznany-program"));

        var ex = new MissingProgramException("/opt/x/restic");
        Assert.Equal("restic", ex.Program);
        Assert.Contains("restic", ex.Message);
    }

    [Fact]
    public void Programs_needed_by_each_kind_of_backup()
    {
        Assert.Equal(["restic", "podman"], SyncBackups.Programs(SyncJobKind.AppBackup));
        Assert.Equal(["restic", "ssh"], SyncBackups.Programs(SyncJobKind.AppBackup, localApp: false));
        Assert.Equal(["restic"], SyncBackups.Programs(SyncJobKind.Restic));
        Assert.Empty(SyncBackups.Programs(SyncJobKind.Folders));
    }
}
