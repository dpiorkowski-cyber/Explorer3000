using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Pakiety i Samba na prawdziwych dystrybucjach (podman, EXPLORER3000_CONTAINER_TESTS=1, sieć, kilkanaście minut):
/// te same polecenia i skrypt, które program uruchamia przez pkexec, od czystego systemu. Kontenery z systemd
/// (obraz budowany przy pierwszym uruchomieniu), żeby usługa Samby naprawdę działała, a udział sprawdzał smbclient.
/// </summary>
public sealed class SystemPackagesContainerTests
{
    const string Debian = "docker.io/library/debian:stable";
    const string DebianOld = "docker.io/library/debian:oldstable";
    const string Ubuntu = "docker.io/library/ubuntu:24.04";
    const string Arch = "docker.io/library/archlinux:latest";
    const string Fedora = "registry.fedoraproject.org/fedora:latest";
    const string Tumbleweed = "registry.opensuse.org/opensuse/tumbleweed:latest";
    const string Leap = "registry.opensuse.org/opensuse/leap:latest";

    static bool Enabled =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("EXPLORER3000_CONTAINER_TESTS") == "1" && File.Exists("/usr/bin/podman");

    static (int Code, string Output) Podman(string? stdin, params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/podman") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEndAsync();
        if (stdin != null) p.StandardInput.Write(stdin);
        p.StandardInput.Close();
        if (!p.WaitForExit(TimeSpan.FromMinutes(20)))
        {
            p.Kill(entireProcessTree: true);
            return (-1, "przekroczony czas: " + string.Join(' ', args));
        }
        return (p.ExitCode, output.Result + err.Result);
    }

    static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";
    static string Line(IEnumerable<string> command) => string.Join(' ', command.Select(Quote));

    /// <summary>Kontener (usuwany po teście). Z systemd: obraz z przygotowanym systemd, bez Samby.</summary>
    sealed class Box : IDisposable
    {
        readonly string _name = "e3k-pakiety-" + Guid.NewGuid().ToString("N")[..10];

        Box(string[] options, string image, params string[] command)
        {
            var (code, output) = Podman(null, ["run", "-d", "--rm", "--systemd=always", "--name", _name, .. options, image, .. command]);
            Assert.True(code == 0, output);
        }

        public static Box Plain(string image, params string[] options) => new Box(options, image, "sleep", "3600").Prepared(image);

        /// <summary>openSUSE: repozytoria z głównego serwera, zanim test uruchomi polecenia programu.</summary>
        Box Prepared(string image)
        {
            if (image is Tumbleweed or Leap) Ok(ZypperSetup.MainServer);
            return this;
        }

        /// <summary>Adres w sieci podmana.</summary>
        public string Address => Podman(null, "inspect", "-f", "{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}", _name).Output.Trim();

