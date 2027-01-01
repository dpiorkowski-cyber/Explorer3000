using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Migawka btrfs z listy pomocnika: snapper (<c>.snapshots/&lt;N&gt;/snapshot</c>) albo programu (<c>.explorer3000-migawki</c>).</summary>
public sealed record BtrfsSnapshot(string Kind, string Id, DateTime? Created, string Path)
{
    public bool IsSnapper => Kind == "snapper";

    /// <summary>Kolejność: numer snappera albo czas z nazwy migawki programu.</summary>
    public long Order => IsSnapper && long.TryParse(Id, out var n) ? n
        : DateTime.TryParseExact(Id, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.Ticks : 0;
}

/// <summary>Błąd pomocnika roota (komunikat z jego wyjścia błędów).</summary>
public sealed class RootHelperException(string message, int exitCode) : IOException(message)
{
    public int ExitCode { get; } = exitCode;

    /// <summary>pkexec: 126 = odmowa / anulowane okno hasła, 127 = brak autoryzacji albo programu.</summary>
    public bool Denied => ExitCode is 126 or 127;
}

/// <summary>
/// Pomocnik operacji roota (D33, Linux): <c>pkexec /usr/lib/explorer3000/explorer3000-root-helper &lt;operacja&gt; …</c>.
/// Stała lista operacji na migawkach btrfs; dozwolone źródła i cele zna tylko plik konfiguracji pomocnika (root).
/// Instalacja: <c>packaging/linux/root-helper/install-root-helper.sh</c> (skrypt do przejrzenia).
/// </summary>
public static class RootHelper
{
    public const string HelperPath = "/usr/lib/explorer3000/explorer3000-root-helper";
    public const string PolicyPath = "/usr/share/polkit-1/actions/org.explorer3000.root-helper.policy";
    public const string ConfigPath = "/etc/explorer3000/root-helper.conf";

    /// <summary>
    /// Sposób uruchomienia (testy podmieniają: skrypt bez pkexec, z konfiguracją testową). Argumenty: lista argv;
    /// wynik: kod, wyjście, błędy.
    /// </summary>
    internal static Func<IReadOnlyList<string>, CancellationToken, (int Code, string Stdout, string Stderr)> Runner = RunPkexec;

    public static bool IsInstalled => OperatingSystem.IsLinux() && File.Exists(HelperPath) && File.Exists(PolicyPath) && File.Exists(ConfigPath);

    public static string InstallHint =>
        L.T("Migawki btrfs wymagają pomocnika roota. Zainstaluj go raz: sudo bash /opt/explorer3000/root-helper/install-root-helper.sh --user <login> --source / --target <folder na dysku kopii> (w źródłach: packaging/linux/root-helper; skrypt do przejrzenia; z --user operacje działają też z harmonogramu bez hasła).");

    static (int, string, string) RunPkexec(IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("pkexec")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(HelperPath);
        foreach (var a in args) psi.ArgumentList.Add(a);
        return RunCancellable(psi, ct);
    }

    /// <summary>
    /// Uruchomienie z możliwością przerwania. Po przejściu na roota procesu nie da się już zabić, więc przerwanie to
    /// wiersz „cancel” na jego wejściu (pomocnik zatrzymuje wtedy btrfs i sprząta). Kill po <paramref name="killAfter"/>
    /// dotyczy pkexec czekającego jeszcze na hasło (albo starszego pomocnika, gdy się da).
    /// </summary>
    internal static (int Code, string Stdout, string Stderr) RunCancellable(ProcessStartInfo psi, CancellationToken ct, TimeSpan? killAfter = null)
    {
        psi.RedirectStandardInput = true;
        using var p = Process.Start(psi) ?? throw new IOException(L.T("Nie udało się uruchomić pkexec."));
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        Stopwatch? cancelled = null;
        var sent = TimeSpan.Zero;
        bool killed = false;
        while (!p.WaitForExit(100))
        {
            if (!ct.IsCancellationRequested) continue;
            // Powtarzane co sekundę: pomocnik zainstalowany wcześniej potrafił zgubić wiersz czytany na granicy limitu czasu.
            if (cancelled == null || cancelled.Elapsed - sent > TimeSpan.FromSeconds(1))
            {
                cancelled ??= Stopwatch.StartNew();
                sent = cancelled.Elapsed;
                try
                {
                    p.StandardInput.Write("cancel\n");
                    p.StandardInput.Flush();
                }
                catch (IOException) { } // właśnie się kończy
            }
            if (!killed && cancelled.Elapsed > (killAfter ?? TimeSpan.FromSeconds(3)))
            {
                killed = true;
                try { p.Kill(true); } catch { }
            }
        }
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, o.GetAwaiter().GetResult(), e.GetAwaiter().GetResult());
    }

