using System.Globalization;

namespace Explorer3000.Services;

/// <summary>
/// Pierwsza strona PDF i klatka filmu na podgląd (Linux): programami <c>pdftoppm</c> i <c>ffmpeg</c> z systemu.
/// Plik może być obcy, więc program czytający go działa w piaskownicy (<c>bwrap</c>): bez sieci, widzi tylko ten jeden
/// plik i pusty folder na wynik, z limitem czasu, pamięci i wielkości wyniku.
/// </summary>
public static class SandboxPreview
{
    public enum Media { Pdf, Video }

    /// <param name="Image">PNG w folderze tymczasowym; woła <see cref="Dispose"/>, gdy obraz jest już wczytany.</param>
    public sealed record Rendered(string Image, string Folder, int Width, int Height, TimeSpan? Duration) : IDisposable
    {
        public void Dispose()
        {
            try { Directory.Delete(Folder, recursive: true); }
            catch { }
        }
    }

    static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".avi", ".mov", ".m4v", ".mpg", ".mpeg", ".wmv", ".flv", ".3gp", ".ogv", ".m2ts",
    };

    public static Media? KindOf(string path) =>
        Path.GetExtension(path) is var e && e.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? Media.Pdf : Videos.Contains(e) ? Media.Video : null;

    /// <summary>
    /// Program z systemu: najpierw <c>/usr/bin</c>, potem PATH, ale tylko spod <c>/usr</c> (reszty w piaskownicy nie widać).
    /// </summary>
    static string? Find(string program) =>
        File.Exists("/usr/bin/" + program) ? "/usr/bin/" + program
        : HostTools.Resolve(program, Environment.GetEnvironmentVariable("PATH"), windows: false, p => p.StartsWith("/usr/", StringComparison.Ordinal) && File.Exists(p));

    /// <summary>Czego brakuje w systemie, żeby zrobić taki podgląd (pusta lista = wszystko jest).</summary>
    public static List<string> Missing(Media media, Func<string, string?>? find = null)
    {
        find ??= Find;
        var needed = media == Media.Pdf ? new[] { "pdftoppm", "bwrap", "prlimit" } : new[] { "ffmpeg", "bwrap", "prlimit" };
        return needed.Where(p => find(p) == null).ToList();
    }

    /// <summary>Czego brakuje, żeby czytać tekst z PDF (szukanie w treści).</summary>
    public static List<string> MissingForText(Func<string, string?>? find = null)
    {
        find ??= Find;
        return new[] { "pdftotext", "bwrap", "prlimit" }.Where(p => find(p) == null).ToList();
    }

    /// <summary>Tekst z PDF (<c>pdftotext</c> w piaskownicy), najwyżej <paramref name="maxChars"/> znaków; null, gdy się nie udało.</summary>
    public static string? PdfText(string path, int maxChars, CancellationToken ct = default)
    {
        if (MissingForText().Count > 0) return null;
        ct.ThrowIfCancellationRequested();
        var folder = Directory.CreateTempSubdirectory("explorer3000-tekst-").FullName;
        try
        {
            var run = Run(path, folder, TimeSpan.FromSeconds(20), inside => [Find("pdftotext")!, "-q", "-enc", "UTF-8", "-l", "500", inside, "/out/tekst.txt"]);
            var output = Path.Combine(folder, "tekst.txt");
            if (run is not { ExitCode: 0 } || !File.Exists(output)) return null;
            using var reader = new StreamReader(output, System.Text.Encoding.UTF8);
            var buffer = new char[maxChars];
            int length = reader.ReadBlock(buffer, 0, buffer.Length);
            return new string(buffer, 0, length);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch { }
        }
    }

    sealed record SandboxCheck(long At, string? Why);

    static volatile SandboxCheck? _check;

    /// <summary>
    /// Dlaczego system nie pozwala uruchomić piaskownicy (np. AppArmor w Ubuntu 24.04), albo null, gdy działa lub nie da
    /// się tego stwierdzić. Obcego pliku program bez piaskownicy nie otwiera nigdy, więc wtedy nie ma podglądu ani
    /// tekstu z PDF. Wynik jest pamiętany przez pół minuty.
    /// </summary>
    public static string? Blocked()
    {
        if (_check is { } last && Environment.TickCount64 - last.At < 30_000) return last.Why;
        var why = Check(Find("bwrap"), (program, args) => ProcessCapture.Run(program, args, TimeSpan.FromSeconds(10)));
        _check = new SandboxCheck(Environment.TickCount64, why);
        return why;
    }

    const string AppArmorProfile = "/etc/apparmor.d/bwrap-userns-restrict";

    /// <summary>
    /// Polecenie, które pozwala uruchomić piaskownicę w systemie z AppArmor (Ubuntu 24.04), albo null, gdy to nie ten
    /// system i program nie wie, co ją blokuje. To samo opisuje Pomoc.
    /// </summary>
    public static string? UnblockCommand(PackageFamily family, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        return family == PackageFamily.Apt && exists("/etc/apparmor.d")
            ? $"sudo apt install apparmor-profiles && sudo cp /usr/share/apparmor/extra-profiles/bwrap-userns-restrict /etc/apparmor.d/ && sudo apparmor_parser -r {AppArmorProfile}"
            : null;
    }

    /// <summary>Próba: ta sama piaskownica z programem, który nic nie robi. Zwraca pierwszą linię błędu <c>bwrap</c>.</summary>
    public static string? Check(string? bwrap, Func<string, IEnumerable<string>, CapturedProcess?> run, Func<string, string?>? linkTarget = null)
    {
        if (bwrap == null) return null; // brak programu zgłasza Missing
        var args = Isolation(linkTarget);
        args.AddRange(["--", "/usr/bin/true"]);
        if (run(bwrap, args) is not { ExitCode: not 0 } result) return null;
        return result.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault()
               ?? "bwrap: " + result.ExitCode.ToString(CultureInfo.InvariantCulture); // i18n: bez tłumaczenia
    }

    /// <summary>Wspólna część piaskownicy: bez sieci, system tylko do odczytu, własne /proc, /dev i /tmp.</summary>
    static List<string> Isolation(Func<string, string?>? linkTarget)
    {
        linkTarget ??= p => new FileInfo(p).LinkTarget;
        var args = new List<string> { "--die-with-parent", "--unshare-all", "--new-session", "--clearenv", "--setenv", "PATH", "/usr/bin:/bin", "--setenv", "HOME", "/tmp", "--ro-bind", "/usr", "/usr" };
        foreach (var dir in new[] { "/bin", "/sbin", "/lib", "/lib64" })
        {
            // Systemy z połączonym /usr mają tu dowiązania; starsze prawdziwe foldery.
            if (linkTarget(dir) is { } target) args.AddRange(["--symlink", target, dir]);
            else args.AddRange(["--ro-bind-try", dir, dir]);
        }
        foreach (var path in new[] { "/etc/ld.so.cache", "/etc/alternatives", "/etc/fonts", "/var/cache/fontconfig" })
            args.AddRange(["--ro-bind-try", path, path]);
        args.AddRange(["--proc", "/proc", "--dev", "/dev", "--tmpfs", "/tmp"]);
        return args;
    }

    /// <summary>
    /// Argumenty <c>bwrap</c>: system tylko do odczytu, żadnej sieci, plik pod <c>/in/plik.ext</c>, wynik do <c>/out</c>.
    /// </summary>
    public static List<string> SandboxArgs(string input, string outDir, out string inside, Func<string, string?>? linkTarget = null)
    {
        inside = "/in/plik" + Path.GetExtension(input).ToLowerInvariant();
        var args = Isolation(linkTarget);
        args.AddRange(["--ro-bind", input, inside, "--bind", outDir, "/out", "--chdir", "/out"]);
        return args;
    }

    /// <summary>Program w piaskownicy z limitami. Null: nie ruszył albo nie skończył na czas.</summary>
    static CapturedProcess? Run(string input, string outDir, TimeSpan timeout, Func<string, IEnumerable<string>> command)
    {
        var args = new List<string> { "--as=2147483648", "--cpu=" + (int)Math.Ceiling(timeout.TotalSeconds), "--fsize=67108864", "--nofile=256", "--", Find("bwrap")! };
        var sandbox = SandboxArgs(input, outDir, out var inside);
        args.AddRange(sandbox);
        args.Add("--");
        args.AddRange(command(inside));
        return ProcessCapture.Run(Find("prlimit")!, args, timeout);
    }

    /// <param name="box">Miniatura: obraz mieści się w kwadracie <paramref name="width"/> × <paramref name="width"/>.</param>
    /// <summary>
    /// Obraz do podglądu o szerokości około <paramref name="width"/> pikseli. Null, gdy się nie udało: uszkodzony plik,
    /// hasło w PDF, brak programu albo system nie pozwala na piaskownicę.
    /// </summary>
    public static Rendered? Render(string path, int width, CancellationToken ct = default, bool box = false)
    {
        if (KindOf(path) is not { } media || Missing(media).Count > 0 || Blocked() != null) return null;
        var folder = Directory.CreateTempSubdirectory("explorer3000-podglad-").FullName;
        Rendered? result = null;
        try
        {
            if (media == Media.Pdf) result = Pdf(path, folder, width, box);
            else result = Video(path, folder, width, box, ct);
            return result;
        }
        finally
        {
            if (result == null)
                try { Directory.Delete(folder, recursive: true); }
                catch { }
        }
    }

    static Rendered? Pdf(string path, string folder, int width, bool box)
    {
        var w = width.ToString(CultureInfo.InvariantCulture);
        string[] scale = box ? ["-scale-to", w] : ["-scale-to-x", w, "-scale-to-y", "-1"];
        var run = Run(path, folder, TimeSpan.FromSeconds(20), inside => [Find("pdftoppm")!, "-f", "1", "-l", "1", "-singlefile", "-png", .. scale, inside, "/out/strona"]);
        var image = Path.Combine(folder, "strona.png");
        if (run is not { ExitCode: 0 } || !File.Exists(image)) return null;
        var size = Preview.ImageSize(image);
        return new Rendered(image, folder, size?.Width ?? 0, size?.Height ?? 0, null);
    }

    static Rendered? Video(string path, string folder, int width, bool box, CancellationToken ct)
    {
        var filter = box ? $"scale='min({width},iw)':'min({width},ih)':force_original_aspect_ratio=decrease" : $"scale='min({width},iw)':-2";
        var (w, h, duration) = Probe(path, folder);
        var image = Path.Combine(folder, "klatka.png");
        // Trzecia sekunda omija czarny start; krótszy film - od początku.
        foreach (var seek in new[] { duration is { TotalSeconds: < 4 } ? "0" : "3", "0" })
        {
            ct.ThrowIfCancellationRequested();
            var run = Run(path, folder, TimeSpan.FromSeconds(20), inside =>
                [Find("ffmpeg")!, "-nostdin", "-hide_banner", "-loglevel", "error", "-threads", "1", "-protocol_whitelist", "file", "-ss", seek, "-i", inside,
                 "-frames:v", "1", "-an", "-sn", "-vf", filter, "-y", "/out/klatka.png"]);
            if (run is { ExitCode: 0 } && File.Exists(image)) return new Rendered(image, folder, w, h, duration);
        }
        return null;
    }

    /// <summary>Wymiary i długość filmu (<c>ffprobe</c>); bez niego zera i brak długości.</summary>
    static (int Width, int Height, TimeSpan? Duration) Probe(string path, string folder)
    {
        if (Find("ffprobe") is not { } ffprobe) return (0, 0, null);
        var run = Run(path, folder, TimeSpan.FromSeconds(10), inside =>
            [ffprobe, "-v", "error", "-protocol_whitelist", "file", "-select_streams", "v:0", "-show_entries", "stream=width,height:format=duration", "-of", "default=noprint_wrappers=1", inside]);
        return run is { ExitCode: 0 } ? ParseProbe(run.Output) : (0, 0, null);
    }

    public static (int Width, int Height, TimeSpan? Duration) ParseProbe(string output)
    {
        int width = 0, height = 0;
        TimeSpan? duration = null;
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            var (key, value) = (line[..eq], line[(eq + 1)..]);
            if (key == "width") int.TryParse(value, CultureInfo.InvariantCulture, out width);
            else if (key == "height") int.TryParse(value, CultureInfo.InvariantCulture, out height);
            else if (key == "duration" && double.TryParse(value, CultureInfo.InvariantCulture, out var s) && s is > 0 and < 1e7) duration = TimeSpan.FromSeconds(s);
        }
        return (width, height, duration);
    }

    public static string DurationText(TimeSpan d) =>
        d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : d.ToString(@"m\:ss", CultureInfo.InvariantCulture);
}