        public static Box Systemd(string image, params string[] options)
        {
            var tag = "localhost/e3k-test-systemd:" + image.Split('/')[^1].Replace(':', '-');
            if (Podman(null, "image", "exists", tag).Code != 0)
            {
                var dir = Path.Combine(Path.GetTempPath(), "e3k-img-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(dir);
                try
                {
                    var prepare = image is Debian or DebianOld or Ubuntu
                        ? "apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y systemd systemd-sysv"
                        : image == Arch ? "pacman -Syu --noconfirm" // jak zainstalowany system: baza pakietów na miejscu
                        : image == Fedora ? "dnf install -y systemd util-linux"
                        : ZypperSetup.Install + "systemd util-linux" + ZypperSetup.Retry;
                    File.WriteAllText(Path.Combine(dir, "Containerfile"), $"FROM {image}\nRUN {prepare}\nCMD [\"/usr/lib/systemd/systemd\"]\n");
                    var (code, output) = Podman(null, "build", "-t", tag, dir);
                    Assert.True(code == 0, output);
                }
                finally { Directory.Delete(dir, recursive: true); }
            }
            var box = new Box(options, tag);
            box.Ok("for i in $(seq 60); do s=$(systemctl is-system-running 2>/dev/null); case $s in running|degraded) exit 0;; esac; sleep 1; done; exit 1");
            return box.Prepared(image); // obraz mógł powstać wcześniej, z domyślnymi repozytoriami
        }

        public (int Code, string Output) Sh(string script, string? stdin = null) =>
            Podman(stdin, "exec", "-i", _name, "bash", "-c", script);

        public string Ok(string script, string? stdin = null)
        {
            var (code, output) = Sh(script, stdin);
            Assert.True(code == 0, $"[{script}] kod {code}:\n{output}");
            return output.Trim();
        }

        /// <summary>Jak pkexec: root z wyczyszczonym środowiskiem, lista argumentów.</summary>
        public (int Code, string Output) Root(string[] command, string? stdin = null) =>
            Podman(stdin, ["exec", "-i", _name, "env", "-i", "HOME=/root", "USER=root", "PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin", .. command]);

        public void Root0(string[] command, string? stdin = null)
        {
            var (code, output) = Root(command, stdin);
            Assert.True(UpdateCommands.Succeeded(command[0], code), $"kod {code}:\n{output}"); // jak w programie
        }

        public bool Exists(string path) => Sh("test -e " + Quote(path)).Code == 0;

        /// <summary>Jako tester. <paramref name="staleSession"/>: sesja sprzed dopisania do grupy.</summary>
        public (int Code, string Output) AsTester(string script, bool staleSession = false) =>
            Sh($"setpriv --reuid=$(id -u tester) --regid=$(id -g tester) {(staleSession ? "--clear-groups" : "--init-groups")} " +
               $"env HOME=/home/tester USER=tester bash -c {Quote(script)}");

        public void Dispose() => Podman(null, "rm", "-f", "-t", "0", _name);
    }

    // ---------------------------------------------------------- nazwy pakietów i instalacja

    static readonly SystemPackage[] All =
    [
        SystemPackages.Plocate, SystemPackages.SevenZip, SystemPackages.Attr, SystemPackages.ExifTool, SystemPackages.GHex,
        SystemPackages.Meld, SystemPackages.SecretTool, SystemPackages.Samba, SystemPackages.Sshfs, SystemPackages.OpenSshClient,
        SystemPackages.Cron, SystemPackages.Fuse2, SystemPackages.RemminaRdp, SystemPackages.RemminaVnc, SystemPackages.FreeRdp,
        SystemPackages.TigerVnc, SystemPackages.GVncViewer, SystemPackages.Pkexec,
    ];

    static string Refresh(PackageFamily f) => f switch
    {
        PackageFamily.Apt => "apt-get update -qq >/dev/null",
        PackageFamily.Pacman => "pacman -Sy --noconfirm >/dev/null", // obraz bez bazy repozytoriów; tu niczego jeszcze nie instalujemy
        PackageFamily.Dnf => "dnf -q makecache >/dev/null",
        _ => ZypperSetup.Refresh + ZypperSetup.Retry,
    };

