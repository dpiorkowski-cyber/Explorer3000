using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>
/// Pakiet pacmana (explorer3000-bin) z archiwum tar.gz wydania: aktualizacja instalacji z PKGBUILD na Archu / CachyOS,
/// także do wersji testowych, których nie ma w AUR. Szablon to ten sam packaging/aur/PKGBUILD.in, z którego
/// powstaje paczka AUR; źródłem jest pobrane już (i sprawdzone SHA-256) archiwum leżące obok PKGBUILD.
/// </summary>
public static class PacmanPackage
{
    /// <summary>
    /// pkgver bez „-” (pacman go nie dopuszcza): „1.5.0” albo „1.5.0experimental.3”. Dla vercmp litery po numerze
    /// oznaczają wersję wcześniejszą, więc 1.4.0 &lt; 1.5.0experimental.3 &lt; 1.5.0experimental.10 &lt; 1.5.0.
    /// </summary>
    public static string PkgVer(Version version, int? experimental) =>
        version.ToString(3) + (experimental is int n ? $"{Updates.ExperimentalSuffix}.{n}" : "");

    static readonly Regex SafeName = new("^[A-Za-z0-9][A-Za-z0-9._+-]*$");
    static readonly Regex Sha256 = new("^[0-9a-f]{64}$");

    /// <summary>
    /// PKGBUILD z szablonu: wersja, suma i źródło wskazujące lokalny plik archiwum (zamiast adresu w Releases,
    /// który dla wersji testowej i tak nie pasowałby do pkgver).
    /// </summary>
    public static string Pkgbuild(string template, string pkgver, string archiveName, string sha256)
    {
        if (!SafeName.IsMatch(pkgver) || pkgver.Contains('-')) throw new ArgumentException("pkgver: " + pkgver, nameof(pkgver));
        if (!SafeName.IsMatch(archiveName)) throw new ArgumentException("archive: " + archiveName, nameof(archiveName));
        if (!Sha256.IsMatch(sha256)) throw new ArgumentException("sha256: " + sha256, nameof(sha256));

        var lines = template.Replace("\r\n", "\n").Split('\n');
        int source = Array.FindIndex(lines, l => l.StartsWith("source=(", StringComparison.Ordinal));
        if (source < 0) throw new InvalidDataException("PKGBUILD.in: source=( not found"); // i18n: bez tłumaczenia (błąd szablonu)
        lines[source] = $"source=(\"{archiveName}\")";
        // _release (numer z taga) służy tylko adresowi pobierania, który zastępuje lokalny plik.
        return string.Join('\n', lines).Replace("@VERSION@", pkgver).Replace("@RELEASE@", pkgver).Replace("@SHA256@", sha256);
    }

    /// <summary>
    /// Buduje pakiet w <paramref name="workDir"/> (folder roboczy, tworzony od nowa): kopia archiwum, PKGBUILD,
    /// makepkg jako zwykły użytkownik. Zwraca ścieżkę pakietu albo komunikat błędu.
    /// </summary>
    public static async Task<(string? Package, string? Error)> BuildAsync(string template, string pkgver, string archive, string workDir,
        string makepkg = "/usr/bin/makepkg", CancellationToken ct = default)
    {
        if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
        Directory.CreateDirectory(workDir);
        var name = Path.GetFileName(archive);
        File.Copy(archive, Path.Combine(workDir, name));
        string sha;
        await using (var fs = File.OpenRead(archive))
            sha = await Updates.Sha256HexAsync(fs, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(workDir, "PKGBUILD"), Pkgbuild(template, pkgver, name, sha), ct).ConfigureAwait(false);

        var output = Path.Combine(workDir, "out");
        Directory.CreateDirectory(output);
        // --nodeps: zależności sprawdzi i doinstaluje pacman -U (makepkg wołałby sudo bez okna hasła).
        // --nosign: makepkg.conf z „sign” w BUILDENV wymagałby klucza GPG.
        var psi = new ProcessStartInfo(makepkg)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workDir,
        };
        foreach (var a in new[] { "--force", "--nodeps", "--nosign", "--noconfirm", "--noprogressbar", "--nocolor" }) psi.ArgumentList.Add(a);
        psi.Environment["PKGDEST"] = output;
        psi.Environment["SRCDEST"] = workDir;
        psi.Environment["BUILDDIR"] = Path.Combine(workDir, "build");

        using var p = Process.Start(psi);
        if (p == null) return (null, L.T("Nie udało się uruchomić makepkg."));
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        await stdout.ConfigureAwait(false);
        var err = await stderr.ConfigureAwait(false);
        if (p.ExitCode != 0)
        {
            var line = err.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            return (null, line != null ? L.T($"Nie udało się zbudować pakietu. Program makepkg zgłosił błąd (kod {p.ExitCode}): {line}") : L.T($"Nie udało się zbudować pakietu. Program makepkg zgłosił błąd i nie podał przyczyny (kod {p.ExitCode})."));
        }

        var pkg = Directory.EnumerateFiles(output, "explorer3000-bin-*.pkg.tar*")
            .FirstOrDefault(f => !f.EndsWith(".sig", StringComparison.Ordinal));
        return pkg != null ? (pkg, null) : (null, L.T("makepkg nie utworzył pakietu."));
    }
}
