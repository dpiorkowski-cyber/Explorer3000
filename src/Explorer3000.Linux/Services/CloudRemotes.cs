using System.Diagnostics;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Stan listy rclone: brak programu, błąd (np. zaszyfrowana konfiguracja bez hasła) albo lista.</summary>
public sealed record CloudRemotesState(bool Installed, string? Error, IReadOnlyList<RcloneRemote> Remotes, IReadOnlyList<BisyncFolder> Bisync)
{
    public static readonly CloudRemotesState None = new(false, null, [], []);
}

/// <summary>
/// rclone w „Chmura” (D26): lista zdalnych lokalizacji (w tle, z limitem czasu - rclone potrafi czekać na sieć albo
/// hasło), montowanie kliknięciem w <c>~/Chmura/&lt;nazwa&gt;</c> (<c>rclone mount --daemon</c>), odłączanie
/// (<c>fusermount3 -u</c>). Konfiguracji rclone (z tokenami) program nie czyta - tylko woła rclone.
/// </summary>
public static class CloudRemotes
{
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Ścieżka do rclone: PATH albo ~/.local/bin (instalacja skryptem rclone bez roota).</summary>
    public static string? Program()
    {
        if (Desktop.Which("rclone") is { } p) return p;
        var local = Path.Combine(Home, ".local", "bin", "rclone");
        return File.Exists(local) ? local : null;
    }

    /// <summary>Lista zdalnych lokalizacji i folderów bisync. Wołać w tle (do kilku sekund).</summary>
    public static CloudRemotesState Load()
    {
        var rclone = Program();
        if (rclone == null) return CloudRemotesState.None;
        var (code, stdout, stderr) = Run(rclone, ["listremotes", "--long"], TimeSpan.FromSeconds(6));
        if (code != 0)
        {
            var msg = stderr.Contains("password", StringComparison.OrdinalIgnoreCase) || stderr.Contains("encrypted", StringComparison.OrdinalIgnoreCase)
                ? L.T("Konfiguracja rclone jest zaszyfrowana - uruchom program z ustawionym RCLONE_PASSWORD_COMMAND albo RCLONE_CONFIG_PASS.")
                : code == -2 ? L.T("rclone nie odpowiedział w ciągu 6 s.")
                : L.T($"rclone listremotes: {Last(stderr)}");
            return new CloudRemotesState(true, msg, [], []);
        }
        var remotes = Rclone.ParseRemotes(stdout);
        List<BisyncFolder> bisync = [];
        try
        {
            var dir = Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } c ? c : Path.Combine(Home, ".cache"), "rclone", "bisync");
            if (Directory.Exists(dir))
                bisync = Rclone.ParseBisync(Directory.EnumerateFiles(dir, "*.path1.lst"), remotes.Select(r => r.Name).ToList(),
                    d => Directory.EnumerateDirectories(d).Select(Path.GetFileName)!);
        }
        catch { }
        return new CloudRemotesState(true, null, remotes, bisync);
    }

    /// <summary>Folder montowania zdalnej lokalizacji w ~/Chmura.</summary>
    public static string MountPoint(string remote) => Rclone.MountPoint(Home, remote);

    /// <summary>Montuje (rclone mount --daemon). Zwraca null albo opis błędu.</summary>
    public static async Task<string?> MountAsync(string remote, string dir)
    {
        if (Program() is not { } rclone) return L.T("Nie znaleziono programu rclone.");
        try
        {
            Directory.CreateDirectory(dir);
            if (Directory.EnumerateFileSystemEntries(dir).Any())
                return L.T($"Folder {dir} nie jest pusty - rclone montuje tylko w pustym folderze.");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        var (code, _, stderr) = await Task.Run(() => Run(rclone,
            ["mount", remote + ":", dir, "--daemon", "--daemon-wait", "20s", "--vfs-cache-mode", "full"], TimeSpan.FromSeconds(30)));
        return code == 0 ? null : code == -2 ? L.T("rclone nie podłączył chmury w ciągu 30 s. Sprawdź połączenie z internetem i spróbuj jeszcze raz.") : Last(stderr);
    }

    /// <summary>Pliki montowania rclone w <paramref name="dir"/>, które jeszcze czekają na wysłanie (0 = nie rclone albo nic).</summary>
    public static int PendingUploads(string dir)
    {
        var root = dir.TrimEnd('/');
        if (MountTable.Read().FirstOrDefault(m => m.Root == root) is not { } line || Rclone.RemoteOfMount(line) is not { } remote) return 0;
        var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } c ? c : Path.Combine(Home, ".cache");
        return Rclone.PendingUploads(Path.Combine(cache, "rclone", "vfsMeta", remote));
    }

    /// <summary>Odłącza (fusermount3 -u, z <paramref name="lazy"/> -uz: odłączenie po zamknięciu plików).</summary>
    public static async Task<string?> UnmountAsync(string dir, bool lazy)
    {
        var fusermount = Desktop.Which("fusermount3") ?? Desktop.Which("fusermount") ?? "fusermount3";
        var (code, _, stderr) = await Task.Run(() => Run(fusermount, [lazy ? "-uz" : "-u", dir], TimeSpan.FromSeconds(10)));
        return code == 0 ? null : Last(stderr);
    }

    static string Last(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? "" : string.Join("\n", lines.TakeLast(3));
    }

    /// <summary>Uruchamia bez wejścia (rclone nie zapyta o hasło); kod -2 = przekroczony czas (proces zabity).</summary>
    static (int Code, string Stdout, string Stderr) Run(string program, IEnumerable<string> args, TimeSpan timeout)
    {
        try
        {
            var psi = new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.Environment["RCLONE_ASK_PASSWORD"] = "false";
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(true); } catch { }
                return (-2, "", "");
            }
            // rclone mount --daemon: proces w tle mógłby trzymać otwarte wyjście - nie czekamy na nie dłużej niż 2 s.
            Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(2));
            return (p.ExitCode, stdout.IsCompleted ? stdout.Result : "", stderr.IsCompleted ? stderr.Result : "");
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