    [Theory]
    [InlineData(Debian, PackageFamily.Apt)]
    [InlineData(DebianOld, PackageFamily.Apt)]
    [InlineData(Ubuntu, PackageFamily.Apt)]
    [InlineData(Arch, PackageFamily.Pacman)]
    [InlineData(Fedora, PackageFamily.Dnf)]
    [InlineData(Tumbleweed, PackageFamily.Zypper)]
    [InlineData(Leap, PackageFamily.Zypper)]
    public void Packages_NamesInRepositories_AndInstall_InContainer(string image, PackageFamily family)
    {
        if (!Enabled) return;
        using var box = Box.Plain(image);
        Assert.Equal(family, SystemPackages.Detect(box.Exists, box.Ok("cat /etc/os-release")));
        box.Ok(Refresh(family));

        var missing = new List<string>();
        foreach (var name in All.SelectMany(p => p.Name(family).Split(' ')).Where(n => n.Length > 0).Distinct())
        {
            // Debian 13 i Ubuntu 24.04: libfuse2 to pakiet wirtualny (libfuse2t64), freerdp3 nie ma w Debianie 12.
            if (family == PackageFamily.Apt && name is "libfuse2" or "freerdp3-x11") continue;
            var q = SystemPackages.AvailabilityQuery(family, name)!.Value;
            var (code, output) = box.Root([q.Program, .. q.Args]);
            if (!SystemPackages.IsAvailable(family, name, code, output)) missing.Add($"{name} ({code}: {output.Trim()})");
        }
        Assert.True(missing.Count == 0, "brak w repozytorium: " + string.Join("; ", missing));
        var bogus = SystemPackages.AvailabilityQuery(family, "nie-ma-takiego-pakietu-e3k")!.Value;
        var none = box.Root([bogus.Program, .. bogus.Args]);
        Assert.False(SystemPackages.IsAvailable(family, "nie-ma-takiego-pakietu-e3k", none.Code, none.Output), none.Output);

        // Instalacja i drugi raz (już zainstalowane): programy, których szuka Explorer3000.
        if (family == PackageFamily.Pacman) box.Ok("pacman -Su --noconfirm >/dev/null");
        SystemPackage[] install =
        [
            SystemPackages.Plocate, SystemPackages.SevenZip, SystemPackages.Attr, SystemPackages.ExifTool,
            SystemPackages.SecretTool, SystemPackages.Sshfs, SystemPackages.OpenSshClient,
        ];
        var command = SystemPackages.InstallCommand(family, install.SelectMany(p => p.Name(family).Split(' ')).ToArray(), box.Exists)!;
        var env = family == PackageFamily.Apt ? new[] { "env", "DEBIAN_FRONTEND=noninteractive" } : [];
        box.Root0([.. env, .. command]);
        box.Root0([.. env, .. command]);
        box.Ok("set -e; for p in plocate getfattr secret-tool sshfs ssh-keygen; do command -v $p >/dev/null || { echo brak $p; exit 1; }; done; " +
               "command -v 7z >/dev/null || command -v 7zz >/dev/null; command -v exiftool >/dev/null || test -x /usr/bin/vendor_perl/exiftool");
    }

    [Fact]
    public void Pacman_StaleDatabase_SaysUpdateFirst_InContainer()
    {
        if (!Enabled) return;
        using var box = Box.Plain(Arch);
        // Baza sprzed pół roku, a serwery lustrzane bieżące: plików już nie ma (404) albo zależności nie pasują.
        box.Ok("cp /etc/pacman.d/mirrorlist /tmp/ml; echo 'Server = https://archive.archlinux.org/repos/2025/06/01/$repo/os/$arch' > /etc/pacman.d/mirrorlist; " +
               "pacman -Syy --noconfirm >/dev/null; cp /tmp/ml /etc/pacman.d/mirrorlist; useradd -m tester");
        var zip = box.Root(SystemPackages.InstallCommand(PackageFamily.Pacman, ["7zip"])!);
        Assert.NotEqual(0, zip.Code);
        Assert.True(SystemPackages.PacmanOutOfDate(zip.Output), zip.Output);
        var samba = box.Root(SambaSetup.FixCommand("tester", PackageFamily.Pacman, false));
        Assert.Equal(SambaSetup.InstallFailedExit, samba.Code);
        Assert.True(SystemPackages.PacmanOutOfDate(samba.Output), samba.Output);
        Assert.False(box.Exists("/etc/samba/smb.conf"));
    }

    [Theory]
    [InlineData(Fedora, PackageFamily.Ostree)]
    [InlineData(Debian, PackageFamily.Unknown)]
    public void Samba_WithoutPackageManager_ChangesNothing_InContainer(string image, PackageFamily family)
    {
        if (!Enabled) return;
        using var box = Box.Plain(image);
        box.Ok("useradd -m tester");
        var r = box.Root(SambaSetup.FixCommand("tester", family, false));
        Assert.Equal(SambaSetup.NoPackageManagerExit, r.Code);
        box.Ok("! command -v net && ! getent group sambashare && ! test -e /var/lib/samba/usershares");
    }

