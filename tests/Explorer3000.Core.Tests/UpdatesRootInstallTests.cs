using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Instalacja aktualizacji jako root (pkexec): polecenia dnf / zypper i skrypt podmiany folderu tar.gz należącego do roota.
/// Skrypt działa tu jako zwykły użytkownik na folderach tymczasowych - pkexec tylko podnosi uprawnienia.
/// Polecenia RPM sprawdza też test w kontenerach (Fedora / AlmaLinux / openSUSE), włączany zmienną
/// EXPLORER3000_CONTAINER_TESTS=1 (podman, sieć, kilka minut).
/// </summary>
public sealed class UpdatesRootInstallTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-rootinst-" + Guid.NewGuid().ToString("N")[..8]);

    public UpdatesRootInstallTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void RpmInstall_Dnf_SameCommandForUpgradeAndDowngrade()
    {
        Assert.Equal(new[] { "/usr/bin/dnf", "install", "-y", "/tmp/a.rpm" }, UpdateCommands.RpmInstall(UpdateCommands.Dnf, "/tmp/a.rpm", false));
        Assert.Equal(new[] { "/usr/bin/dnf", "install", "-y", "/tmp/a.rpm" }, UpdateCommands.RpmInstall(UpdateCommands.Dnf, "/tmp/a.rpm", true));
    }

    [Fact]
    public void RpmInstall_Zypper_AllowsUnsignedAndOldPackage()
    {
        Assert.Equal(new[] { "/usr/bin/zypper", "--non-interactive", "install", "--allow-unsigned-rpm", "/tmp/a.rpm" },
            UpdateCommands.RpmInstall(UpdateCommands.Zypper, "/tmp/a.rpm", false));
        Assert.Contains("--oldpackage", UpdateCommands.RpmInstall(UpdateCommands.Zypper, "/tmp/a.rpm", true));
    }

    [Fact]
    public void RpmInstall_RejectsRelativePathAndUnknownTool()
    {
        Assert.Throws<ArgumentException>(() => UpdateCommands.RpmInstall(UpdateCommands.Dnf, "a.rpm", false));
        Assert.Throws<ArgumentException>(() => UpdateCommands.RpmInstall("dnf", "/tmp/a.rpm", false));
    }

    // --- skrypt podmiany folderu (tar.gz w folderze roota) ---

    string App(string marker)
    {
        var app = Path.Combine(_dir, "opt", "explorer3000");
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(app, "explorer3000"), marker);
        File.WriteAllText(Path.Combine(app, "LICENSE"), "MIT");
        File.WriteAllText(Path.Combine(app, "explorer3000.desktop"), "[Desktop Entry]");
        return app;
    }

    string Archive(string marker, bool complete = true)
    {
        var src = Path.Combine(_dir, "pack-" + marker, "explorer3000");
        Directory.CreateDirectory(Path.Combine(src, "portal"));
        File.WriteAllText(Path.Combine(src, "explorer3000"), marker);
        // Układ z build-linux.sh (spec RPM instaluje każdy z tych plików).
        File.WriteAllText(Path.Combine(src, "portal", "explorer3000.portal"), marker);
        File.WriteAllText(Path.Combine(src, "portal", "org.freedesktop.impl.portal.desktop.explorer3000.service"), marker);
        File.WriteAllText(Path.Combine(src, "explorer3000.png"), marker);
        if (OperatingSystem.IsLinux()) File.Copy(Path.Combine(RepoRoot(), "packaging", "linux", "after-update.sh"), Path.Combine(src, "after-update.sh"), overwrite: true); // z prawem wykonywania
        if (complete)
        {
            File.WriteAllText(Path.Combine(src, "LICENSE"), "MIT");
            File.WriteAllText(Path.Combine(src, "explorer3000.desktop"), "[Desktop Entry]");
        }
        var archive = Path.Combine(_dir, $"Explorer3000-{marker}-linux-x64.tar.gz");
        using var fs = File.Create(archive);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        TarFile.CreateFromDirectory(src, gz, includeBaseDirectory: true);
        return archive;
    }

    static string Sum(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();

    static int Script(params string[] args)
    {
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-c", UpdateCommands.SystemTarballScript, "sh" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode;
    }

    [Fact]
    public void SystemTarball_ReplacesFolderAndCleansUp()
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = App("old");
        File.WriteAllText(Path.Combine(app, "stary-plik"), "x");
        var fresh = Archive("new");
        Assert.Equal(0, Script(fresh, app, Sum(fresh)));

        Assert.Equal("new", File.ReadAllText(Path.Combine(app, "explorer3000")));
        Assert.True(File.Exists(Path.Combine(app, "portal", "explorer3000.portal")));
        Assert.False(File.Exists(Path.Combine(app, "stary-plik"))); // cały folder z archiwum, nie dopisanie
        Assert.True((File.GetUnixFileMode(Path.Combine(app, "explorer3000")) & UnixFileMode.OtherExecute) != 0);
        Assert.Equal(new[] { "explorer3000" }, Directory.GetFileSystemEntries(Path.GetDirectoryName(app)!).Select(Path.GetFileName));
    }

    [Fact]
    public void SystemTarball_IncompleteArchive_KeepsOldVersion()
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = App("old");
        var bad = Archive("bad", complete: false);
        Assert.Equal(3, Script(bad, app, Sum(bad)));
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "explorer3000")));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(app)!)); // bez .explorer3000-update
    }

    [Fact]
    public void SystemTarball_RejectsRelativeOrMissingPaths()
    {
        if (!OperatingSystem.IsLinux()) return;
        var app = App("old");
        var archive = Archive("new");
        Assert.Equal(2, Script(Path.GetFileName(archive), app, Sum(archive)));
        Assert.Equal(2, Script(archive, "opt/explorer3000", Sum(archive)));
        Assert.Equal(2, Script(archive, Path.Combine(_dir, "nie-ma"), Sum(archive)));
        Assert.Equal(2, Script(archive, app, "nie-suma"));
        Assert.Equal("old", File.ReadAllText(Path.Combine(app, "explorer3000")));
    }

    // --- RPM w kontenerach: pakiety z prawdziwego specu, polecenia z UpdateCommands ---

    static bool ContainerTests =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("EXPLORER3000_CONTAINER_TESTS") == "1" && File.Exists("/usr/bin/podman");

    static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "packaging", "rpm", "build-rpm.sh"))) d = d.Parent;
        return d!.FullName;
    }

    static (int Code, string Output) Podman(string image, string files, string script, bool mountRepo = false)
    {
        var psi = new ProcessStartInfo("/usr/bin/podman") { RedirectStandardOutput = true, RedirectStandardError = true };
        var mounts = mountRepo
            ? new[] { "-v", $"{RepoRoot()}/packaging:/repo/packaging:ro,Z", "-v", $"{RepoRoot()}/Assets:/repo/Assets:ro,Z", "-v", $"{RepoRoot()}/LICENSE:/repo/LICENSE:ro,Z" }
            : new[] { "-v", $"{RepoRoot()}/packaging:/src/packaging:ro,Z" };
        foreach (var a in new[] { "run", "--rm", "-v", $"{files}:/r:Z" }.Concat(mounts).Concat(new[] { image, "bash", "-c", script }))
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o + err.Result);
    }

    // Program otwarty w czasie aktualizacji: pakiet ma o tym powiedzieć, bo stary proces z podmienionym plikiem zaczyna
    // zawodzić. Udaje go bash pod nazwą programu, a znak D jest w wyniku tylko wtedy, gdy komunikat się pojawił.
    const string OpenProgram = "install -m755 /bin/bash /opt/explorer3000/explorer3000; (/opt/explorer3000/explorer3000 -c 'sleep 900; :' >/dev/null 2>&1 &); sleep 1; ";
    const string OldVersionNote = "Explorer3000 is still running the old version";

    static string Noted(string log, string mark) => $"if grep -q '{OldVersionNote}' {log}; then echo {mark}=note; else echo {mark}=silent; fi; ";

    [Fact]
    public void AptInstall_DowngradeFlagAndNoOptionsFromPackages()
    {
        Assert.Equal(new[] { "/usr/bin/apt", "install", "-y", "/tmp/a.deb" }, UpdateCommands.AptInstall("/usr/bin/apt", new[] { "/tmp/a.deb" }, false));
        Assert.Equal(new[] { "/usr/bin/apt", "install", "-y", "--allow-downgrades", "/tmp/a.deb" }, UpdateCommands.AptInstall("/usr/bin/apt", new[] { "/tmp/a.deb" }, true));
        Assert.Throws<ArgumentException>(() => UpdateCommands.AptInstall("/usr/bin/apt", new[] { "-o=APT::Foo" }, false));
    }

    /// <summary>Dwie wersje .deb z prawdziwego build-deb.sh (w kontenerze Debiana) z archiwów w układzie wydania.</summary>
    string BuildDebs()
    {
        var debs = Path.Combine(_dir, "debs");
        Directory.CreateDirectory(debs);
        File.Copy(Archive("1.5.0-experimental.3"), Path.Combine(debs, "a3.tar.gz"));
        File.Copy(Archive("1.5.0-experimental.4"), Path.Combine(debs, "a4.tar.gz"));
        var (built, log) = Podman("docker.io/library/debian:stable", debs,
            "set -e; for v in 3 4; do mkdir -p /tmp/a$v; tar -xzf /r/a$v.tar.gz -C /tmp/a$v; " +
            "bash /repo/packaging/linux/build-deb.sh 1.5.0-experimental.$v /tmp/a$v/explorer3000 /r; done", mountRepo: true);
        Assert.True(built == 0, log);
        return debs;
    }

    [Theory]
    [InlineData("docker.io/library/debian:stable")]
    [InlineData("docker.io/library/debian:oldstable")]
    [InlineData("docker.io/library/ubuntu:24.04")]
    [InlineData("docker.io/library/ubuntu:rolling")]
    public void Deb_UpgradeAndDowngrade_InContainer(string image)
    {
        if (!ContainerTests) return;
        var debs = BuildDebs();
        string v3 = "/r/explorer3000_1.5.0-experimental.3_amd64.deb", v4 = "/r/explorer3000_1.5.0-experimental.4_amd64.deb";
        var (code, output) = Podman(image, debs, "set -e; export DEBIAN_FRONTEND=noninteractive; apt-get update -qq >/dev/null; " +
            Sh(UpdateCommands.AptInstall("/usr/bin/apt", new[] { v3 }, false)) + " >/tmp/a 2>&1; dpkg-query -W -f='A=${Version}\n' explorer3000; " + Noted("/tmp/a", "D") + OpenProgram +
            Sh(UpdateCommands.AptInstall("/usr/bin/apt", new[] { v4 }, false)) + " >/tmp/b 2>&1; dpkg-query -W -f='B=${Version}\n' explorer3000; " + Noted("/tmp/b", "E") +
            Sh(UpdateCommands.AptInstall("/usr/bin/apt", new[] { v3 }, true)) + " >/dev/null 2>&1; dpkg-query -W -f='C=${Version}\n' explorer3000; " +
            "cat /opt/explorer3000/explorer3000; echo; test -x /usr/bin/secret-tool && echo secret-tool-ok");
        Assert.True(code == 0, output);
        Assert.Contains("A=1.5.0~experimental.3", output);
        Assert.Contains("B=1.5.0~experimental.4", output);
        Assert.Contains("C=1.5.0~experimental.3", output);
        Assert.Contains("secret-tool-ok", output);
        Assert.Contains("D=silent", output); // pierwsza instalacja, nic nie działa
        Assert.Contains("E=note", output);
    }

    [Fact]
    public async Task Pacman_UpgradeAndDowngrade_InContainer()
    {
        if (!ContainerTests || !File.Exists("/usr/bin/makepkg")) return;
        var pkgs = Path.Combine(_dir, "pkgs");
        Directory.CreateDirectory(pkgs);
        var template = File.ReadAllText(Path.Combine(RepoRoot(), "packaging", "aur", "PKGBUILD.in"));
        foreach (var (exp, marker) in new[] { (3, "1.5.0-experimental.3"), (4, "1.5.0-experimental.4") })
        {
            var (pkg, error) = await PacmanPackage.BuildAsync(template, PacmanPackage.PkgVer(new Version(1, 5, 0), exp), Archive(marker), Path.Combine(_dir, "build" + exp));
            Assert.True(pkg != null, error);
            File.Copy(pkg!, Path.Combine(pkgs, $"v{exp}.pkg.tar.zst"));
        }

        var (code, output) = Podman("docker.io/library/archlinux:latest", pkgs, "set -e; pacman -Sy --noconfirm >/dev/null; " + // obraz bez bazy repozytoriów (zależności z core/extra)
            Sh(UpdateCommands.PacmanInstall("/r/v3.pkg.tar.zst")) + " >/tmp/a; pacman -Q explorer3000-bin | sed 's/^/A=/'; " + Noted("/tmp/a", "D") + OpenProgram +
            Sh(UpdateCommands.PacmanInstall("/r/v4.pkg.tar.zst")) + " >/tmp/b; pacman -Q explorer3000-bin | sed 's/^/B=/'; " + Noted("/tmp/b", "E") +
            Sh(UpdateCommands.PacmanInstall("/r/v3.pkg.tar.zst")) + " >/dev/null 2>&1; pacman -Q explorer3000-bin | sed 's/^/C=/'; " +
            "cat /opt/explorer3000/explorer3000; echo; readlink /usr/bin/explorer3000; test -x /usr/bin/secret-tool && echo secret-tool-ok");
        Assert.True(code == 0, output);
        Assert.Contains("A=explorer3000-bin 1.5.0experimental.3-1", output);
        Assert.Contains("B=explorer3000-bin 1.5.0experimental.4-1", output);
        Assert.Contains("C=explorer3000-bin 1.5.0experimental.3-1", output);
        Assert.Contains("/opt/explorer3000/explorer3000", output);
        Assert.Contains("secret-tool-ok", output);
        Assert.Contains("D=silent", output); // pierwsza instalacja, nic nie działa
        Assert.Contains("E=note", output);
    }

    static string Sh(string[] cmd) => string.Join(' ', cmd.Select(a => "'" + a + "'"));

    [Theory]
    [InlineData("registry.fedoraproject.org/fedora:latest", UpdateCommands.Dnf, "")]
    [InlineData("docker.io/library/almalinux:9", UpdateCommands.Dnf, "")]
    [InlineData("registry.opensuse.org/opensuse/tumbleweed:latest", UpdateCommands.Zypper, ZypperSetup.MainServer + "zypper -q mr -d repo-update >/dev/null 2>&1 || true; ")]
    public void Rpm_UpgradeAndDowngrade_InContainer(string image, string tool, string prepare)
    {
        if (!ContainerTests) return;
        var rpms = Path.Combine(_dir, "rpms");
        Directory.CreateDirectory(rpms);
        File.Copy(Archive("1.5.0-experimental.3"), Path.Combine(rpms, "a3.tar.gz"));
        File.Copy(Archive("1.5.0-experimental.4"), Path.Combine(rpms, "a4.tar.gz"));
        var (built, log) = Podman("registry.fedoraproject.org/fedora:latest", rpms,
            "dnf install -y -q rpm-build >/dev/null 2>&1 && " +
            "bash /src/packaging/rpm/build-rpm.sh 1.5.0-experimental.3 /r/a3.tar.gz /r rpm && " +
            "bash /src/packaging/rpm/build-rpm.sh 1.5.0-experimental.4 /r/a4.tar.gz /r rpm");
        Assert.True(built == 0, log);

        string v3 = "/r/explorer3000-1.5.0-experimental.3-1.x86_64.rpm", v4 = "/r/explorer3000-1.5.0-experimental.4-1.x86_64.rpm";
        // zypper: 106 to pominięte repozytorium z błędnymi metadanymi, pakiet jest zainstalowany (sprawdza to rpm -q).
        string Ok(string log) => $" >{log} 2>&1" + (tool == UpdateCommands.Zypper ? " || [ $? = 106 ]" : "");
        var (code, output) = Podman(image, rpms, prepare + "set -e; " +
            Sh(UpdateCommands.RpmInstall(tool, v3, false)) + Ok("/tmp/a") + "; rpm -q --qf 'A=%{VERSION}\\n' explorer3000; " + Noted("/tmp/a", "D") + OpenProgram +
            Sh(UpdateCommands.RpmInstall(tool, v4, false)) + Ok("/tmp/b") + "; rpm -q --qf 'B=%{VERSION}\\n' explorer3000; " + Noted("/tmp/b", "E") +
            Sh(UpdateCommands.RpmInstall(tool, v3, true)) + Ok("/dev/null") + "; rpm -q --qf 'C=%{VERSION}\\n' explorer3000; " +
            "cat /opt/explorer3000/explorer3000; echo; test -x /usr/bin/secret-tool && echo secret-tool-ok");
        Assert.True(code == 0, output);
        Assert.Contains("A=1.5.0~experimental.3", output);
        Assert.Contains("B=1.5.0~experimental.4", output);
        Assert.Contains("C=1.5.0~experimental.3", output);
        Assert.Contains("secret-tool-ok", output);
        Assert.Contains("D=silent", output); // pierwsza instalacja, nic nie działa
        Assert.Contains("E=note", output);
    }
}
