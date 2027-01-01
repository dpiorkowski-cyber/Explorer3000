using System.Diagnostics;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Błąd polecenia rclone: kod wyjścia i ostatnie wiersze komunikatu.</summary>
public sealed class RcloneException(int exitCode, string message) : IOException(message)
{
    public int ExitCode { get; } = exitCode;

    /// <summary>Kody rclone 3 (brak folderu) i 4 (brak pliku).</summary>
    public bool NotFound => ExitCode is 3 or 4;
}

/// <summary>
/// Uruchamianie rclone bez powłoki (<see cref="ProcessStartInfo.ArgumentList"/>): synchronizacja z remote jako celem (D32).
/// Środowisko (np. <c>RCLONE_PASSWORD_COMMAND</c>, <c>RCLONE_CONFIG</c>) przechodzi do rclone bez zmian.
/// </summary>
public static class RcloneCli
{
    /// <summary>Program rclone; zmienna <c>EXPLORER3000_RCLONE</c> wskazuje inny (np. w testach).</summary>
    public static string Exe => Environment.GetEnvironmentVariable("EXPLORER3000_RCLONE") is { Length: > 0 } e ? e : "rclone";

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromHours(6);

    /// <summary>Uruchamia rclone; kod różny od 0 = <see cref="RcloneException"/>. Anulowanie zabija proces.</summary>
    public static string Run(IEnumerable<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var (code, stdout, stderr) = RunRaw(args, ct, timeout);
        if (code != 0) throw new RcloneException(code, Describe(code, stderr));
        return stdout;
    }

    public static (int Code, string Stdout, string Stderr) RunRaw(IEnumerable<string> args, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process p;
        try
        {
            p = Process.Start(psi) ?? throw new IOException(L.T("Nie udało się uruchomić rclone."));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new IOException(L.T("Nie znaleziono programu rclone. Zainstaluj go (Linux: pakiet rclone; Windows: rclone.org) i spróbuj ponownie."));
        }
        using (p)
        {
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var reg = ct.Register(() => Kill(p));
            if (!p.WaitForExit(timeout ?? DefaultTimeout))
            {
                Kill(p);
                p.WaitForExit();
                throw new TimeoutException(L.T("rclone nie odpowiedział w wyznaczonym czasie."));
            }
            p.WaitForExit();
            ct.ThrowIfCancellationRequested();
            return (p.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
        }
    }

    static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
    }

    /// <summary>Komunikat z wyjścia błędów: ostatnie wiersze bez daty i poziomu („2026/12/19 12:00:00 ERROR : ”).</summary>
    public static string Describe(int code, string stderr)
    {
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(StripPrefix).Where(l => l.Length > 0).TakeLast(3).ToList();
        return lines.Count > 0 ? string.Join(" ", lines) : L.T($"rclone zgłosił błąd i nie podał przyczyny (kod {code})");
    }

    /// <summary>„2026/12/19 14:05:22 NOTICE: Failed to lsjson: directory not found” → „Failed to lsjson: directory not found”.</summary>
    static string StripPrefix(string line)
    {
        var m = System.Text.RegularExpressions.Regex.Match(line, @"^\d{4}/\d\d/\d\d \d\d:\d\d:\d\d\s+(?:[A-Z]+\s*:\s*)?");
        return m.Success ? line[m.Length..].Trim() : line;
    }

    /// <summary>Zdalne lokalizacje z typami (<c>rclone listremotes --long</c>, także zdefiniowane w zmiennych środowiskowych).</summary>
    public static List<RcloneRemote> Remotes(CancellationToken ct = default) =>
        Rclone.ParseRemotes(Run(["listremotes", "--long"], ct, TimeSpan.FromSeconds(20)));
}