    // ---------------------------------------------------------- Samba od czystego systemu

    static void Tester(Box box) =>
        box.Ok("useradd -m tester && mkdir -p /home/tester/Udost && echo tresc > /home/tester/Udost/plik.txt && chown -R tester: /home/tester && chmod 755 /home/tester");

    static void InstallClient(Box box, PackageFamily family) => box.Ok(family switch
    {
        PackageFamily.Apt => "DEBIAN_FRONTEND=noninteractive apt-get install -y -qq smbclient >/dev/null",
        PackageFamily.Dnf => "dnf install -y -q samba-client >/dev/null",
        _ => "command -v smbclient",
    });

    static string Service(PackageFamily family) => family == PackageFamily.Apt ? "smbd" : "smb";

    static string Group(Box box) => box.Ok("stat -c %G " + SambaSetup.UsershareDir);

    static void CheckReady(Box box, PackageFamily family)
    {
        box.Ok("testparm -s >/dev/null 2>&1");
        Assert.NotEqual("0", box.Ok("testparm -s --parameter-name='usershare max shares' 2>/dev/null"));
        box.Ok("systemctl is-active " + Service(family));
        Assert.Equal("1770", box.Ok("stat -c %a " + SambaSetup.UsershareDir));
        Assert.True(SambaSetup.IsUsershareGroup(Group(box)), Group(box));
        box.Ok($"id -nG tester | tr ' ' '\\n' | grep -qx {Group(box)}");
    }

    /// <summary>Samba nie dopuszcza gości: ani udziału „dla gości”, ani logowania nieznaną nazwą jako gość.</summary>
    static void CheckNoGuests(Box box)
    {
        box.Ok("! grep -qi guest /etc/samba/smb.conf");
        Assert.Equal("No", box.Ok("testparm -s --parameter-name='usershare allow guests' 2>/dev/null"));
        Assert.Equal("Never", box.Ok("testparm -s --parameter-name='map to guest' 2>/dev/null"));
    }

    /// <summary>Udział jak w SambaShares: sesja jeszcze bez grupy, więc polecenie przez sg albo newgrp.</summary>
    static (int Code, string Output) AddShare(Box box, string name, bool guest)
    {
        var net = $"net usershare add {name} /home/tester/Udost 'Explorer3000 test' 'Everyone:{(guest ? "R" : "F")}' guest_ok={(guest ? "y" : "n")}";
        var (program, args) = SambaSetup.AsGroup(Group(box), net, box.Exists)!.Value;
        return box.AsTester(Line([program, .. args]), staleSession: true);
    }

    static (int Code, string Output) Client(Box box, string share, string user, string password) =>
        box.Sh($"PASSWD={Quote(password)} smbclient //127.0.0.1/{share} -U {Quote(user)} -c ls 2>&1");

    const string Password = "Tajne hasło 1'\"$(x);";

