using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Sprawdzenie OPUBLIKOWANEGO wydania (pliki z GitHub Releases), uruchamiane po wydaniu z EXPLORER3000_RELEASE_TAG:
/// komplet plików z sumami SHA-256, a w kontenerach podman instalacja poprzedniego wydania, aktualizacja tymi samymi
/// poleceniami co program (<see cref="UpdateCommands"/>, <see cref="PacmanPackage"/>), powrót i start programu
/// na wirtualnym ekranie (okno „Explorer3000”). Włączane zmienną EXPLORER3000_RELEASE_TAG=v1.2.3[-experimental.N];
/// poprzednie wydanie: EXPLORER3000_RELEASE_FROM (domyślnie najnowsze wydanie pełne starsze od sprawdzanego).
/// Przed wydaniem (bez taga na GitHubie): EXPLORER3000_RELEASE_LOCAL=folder z pakietami z build-linux.sh / build-rpm.sh
/// - nowa wersja z tego folderu, poprzednia z GitHuba, bez sprawdzania plików wydania.
/// EXPLORER3000_RELEASE_FROM_LOCAL=folder z pakietami poprzedniego wydania (razem z EXPLORER3000_RELEASE_FROM).
/// </summary>
[Collection("ReleaseSmoke")]
public sealed class ReleaseSmokeTests
{
    static readonly string? Tag = Environment.GetEnvironmentVariable("EXPLORER3000_RELEASE_TAG");
    static readonly string? Local = Environment.GetEnvironmentVariable("EXPLORER3000_RELEASE_LOCAL") is { Length: > 0 } l ? l : null;
    static readonly string? FromLocal = Environment.GetEnvironmentVariable("EXPLORER3000_RELEASE_FROM_LOCAL") is { Length: > 0 } f ? f : null;
    static bool Enabled => OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Tag) && File.Exists("/usr/bin/podman");

    static readonly HttpClient Http = CreateHttp();
    static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Explorer3000-ReleaseSmoke/1.0");
        return c;
    }

    static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "packaging", "aur", "PKGBUILD.in"))) d = d.Parent;
        return d!.FullName;
    }

    static string Ver(string tag) => tag.TrimStart('v');
    static string Tilde(string tag) => Ver(tag).Replace('-', '~');
    static string Deb(string tag) => $"explorer3000_{Ver(tag)}_amd64.deb";
    static string Rpm(string tag) => $"explorer3000-{Ver(tag)}-1.x86_64.rpm";
    static string Tar(string tag) => $"Explorer3000-{Ver(tag)}-linux-x64.tar.gz";
    static string Aur(string tag) => $"explorer3000-bin-aur-{Ver(tag)}.tar.gz";

    static JsonElement Api(string path)
    {
        var json = Http.GetStringAsync($"https://api.github.com/repos/{Updates.Repo}/{path}").GetAwaiter().GetResult();
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    static readonly Lazy<string> From = new(() =>
    {
        if (Environment.GetEnvironmentVariable("EXPLORER3000_RELEASE_FROM") is { Length: > 0 } from) return from;
        Updates.TryParseRelease(Tag!, out var v, out var e);
        return Api("releases?per_page=50").EnumerateArray()
            .Where(r => !r.GetProperty("prerelease").GetBoolean() && !r.GetProperty("draft").GetBoolean())
            .Select(r => r.GetProperty("tag_name").GetString()!)
            .Where(t => Updates.TryParseRelease(t, out var tv, out var te) && Updates.Compare(tv, te, v, e) < 0)
            .OrderByDescending(t => { Updates.TryParseRelease(t, out var tv, out _); return tv; })
            .First();
    });

    /// <summary>Pliki Linux obu wydań w jednym folderze (pobierane raz na przebieg).</summary>
    static readonly Lazy<string> Files = new(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "e3k-release-smoke", Ver(Tag!) + (Local != null ? "-local" : "") + "-from-" + Ver(From.Value));
        if (Local != null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true); // lokalne pakiety zmieniają się między próbami
        Directory.CreateDirectory(dir);
        foreach (var tag in new[] { Tag!, From.Value })
            foreach (var name in tag == Tag ? new[] { Deb(tag), Rpm(tag), Tar(tag), Aur(tag) } : new[] { Deb(tag), Rpm(tag), Tar(tag) })
            {
                var path = Path.Combine(dir, name);
                if (File.Exists(path)) continue;
                if ((tag == Tag ? Local : FromLocal) is { } folder)
                {
                    File.Copy(Path.Combine(folder, name), path);
                    continue;
                }
                var bytes = Http.GetByteArrayAsync($"https://github.com/{Updates.Repo}/releases/download/{tag}/{name}").GetAwaiter().GetResult();
                File.WriteAllBytes(path + ".part", bytes);
                File.Move(path + ".part", path, overwrite: true);
            }
        return dir;
    });

    [Fact]
    public void Assets_CompleteWithSha256()
    {
        if (!Enabled || Local != null) return;
        var release = Api($"releases/tags/{Tag}");
        Updates.TryParseRelease(Tag!, out _, out var exp);
        Assert.Equal(exp != null, release.GetProperty("prerelease").GetBoolean());
        var assets = release.GetProperty("assets").EnumerateArray().ToDictionary(a => a.GetProperty("name").GetString()!, a => a);
        // PKGBUILD także dla wersji testowych (ręczna instalacja na Archu: makepkg -si).
        var expected = new List<string> { Deb(Tag!), Rpm(Tag!), Tar(Tag!), Aur(Tag!), $"Explorer3000-Setup-{Ver(Tag!)}.exe", $"Explorer3000-{Ver(Tag!)}-portable-win-x64.zip" };
        foreach (var name in expected)
        {
            Assert.True(assets.TryGetValue(name, out var a), $"Brak pliku {name} w wydaniu {Tag}");
            Assert.StartsWith("sha256:", a.GetProperty("digest").GetString()); // program sprawdza pobrany plik tą sumą
            // Archiwum z PKGBUILD to dwa pliki tekstowe (~1 KB), reszta to program.
            Assert.True(a.GetProperty("size").GetInt64() > (name.StartsWith("explorer3000-bin-aur-") ? 500 : 10_000_000), $"{name}: podejrzanie mały");
        }
        // „Co nowego” w programie: opis wydania z częścią polską i angielską.
        var label = Ver(Tag!);
        var pl = WhatsNew.FetchAsync(label, english: false).GetAwaiter().GetResult();
        var en = WhatsNew.FetchAsync(label, english: true).GetAwaiter().GetResult();
        Assert.False(string.IsNullOrWhiteSpace(pl), "brak opisu wydania");
        Assert.NotEqual(pl, en); // obie części, rozdzielone linią „---”
        // Program na tym wydaniu: kanał testowy / pełny musi je wybrać dla każdego sposobu instalacji Linux.
        var list = JsonDocument.Parse("[" + release.GetRawText() + "]").RootElement;
        foreach (Func<string, bool> asset in new Func<string, bool>[] { n => n == Deb(Tag!), n => n == Rpm(Tag!), n => n == Tar(Tag!) })
            Assert.NotNull(Updates.PickExperimental(list, new Version(1, 0, 0), null, asset));
    }

    static (int Code, string Output) Podman(string image, string script)
    {
        var psi = new ProcessStartInfo("/usr/bin/podman") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[]
                 {
                     "run", "--rm", "-v", $"{Files.Value}:/r:Z",
                     "-v", $"{Path.Combine(RepoRoot(), "tests", "Explorer3000.Core.Tests", "release-smoke")}:/smoke:ro,Z",
                     image, "bash", "-c", script,
                 })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o + "\n--- stderr ---\n" + err.Result);
    }

    static string Sh(IEnumerable<string> cmd) => string.Join(' ', cmd.Select(a => "'" + a + "'"));

    static string Sum(string file) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(Files.Value, file)))).ToLowerInvariant();

    /// <summary>Polecenie tak, jak uruchamia je program przez pkexec: root instaluje własną, sprawdzoną kopię pliku.</summary>
    static string AsProgram(string file, string[] command) => string.Join(' ', UpdateCommands.Verified(Sum(file), command).Select(SshCommand.ShellQuote));

    /// <summary>
    /// Poprzednie wydanie (jeśli da się je zainstalować w tym systemie - starsze pakiety mogły mieć zależności, których
    /// nowy system nie ma), aktualizacja, wersja, okno programu, powrót na poprzednie.
    /// </summary>
    static void UpgradeCheck(string image, Func<string, bool, string> install, string queryVersion, string expectedNew, string expectedOld)
    {
        string from = From.Value;
        var (code, output) = Podman(image, "set -uo pipefail; bash /smoke/prepare.sh || exit 10; " +
            $"if {install(from, false)} >/tmp/from.log 2>&1; then echo FROM-OK; from_ok=1; else echo FROM-SKIP; tail -5 /tmp/from.log; from_ok=0; fi; " +
            $"{install(Tag!, false)} >/tmp/to.log 2>&1 || {{ echo TO-FAILED; tail -20 /tmp/to.log; exit 11; }}; " +
            $"echo \"NEW=$({queryVersion})\"; " +
            "bash /smoke/gui-check.sh || exit 12; " +
            $"if [ $from_ok = 1 ]; then {install(from, true)} >/tmp/back.log 2>&1 && echo \"BACK=$({queryVersion})\" || tail -20 /tmp/back.log; fi");
        Assert.True(code == 0, $"{image}: kod {code}\n{output}");
        Assert.Contains("NEW=" + expectedNew, output);
        Assert.Contains("WINDOW-OK", output);
        if (output.Contains("FROM-OK")) Assert.Contains("BACK=" + expectedOld, output);
    }

    [Theory]
    [InlineData("docker.io/library/ubuntu:24.04")]
    [InlineData("docker.io/library/ubuntu:rolling")]
    [InlineData("docker.io/library/debian:oldstable")]
    [InlineData("docker.io/library/debian:stable")]
    public void DebPackage(string image)
    {
        if (!Enabled) return;
        UpgradeCheck(image,
            (tag, back) => "DEBIAN_FRONTEND=noninteractive " + AsProgram(Deb(tag), UpdateCommands.AptInstall("/usr/bin/apt", new[] { "/r/" + Deb(tag) }, back)),
            "dpkg-query -W -f='${Version}' explorer3000", Tilde(Tag!), Tilde(From.Value));
    }

    [Theory]
    [InlineData("registry.fedoraproject.org/fedora:latest", UpdateCommands.Dnf)]
    [InlineData("docker.io/library/almalinux:9", UpdateCommands.Dnf)]
    [InlineData("registry.opensuse.org/opensuse/tumbleweed:latest", UpdateCommands.Zypper)]
    public void RpmPackage(string image, string tool)
    {
        if (!Enabled) return;
        UpgradeCheck(image,
            (tag, back) => AsProgram(Rpm(tag), UpdateCommands.RpmInstall(tool, "/r/" + Rpm(tag), back)),
            "rpm -q --qf '%{VERSION}' explorer3000", Tilde(Tag!), Tilde(From.Value));
    }

    [Fact]
    public async Task PacmanPackageFromTarball()
    {
        if (!Enabled || !File.Exists("/usr/bin/makepkg")) return;
        // Pakiety budowane tak jak w programie: z archiwum wydania i wbudowanego szablonu PKGBUILD.
        var template = File.ReadAllText(Path.Combine(RepoRoot(), "packaging", "aur", "PKGBUILD.in"));
        foreach (var tag in new[] { Tag!, From.Value })
        {
            var target = Path.Combine(Files.Value, $"pacman-{Ver(tag)}.pkg.tar.zst");
            if (File.Exists(target)) continue;
            Updates.TryParseRelease(tag, out var v, out var e);
            var work = Path.Combine(Path.GetTempPath(), "e3k-smoke-makepkg-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var (pkg, error) = await PacmanPackage.BuildAsync(template, PacmanPackage.PkgVer(v, e), Path.Combine(Files.Value, Tar(tag)), work);
                Assert.True(pkg != null, error);
                File.Copy(pkg!, target);
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { }
            }
        }
        string PkgVer(string tag)
        {
            Updates.TryParseRelease(tag, out var v, out var e);
            return PacmanPackage.PkgVer(v, e) + "-1";
        }
        UpgradeCheck("docker.io/library/archlinux:latest",
            (tag, _) => AsProgram($"pacman-{Ver(tag)}.pkg.tar.zst", UpdateCommands.PacmanInstall($"/r/pacman-{Ver(tag)}.pkg.tar.zst")),
            "pacman -Q explorer3000-bin | cut -d' ' -f2", PkgVer(Tag!), PkgVer(From.Value));
    }

    [Fact]
    public void AurPkgbuild_MakepkgAndInstall()
    {
        if (!Enabled) return;
        // Tak jak użytkownik Archa: rozpakować PKGBUILD z wydania, makepkg, pacman -U. Archiwum programu podane
        // obok PKGBUILD (makepkg go nie pobiera, ale sprawdza sumę) - działa też przed wydaniem, bez taga na GitHubie.
        Updates.TryParseRelease(Tag!, out var v, out var e);
        var (code, output) = Podman("docker.io/library/archlinux:latest", "set -euo pipefail; bash /smoke/prepare.sh; " +
            "pacman -S --noconfirm --needed -q base-devel >/dev/null; " +
            $"mkdir -p /tmp/b; tar -xzf /r/{Aur(Tag!)} -C /tmp/b; cp /r/{Tar(Tag!)} /tmp/b/aur/; chown -R e3k /tmp/b; " +
            "su e3k -c 'cd /tmp/b/aur && makepkg --nodeps --noconfirm --nocolor -f >/tmp/b/makepkg.log 2>&1' || { tail -20 /tmp/b/makepkg.log; exit 1; }; " +
            "grep -q '^_release=" + Ver(Tag!) + "$' /tmp/b/aur/PKGBUILD && echo RELEASE-OK; " +
            "pacman -U --noconfirm /tmp/b/aur/explorer3000-bin-*.pkg.tar.zst >/dev/null; echo \"PKG=$(pacman -Q explorer3000-bin)\"; " +
            "bash /smoke/gui-check.sh");
        Assert.True(code == 0, output);
        Assert.Contains("RELEASE-OK", output);
        Assert.Contains($"PKG=explorer3000-bin {PacmanPackage.PkgVer(v, e)}-1", output);
        Assert.Contains("WINDOW-OK", output);
    }

    [Fact]
    public void NoFonts_ClearMessageInsteadOfCrash()
    {
        if (!Enabled) return;
        // Minimalny Arch: fontconfig bez żadnej czcionki (pakiety ją dociągają, wersja tar.gz nie).
        var (code, output) = Podman("docker.io/library/archlinux:latest", "set -uo pipefail; bash /smoke/prepare.sh; " +
            "pacman -S --noconfirm --needed -q icu fontconfig libx11 libice libsm gnutls >/dev/null; " +
            "pacman -Qq | grep -iE '^(ttf|noto|gnu-free|cantarell|adobe)' && echo FONTS-PRESENT; " +
            $"mkdir -p /opt; tar -xzf /r/{Tar(Tag!)} -C /opt --no-same-owner; " +
            "bash /smoke/gui-check.sh /opt/explorer3000/explorer3000; true");
        Assert.True(code == 0, output);
        Assert.DoesNotContain("FONTS-PRESENT", output);
        Assert.Contains("WINDOW-MISSING", output);
        Assert.Contains("ttf-dejavu", output); // komunikat z poleceniem instalacji czcionek
        Assert.DoesNotContain("Unhandled exception", output);
    }

    [Fact]
    public void TarballInRootFolder()
    {
        if (!Enabled) return;
        // /opt/explorer3000 rozpakowane przez roota, podmiana skryptem, który program uruchamia przez pkexec.
        var script = UpdateCommands.SystemTarballScript.Replace("'", "'\\''");
        var (code, output) = Podman("docker.io/library/debian:stable", "set -euo pipefail; bash /smoke/prepare.sh; " +
            "apt-get install -y -qq libfontconfig1 libx11-6 libice6 libsm6 libicu76 >/dev/null; " +
            $"mkdir -p /opt; tar -xzf /r/{Tar(From.Value)} -C /opt --no-same-owner; " +
            $"sh -c '{script}' sh /r/{Tar(Tag!)} /opt/explorer3000 {Sum(Tar(Tag!))}; " +
            $"a=$(sha256sum /opt/explorer3000/explorer3000 | cut -d' ' -f1); b=$(tar -xzOf /r/{Tar(Tag!)} explorer3000/explorer3000 | sha256sum | cut -d' ' -f1); " +
            "[ \"$a\" = \"$b\" ] && echo SWAP-OK; stat -c 'OWNER=%U' /opt/explorer3000/explorer3000; ls -a /opt; " +
            "bash /smoke/gui-check.sh /opt/explorer3000/explorer3000");
        Assert.True(code == 0, output);
        Assert.Contains("SWAP-OK", output);
        Assert.Contains("OWNER=root", output);
        Assert.DoesNotContain(".explorer3000-old", output);
        Assert.Contains("WINDOW-OK", output);
    }
}
