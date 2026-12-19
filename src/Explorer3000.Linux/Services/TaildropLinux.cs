using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Taildrop przez program <c>tailscale</c>: lista urządzeń, wysłanie plików (<c>tailscale file cp</c>) i odbiór
/// czekających plików do folderu (<c>tailscale file get --conflict=rename</c>). Na Linuksie użytkownik musi być
/// operatorem tailscaled (jednorazowo <c>sudo tailscale set --operator=$USER</c>) - program to tylko podpowiada.
/// </summary>
public static class TaildropLinux
{
    public static bool Available => Desktop.Which("tailscale") != null;

    public const string OperatorHint = "sudo tailscale set --operator=$USER"; // i18n: bez tłumaczenia

    public static async Task<(List<TaildropTarget> Targets, string? Error)> TargetsAsync()
    {
        var (code, stdout, stderr) = await RunAsync(["file", "cp", "--targets"], TimeSpan.FromSeconds(8));
        if (code != 0) return ([], Explain(stderr, code));
        return (Taildrop.ParseTargets(stdout), null);
    }

    /// <summary>Wysyła pliki; null = sukces, inaczej opis błędu.</summary>
    public static async Task<string?> SendAsync(IReadOnlyList<string> files, TaildropTarget target)
    {
        var args = new List<string> { "file", "cp" };
        args.AddRange(files);
        args.Add(target.Address + ":");
        var (code, _, stderr) = await RunAsync(args, TimeSpan.FromHours(2));
        return code == 0 ? null : Explain(stderr, code);
    }

    /// <summary>Odbiera czekające pliki do folderu; zwraca (liczba nowych plików, błąd).</summary>
    public static async Task<(int Count, string? Error)> ReceiveAsync(string folder)
    {
        int before = SafeCount(folder);
        var (code, _, stderr) = await RunAsync(["file", "get", "--conflict=rename", folder], TimeSpan.FromMinutes(30));
        if (code != 0) return (0, Explain(stderr, code));
        return (Math.Max(0, SafeCount(folder) - before), null);
    }

    static int SafeCount(string folder)
    {
        try { return Directory.EnumerateFileSystemEntries(folder).Count(); }
        catch { return 0; }
    }

    static string Explain(string stderr, int code)
    {
        if (Taildrop.IsAccessDenied(stderr))
            return L.T($"Tailscale nie pozwala temu użytkownikowi na Taildrop. Raz, w terminalu:\n{OperatorHint}");
        var text = stderr.Trim();
        if (code == -2) return L.T("tailscale nie odpowiedział na czas.");
        return text.Length > 0 ? text : L.T($"tailscale zakończył się kodem {code}.");
    }

    static async Task<(int Code, string Stdout, string Stderr)> RunAsync(IEnumerable<string> args, TimeSpan timeout)
    {
        try
        {
            var psi = new ProcessStartInfo("tailscale")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return (-2, "", "");
            }
            return (p.ExitCode, await stdout, await stderr);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