    [Theory]
    [InlineData(Debian, PackageFamily.Apt)]
    [InlineData(Ubuntu, PackageFamily.Apt)]
    [InlineData(Arch, PackageFamily.Pacman)]
    [InlineData(Fedora, PackageFamily.Dnf)]
    [InlineData(Tumbleweed, PackageFamily.Zypper)]
    [InlineData(Leap, PackageFamily.Zypper)]
    public void Samba_CleanSystemToWorkingShare_InContainer(string image, PackageFamily family)
    {
        if (!Enabled) return;
        using var box = Box.Systemd(image);
        box.Ok("! command -v net && ! test -e /usr/sbin/smbd && ! test -e /usr/bin/smbd");
        Tester(box);

        box.Root0(SambaSetup.FixCommand("tester", family, false));
        CheckReady(box, family);
        // Arch: smb.conf tworzy program - bez wiedzy użytkownika bez gości (inne dystrybucje mają plik z pakietu).
        if (family == PackageFamily.Pacman) CheckNoGuests(box);
        var add = AddShare(box, "e3k", guest: false);
        Assert.True(add.Code == 0, add.Output);

        // Kreator logowania z inną nazwą niż konto: klient loguje się nią i widzi plik.
        box.Root0(SambaSetup.SetupCommand("tester", family, "udzialy", disconnect: true), Password + "\n");
        InstallClient(box, family);
        var ls = Client(box, "e3k", "udzialy", Password);
        Assert.True(ls.Code == 0 && ls.Output.Contains("plik.txt"), ls.Output);
        Assert.NotEqual(0, Client(box, "e3k", "udzialy", "zle haslo").Code);

        // Drugie uruchomienie: pliki bez zmian, bez podwójnych wpisów, udział działa.
        const string State = "sha256sum /etc/samba/smb.conf /etc/samba/explorer3000-users.map";
        var before = box.Ok(State);
        box.Root0(SambaSetup.FixCommand("tester", family, false));
        box.Root0(SambaSetup.SetupCommand("tester", family, "udzialy", disconnect: false), Password + "\n");
        Assert.Equal(before, box.Ok(State));
        if (family == PackageFamily.Pacman) CheckNoGuests(box); // kreator logowania i druga naprawa też bez gości
        Assert.True(int.Parse(box.Ok("grep -ci '^[[:space:]]*usershare max shares' /etc/samba/smb.conf || true")) <= 1);
        Assert.Equal("tester = udzialy", box.Ok("cat /etc/samba/explorer3000-users.map"));
        Assert.Equal("1", box.Ok("grep -ci '^[[:space:]]*username map' /etc/samba/smb.conf"));
        box.Ok("! ls /etc/samba/smb.conf.?????? /etc/samba/explorer3000-users.map.?????? 2>/dev/null"); // bez plików tymczasowych
        CheckReady(box, family);
        ls = Client(box, "e3k", "udzialy", Password);
        Assert.True(ls.Code == 0, ls.Output);

        // Udział dla gości: gdy system na niego nie pozwala, błąd rozpoznawany przez program i naprawa z gośćmi.
        var guest = AddShare(box, "goscie", guest: true);
        if (family == PackageFamily.Pacman) Assert.NotEqual(0, guest.Code);
        if (guest.Code != 0) Assert.Contains("usershare allow guests", guest.Output);
        box.Root0(SambaSetup.FixCommand("tester", family, true));
        guest = AddShare(box, "goscie", guest: true);
        Assert.True(guest.Code == 0, guest.Output);
        var anonymous = box.Sh("smbclient //127.0.0.1/goscie -N -c ls 2>&1");
        Assert.True(anonymous.Code == 0 && anonymous.Output.Contains("plik.txt"), anonymous.Output);
        var stranger = Client(box, "goscie", "ktos-obcy", "cokolwiek"); // tak łączy się Windows: ze swoją nazwą
        Assert.True(stranger.Code == 0, stranger.Output);
        CheckReady(box, family);
    }

    /// <summary>Arch bez smb.conf, a pierwszy udział jest „dla gości” (GUEST=1): plik powstaje od razu z gośćmi.</summary>
    [Fact]
    public void Samba_Arch_GuestShareAskedFor_NewConfAllowsGuests_InContainer()
    {
        if (!Enabled) return;
        using var box = Box.Systemd(Arch);
        Tester(box);
        box.Ok("! test -e /etc/samba/smb.conf");
        box.Root0(SambaSetup.FixCommand("tester", PackageFamily.Pacman, true));
        CheckReady(box, PackageFamily.Pacman);
        Assert.Equal("Yes", box.Ok("testparm -s --parameter-name='usershare allow guests' 2>/dev/null"));
        Assert.Equal("Bad User", box.Ok("testparm -s --parameter-name='map to guest' 2>/dev/null"));
        var guest = AddShare(box, "goscie", guest: true);
        Assert.True(guest.Code == 0, guest.Output);
        var anonymous = box.Sh("smbclient //127.0.0.1/goscie -N -c ls 2>&1");
        Assert.True(anonymous.Code == 0 && anonymous.Output.Contains("plik.txt"), anonymous.Output);
    }

