using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>
/// Aktualizacje instalacji z pakietu pacmana (explorer3000-bin na Archu / CachyOS): kanał testowy musi widzieć wydanie,
/// gdy jest w nim archiwum tar.gz, a pakiet budowany z tego archiwum ma wersję, którą pacman porządkuje jak program.
/// Testy z makepkg / vercmp działają tylko tam, gdzie te programy są (Arch, CachyOS).
/// </summary>
public sealed class UpdatesPacmanTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "e3k-pacman-" + Guid.NewGuid().ToString("N")[..8]);

    public UpdatesPacmanTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    static string Template()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "packaging", "aur", "PKGBUILD.in"))) d = d.Parent;
        return File.ReadAllText(Path.Combine(d!.FullName, "packaging", "aur", "PKGBUILD.in"));
    }

    static bool IsTarball(string n) => n.StartsWith("Explorer3000-", StringComparison.Ordinal) && n.EndsWith("-linux-x64.tar.gz", StringComparison.Ordinal);

    static string Release(string tag, bool pre, params string[] assets) => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        prerelease = pre,
        draft = false,
        html_url = "https://example.invalid/" + tag,
        assets = assets.Select(a => new { name = a, browser_download_url = "https://example.invalid/" + a, size = 1 }),
    });

    static JsonElement Releases(params string[] releases) => JsonDocument.Parse("[" + string.Join(',', releases) + "]").RootElement;

    // Stan z 2026-12-19: 1.4.0 pełne, 1.5.0-experimental.3 testowe; oba z tar.gz, .deb i .rpm.
    static readonly JsonElement Current = Releases(
        Release("v1.5.0-experimental.3", true, "explorer3000_1.5.0-experimental.3_amd64.deb", "explorer3000-1.5.0-experimental.3-1.x86_64.rpm", "Explorer3000-1.5.0-experimental.3-linux-x64.tar.gz"),
        Release("v1.4.0", false, "explorer3000_1.4.0_amd64.deb", "explorer3000-1.4.0-1.x86_64.rpm", "Explorer3000-1.4.0-linux-x64.tar.gz", "explorer3000-bin-aur-1.4.0.tar.gz"));

    [Fact]
    public void ExperimentalChannel_FindsTestReleaseByTarball()
    {
        var info = Updates.PickExperimental(Current, new Version(1, 4, 0), null, IsTarball);
        Assert.NotNull(info);
        Assert.Equal("1.5.0-experimental.3", info!.Label);
        Assert.Equal("Explorer3000-1.5.0-experimental.3-linux-x64.tar.gz", info.InstallerName);
    }

    [Fact]
    public void ExperimentalChannel_WithoutAnyAsset_SeesNothing()
    {
        // Błąd z 1.4.0: pakiet pacmana nie wskazywał żadnego pliku, więc kanał testowy pomijał każde wydanie.
        Assert.Null(Updates.PickExperimental(Current, new Version(1, 4, 0), null, _ => false));
    }

    [Theory]
    [InlineData(1, 5, 0, null, "1.5.0")]
    [InlineData(1, 5, 0, 3, "1.5.0experimental.3")]
    [InlineData(2, 0, 1, 12, "2.0.1experimental.12")]
    public void PkgVer_HasNoDash(int a, int b, int c, int? exp, string expected) =>
        Assert.Equal(expected, PacmanPackage.PkgVer(new Version(a, b, c), exp));

    [Fact]
    public void PkgVer_OrdersLikeProgram_InVercmp()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/vercmp")) return;
        var order = new[] { (1, 4, 0, (int?)null), (1, 5, 0, 1), (1, 5, 0, 3), (1, 5, 0, 10), (1, 5, 0, null), (1, 5, 1, 1) }
            .Select(v => PacmanPackage.PkgVer(new Version(v.Item1, v.Item2, v.Item3), v.Item4)).ToArray();
        for (int i = 1; i < order.Length; i++)
            Assert.Equal("-1", Run("/usr/bin/vercmp", order[i - 1], order[i]).Trim());
    }

    [Fact]
    public void Pkgbuild_UsesLocalArchiveAndVersion()
    {
        var sha = new string('a', 64);
        var text = PacmanPackage.Pkgbuild(Template(), "1.5.0experimental.3", "Explorer3000-1.5.0-experimental.3-linux-x64.tar.gz", sha);
        Assert.Contains("pkgver=1.5.0experimental.3\n", text);
        Assert.Contains("source=(\"Explorer3000-1.5.0-experimental.3-linux-x64.tar.gz\")\n", text);
        Assert.Contains($"sha256sums=('{sha}')", text);
        Assert.DoesNotContain("@", text.Replace("@users.noreply", ""));
        Assert.DoesNotContain("releases/download", text);
    }

    [Theory]
    [InlineData("1.5.0-experimental.3", "a.tar.gz")]
    [InlineData("1.5.0", "a\".tar.gz")]
    [InlineData("1.5.0", "$(x).tar.gz")]
    [InlineData("1.5.0", "../a.tar.gz")]
    public void Pkgbuild_RejectsUnsafeValues(string pkgver, string archive) =>
        Assert.Throws<ArgumentException>(() => PacmanPackage.Pkgbuild(Template(), pkgver, archive, new string('a', 64)));

    [Fact]
    public async Task Makepkg_BuildsPackageFromReleaseArchive()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/makepkg") || !File.Exists("/usr/bin/pacman") ||
            Environment.GetEnvironmentVariable("EXPLORER3000_SKIP_REAL_TOOLS") == "1") return;

        // Archiwum w układzie z build-linux.sh: folder explorer3000/ z programem, licencją, .desktop, ikoną i portalem.
        var app = Path.Combine(_dir, "src", "explorer3000");
        Directory.CreateDirectory(Path.Combine(app, "portal"));
        foreach (var f in new[] { "explorer3000", "LICENSE", "explorer3000.desktop", "explorer3000.png", "portal/explorer3000.portal", "portal/org.freedesktop.impl.portal.desktop.explorer3000.service" })
            File.WriteAllText(Path.Combine(app, f), f);
        File.SetUnixFileMode(Path.Combine(app, "explorer3000"), (UnixFileMode)0b111_101_101);
        var archive = Path.Combine(_dir, "Explorer3000-1.5.0-experimental.3-linux-x64.tar.gz");
        using (var fs = File.Create(archive))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            TarFile.CreateFromDirectory(app, gz, includeBaseDirectory: true);

        var work = Path.Combine(_dir, "pacman");
        var (pkg, error) = await PacmanPackage.BuildAsync(Template(), PacmanPackage.PkgVer(new Version(1, 5, 0), 3), archive, work);
        Assert.True(pkg != null, error);
        Assert.Matches(@"explorer3000-bin-1\.5\.0experimental\.3-1-x86_64\.pkg\.tar", Path.GetFileName(pkg));

        var info = Run("/usr/bin/pacman", "-Qip", pkg!);
        Assert.Contains("1.5.0experimental.3-1", info);
        var files = Run("/usr/bin/pacman", "-Qlp", pkg!);
        Assert.Contains("/opt/explorer3000/explorer3000", files);
        Assert.Contains("/usr/bin/explorer3000", files);
        Assert.Contains("/usr/share/applications/explorer3000.desktop", files);
        Assert.Single(Directory.GetFiles(Path.Combine(work, "out"), "*.pkg.tar*")); // bez pakietu -debug
    }

    static string Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return o;
    }
}