    /// <summary>Przedrostek komunikatów pomocnika (funkcja die w skrypcie).</summary>
    const string ErrorPrefix = "błąd: "; // i18n: bez tłumaczenia (wyjście skryptu pomocnika)

    static string Run(CancellationToken ct, params string[] args)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var (code, stdout, stderr) = Runner(args, ct);
        return code == 0 ? stdout : throw Failed(code, stderr);
    }

    static RootHelperException Failed(int code, string stderr)
    {
        var msg = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.StartsWith(ErrorPrefix, StringComparison.Ordinal) ? l[ErrorPrefix.Length..] : l).LastOrDefault();
        if (code is 126 or 127)
            msg = L.T("Brak zgody na operację roota (anulowane okno hasła albo pomocnik niezainstalowany).") + (msg != null ? " " + msg : "");
        return new RootHelperException(msg ?? L.T($"Pomocnik roota zgłosił błąd i nie podał przyczyny (kod {code})"), code);
    }

    /// <summary>Nowa migawka tylko do odczytu podwolumenu <paramref name="source"/>; wynik: jej ścieżka.</summary>
    public static string Snapshot(string source, CancellationToken ct = default) => LastLine(Run(ct, "snapshot", source));

    public static void DeleteSnapshot(string path, CancellationToken ct = default) => Run(ct, "delete-snapshot", path);

    public static List<BtrfsSnapshot> List(string source, CancellationToken ct = default) => ParseList(Run(ct, "list", source));

    /// <summary>Migawki odebrane w celu: identyfikator (numer snappera albo nazwa) i ścieżka podwolumenu.</summary>
    public static List<(string Id, string Path)> Received(string target, CancellationToken ct = default) =>
        Run(ct, "received", target).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t')).Where(f => f.Length == 3 && f[0] == "received").Select(f => (f[1], f[2])).ToList();

    /// <summary>btrfs send (przyrostowo od <paramref name="parent"/>, gdy podany) | btrfs receive do <c>&lt;cel&gt;/&lt;id&gt;</c>.</summary>
    public static string Send(string snapshot, string? parent, string target, CancellationToken ct = default) =>
        LastLine(Run(ct, "send", snapshot, parent ?? "-", target));

    public static void DeleteReceived(string target, string id, CancellationToken ct = default) => Run(ct, "delete-received", target, id);

    // ------------------------------------------------------------------ wcześniejsze wersje plików

    /// <summary>Czy pomocnik ma pozwolenie na ten podwolumen (konfigurację może czytać każdy).</summary>
    public static bool HasSource(string source)
    {
        try
        {
            return File.ReadLines(ConfigPath).Select(l => l.Trim()).Where(l => l.StartsWith("source=", StringComparison.Ordinal))
                .Any(l => PathUtil.SamePath(l["source=".Length..].Split(" #")[0].Trim(), source));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Wersje pliku w migawkach, których ten użytkownik sam nie przejrzy. Pomocnik czyta z jego prawami, nie z prawami roota.</summary>
    internal static IReadOnlyList<FileVersion> Versions(string source, string relative, CancellationToken ct)
    {
        string output;
        try { output = Run(ct, "versions", source, relative); }
        catch (RootHelperException ex) when (ex.Message.StartsWith("nieznana operacja", StringComparison.Ordinal)) // i18n: bez tłumaczenia
        {
            throw new RootHelperException(L.T("Zainstalowany pomocnik roota jest starszy i nie czyta wersji plików. Zainstaluj go jeszcze raz tym samym poleceniem."), ex.ExitCode);
        }
        return ParseVersions(output, source, relative);
    }

    /// <summary>Wiersze „rodzaj\tid\tdata\trozmiar\tczas modyfikacji\tprawa\tf albo d”.</summary>
    internal static List<FileVersion> ParseVersions(string output, string source, string relative)
    {
        var found = new List<FileVersion>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split('\t');
            if (f.Length != 7 || !long.TryParse(f[3], out var size) || !long.TryParse(f[4], out var seconds)) continue;
            var (kind, id, mode) = (f[0], f[1], f[5]);
            bool snapper = kind == "snapper", folder = f[6] == "d";
            if ((snapper ? SnapshotVersions.SnapperTime(f[2]) : SnapshotVersions.OwnTime(id)) is not { } taken) continue;
            var modified = FileDate.FromUnix(seconds);
            found.Add(new FileVersion(SnapshotVersions.Name(snapper, id), taken, modified, folder ? 0 : size, folder)
            {
                Extract = folder ? null : (into, ct) =>
                {
                    var target = Path.Combine(into, Path.GetFileName(relative));
                    ReadTo(target, ct, "read", source, kind, id, relative);
                    File.SetLastWriteTime(target, modified);
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(target, (UnixFileMode)(Convert.ToInt32(mode, 8) & 0x1FF));
                    return target;
                },
            });
        }
        return found;
    }

    /// <summary>Uruchomienie, którego wyjście idzie do pliku (testy podmieniają jak <see cref="Runner"/>).</summary>
    internal static Func<IReadOnlyList<string>, ProcessStartInfo> Start = args =>
    {
        var psi = new ProcessStartInfo("pkexec");
        psi.ArgumentList.Add(HelperPath);
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    };

    static void ReadTo(string target, CancellationToken ct, params string[] args)
    {
        var psi = Start(args);
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.StandardErrorEncoding = Encoding.UTF8;
        using var p = Process.Start(psi) ?? throw new IOException(L.T("Nie udało się uruchomić pkexec."));
        var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            using var file = new FileStream(target, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = OperatingSystem.IsWindows() ? null : UnixFileMode.UserRead | UnixFileMode.UserWrite });
            p.StandardOutput.BaseStream.CopyToAsync(file, 1 << 20, ct).GetAwaiter().GetResult();
        }
        catch
        {
            // Roota nie da się zabić, ale po zamknięciu wyjścia sam się skończy.
            p.StandardOutput.Close();
            try { p.Kill(true); } catch { }
            File.Delete(target);
            throw;
        }
        p.WaitForExit();
        if (p.ExitCode == 0) return;
        File.Delete(target);
        throw Failed(p.ExitCode, errors.GetAwaiter().GetResult());
    }

    static string LastLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";

    /// <summary>Wyjście <c>list</c>: „rodzaj\tid\tdata\tścieżka” (data snappera „2026-12-19 10:47:01”, UTC).</summary>
    public static List<BtrfsSnapshot> ParseList(string output)
    {
        var list = new List<BtrfsSnapshot>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split('\t');
            if (f.Length != 4 || f[0] is not ("snapper" or "own")) continue;
            DateTime? when = DateTime.TryParseExact(f[2].Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;
            if (when == null && f[0] == "own" && DateTime.TryParseExact(f[1], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var o))
                when = o.ToUniversalTime();
            list.Add(new BtrfsSnapshot(f[0], f[1], when, f[3]));
        }
        return list.OrderBy(s => s.Order).ToList();
    }
}