    /// <summary>Plik, który już jest (także utworzony przez dawniejszą wersję, z gośćmi), nie zmienia się po cichu.</summary>
    [Fact]
    public void Samba_Arch_ExistingConfKeptAsIs_InContainer()
    {
        if (!Enabled) return;
        using var box = Box.Systemd(Arch);
        Tester(box);
        box.Ok("pacman -S --needed --noconfirm samba >/dev/null && mkdir -p /etc/samba && " +
               "printf '%s\\n' '# Created by Explorer3000 (the samba package ships no smb.conf).' '[global]' '   workgroup = WORKGROUP' " +
               "'   server role = standalone server' '   map to guest = Bad User' '   load printers = no' '   disable spoolss = yes' " +
               "'   usershare allow guests = yes' '   usershare max shares = 100' > /etc/samba/smb.conf");
        var before = box.Ok("cat /etc/samba/smb.conf");
        box.Root0(SambaSetup.FixCommand("tester", PackageFamily.Pacman, false));
        Assert.Equal(before, box.Ok("cat /etc/samba/smb.conf"));
        box.Ok("! test -e /etc/samba/smb.conf.explorer3000-kopia");
    }

    // ---------------------------------------------------------- istniejący smb.conf użytkownika

    const string OwnConf = """
        # moja konfiguracja - nie ruszać
        [global]
           workgroup = DOMEK
           server string = Komputer Ali
           usershare max shares = 0
           log level = 1

        [muzyka]
           path = /srv/muzyka
           read only = yes
           comment = Płyty
        """;

    static string Install(PackageFamily family) => family switch
    {
        PackageFamily.Apt => "DEBIAN_FRONTEND=noninteractive apt-get install -y -qq samba >/dev/null",
        PackageFamily.Pacman => "pacman -S --needed --noconfirm samba >/dev/null",
        PackageFamily.Dnf => "dnf install -y -q samba samba-usershares >/dev/null",
        _ => ZypperSetup.Install + "samba" + ZypperSetup.Retry,
    };

    [Theory]
    [InlineData(Debian, PackageFamily.Apt)]
    [InlineData(Arch, PackageFamily.Pacman)]
    [InlineData(Fedora, PackageFamily.Dnf)]
    [InlineData(Tumbleweed, PackageFamily.Zypper)]
    public void Samba_OwnConfigSurvives_InContainer(string image, PackageFamily family)
    {
        if (!Enabled) return;
        using var box = Box.Systemd(image);
        Tester(box);
        box.Ok(Install(family));
        box.Ok("mkdir -p /etc/samba /srv/muzyka; cat > /etc/samba/smb.conf", OwnConf.Replace("log level = 1", "log level = 1\n   username map = /etc/samba/moje.map") + "\n");
        // Własne wpisy w pliku map, bez nowej linii na końcu. Twarde dowiązania wskazują stare pliki: po zapisie
        // „w miejscu” pokazałyby nową treść.
        box.Ok("chmod 640 /etc/samba/smb.conf; cp -p /etc/samba/smb.conf /root/smb.orig; ln /etc/samba/smb.conf /root/smb.hard; " +
               "printf 'ala = Alicja\\nroot = admin' > /etc/samba/moje.map; ln /etc/samba/moje.map /root/map.hard");

        box.Root0(SambaSetup.SetupCommand("tester", family, "udzialy", disconnect: false), "haslo-haslo\n");

        // Zmieniony tylko ten jeden wiersz; reszta pliku (komentarze, udział, kolejność) bez zmian.
        var original = box.Ok("cat /root/smb.orig");
        Assert.Contains("usershare max shares = 0", original);
        Assert.Equal(original.Replace("usershare max shares = 0", "usershare max shares = 100"), box.Ok("cat /etc/samba/smb.conf"));
        box.Ok("testparm -s 2>/dev/null | grep -qx '\\[muzyka\\]'");
        Assert.Equal("640", box.Ok("stat -c %a /etc/samba/smb.conf"));
        Assert.Equal(original, box.Ok("cat /root/smb.hard"));
        Assert.Equal(original, box.Ok("cat /etc/samba/smb.conf.explorer3000-kopia"));
        Assert.Equal("ala = Alicja\nroot = admin\ntester = udzialy", box.Ok("cat /etc/samba/moje.map"));
        Assert.Equal("ala = Alicja\nroot = admin", box.Ok("cat /root/map.hard"));
        CheckReady(box, family);

        // Zmiana nazwy z powrotem na konto: znika tylko nasz wiersz.
        box.Root0(SambaSetup.SetupCommand("tester", family, "tester", disconnect: false), "haslo-haslo\n");
        Assert.Equal("ala = Alicja\nroot = admin", box.Ok("cat /etc/samba/moje.map"));

        // Cudze konto jako nazwa logowania: odmowa.
        Assert.Equal(SambaSetup.LoginTakenExit, box.Root(SambaSetup.SetupCommand("tester", family, "root", false), "haslo-haslo\n").Code);

        // smb.conf jako dowiązanie zostaje dowiązaniem; bez sekcji [global] sekcja powstaje na górze.
        box.Ok("printf '[muzyka]\\n   path = /srv/muzyka\\n' > /etc/samba/wlasny.conf; ln -sf wlasny.conf /etc/samba/smb.conf");
        box.Root0(SambaSetup.FixCommand("tester", family, false));
        Assert.Equal("wlasny.conf", box.Ok("readlink /etc/samba/smb.conf"));
        box.Ok("testparm -s 2>/dev/null | grep -qx '\\[muzyka\\]'");
        Assert.NotEqual("0", box.Ok("testparm -s --parameter-name='usershare max shares' 2>/dev/null"));
    }

    // ---------------------------------------------------------- komendy do terminala

    [Fact]
    public void Samba_CommandsForTerminal_ArchWithoutGuests_InContainer()
    {
        if (!Enabled) return;
        using var box = Box.Systemd(Arch);
        Tester(box);
        box.Ok("cat > /tmp/komendy", SambaSetup.FixCommands(PackageFamily.Pacman, "tester", null, guest: false, selinux: false) + "\n");
        box.Ok("yes | bash -c 'sudo() { \"$@\"; }; set -e; source /tmp/komendy'");
        CheckReady(box, PackageFamily.Pacman);
        CheckNoGuests(box);
        var add = AddShare(box, "e3k", guest: false);
        Assert.True(add.Code == 0, add.Output);
        Assert.NotEqual(0, AddShare(box, "goscie", guest: true).Code);
    }

    [Theory]
    [InlineData(Debian, PackageFamily.Apt, "bash")]
    [InlineData(Arch, PackageFamily.Pacman, "bash")]
    [InlineData(Arch, PackageFamily.Pacman, "fish")]
    [InlineData(Fedora, PackageFamily.Dnf, "bash")]
    [InlineData(Tumbleweed, PackageFamily.Zypper, "bash")]
    public void Samba_CommandsForTerminal_Work_InContainer(string image, PackageFamily family, string shell)
    {
        if (!Enabled) return;
        using var box = Box.Systemd(image);
        Tester(box);
        if (shell == "fish") box.Ok("pacman -S --needed --noconfirm fish >/dev/null");
        box.Ok("cat > /tmp/komendy", SambaSetup.FixCommands(family, "tester", null, guest: true, selinux: false) + "\n");
        // Użytkownik potwierdza pytania menedżera pakietów; „sudo” to tu samo polecenie (jesteśmy rootem).
        // zypper bez terminala nie czyta odpowiedzi, więc dostaje --non-interactive. 106: Samba jest, pominięte inne repozytorium.
        box.Ok(shell == "fish"
            ? "yes | fish -c 'function sudo; command $argv; end; source /tmp/komendy'"
            : "yes | bash -c 'sudo() { if [ \"$1\" = zypper ]; then shift; zypper --non-interactive \"$@\" || [ $? = 106 ]; else \"$@\"; fi; }; set -e; source /tmp/komendy'");
        CheckReady(box, family);
        var add = AddShare(box, "goscie", guest: true);
        Assert.True(add.Code == 0, add.Output);
    }

    // ---------------------------------------------------------- firewalld

    [Theory]
    [InlineData(Fedora, "bash")]
    [InlineData(Fedora, "fish")]
    [InlineData(Tumbleweed, "bash")]
    [InlineData(Leap, "bash")]
    public void Firewalld_Commands_OpenSharePortsForLanOnly_InContainer(string image, string shell)
    {
        if (!Enabled) return;
        var network = "e3k-zapora-" + Guid.NewGuid().ToString("N")[..8];
        var (created, message) = Podman(null, "network", "create", network);
        Assert.True(created == 0, message);
        try
        {
            using var server = Box.Systemd(image, "--network", network, "--cap-add=NET_ADMIN,NET_RAW");
            using var client = Box.Plain(Debian, "--network", network);
            server.Ok(image == Fedora ? "dnf install -y -q firewalld python3 fish >/dev/null" : ZypperSetup.Install + "firewalld python3" + ZypperSetup.Retry);

            var check = ShareEdit.FirewalldCheck;
            Assert.NotEqual(0, server.Root([check.Program, .. check.Args]).Code);
            server.Ok("systemctl start firewalld && firewall-cmd --state");
            Assert.Equal(0, server.Root([check.Program, .. check.Args]).Code);

            var share = new SharedFolder { Protocol = ShareProtocol.Ftps, Name = "e3k", Path = "/srv" };
            int control = share.EffectivePort, data = FtpsShareServer.PassiveFirst + 50, outside = FtpsShareServer.PassiveLast + 1;
            foreach (var port in new[] { control, data, outside })
                server.Ok($"systemd-run -q --unit=nasluch{port} python3 -m http.server {port}");
            server.Ok($"for i in $(seq 50); do (exec 3<>/dev/tcp/127.0.0.1/{outside}) 2>/dev/null && exit 0; sleep 0.2; done; exit 1");
            var ip = server.Address;
            bool Open(int port) => client.Sh($"timeout 3 bash -c 'exec 3<>/dev/tcp/{ip}/{port}'").Code == 0;
            Assert.False(Open(control));

            void Run(string lanAddress)
            {
                var commands = ShareEdit.FirewalldCommand(ShareEdit.Ports(share), [new LanAddress(System.Net.IPAddress.Parse(lanAddress), "eth0", true)]);
                server.Ok("cat > /tmp/komendy", commands + "\n");
                server.Ok(shell == "fish"
                    ? "fish -c 'function sudo; command $argv; end; source /tmp/komendy'"
                    : "bash -c 'sudo() { \"$@\"; }; set -e; source /tmp/komendy'");
            }

            Run("192.168.1.10"); // inna sieć niż klienta: nadal zamknięte
            Assert.False(Open(control));

            Run(ip);
            Assert.True(Open(control), server.Ok("firewall-cmd --list-all"));
            Assert.True(Open(data));
            Assert.False(Open(outside));
            Assert.Contains($"port=\"{control}\"", server.Ok("firewall-cmd --permanent --list-rich-rules"));

            // Stały wpis przetrwa przeładowanie; drugie wklejenie tych samych komend nie jest błędem.
            server.Ok("firewall-cmd --reload");
            Assert.True(Open(control));
            Run(ip);
            Assert.True(Open(data));
        }
        finally { Podman(null, "network", "rm", "-f", network); }
    }
}
