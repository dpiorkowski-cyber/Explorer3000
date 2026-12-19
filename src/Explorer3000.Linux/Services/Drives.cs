using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Dyski jak w „Ten komputer” w Windows: niezamontowane partycje (<c>lsblk</c>), montowanie bez roota przez
/// udisks (<c>udisksctl</c>; okno hasła pokazuje polkit systemu, gdy jest potrzebne), odmontowanie i montowanie na
/// stałe wpisem w <c>/etc/fstab</c> przez pkexec (decyzja D25: kopia fstab, sprawdzenie <c>findmnt --verify</c>
/// przed podmianą). Zaszyfrowane LUKS odblokowuje system (<c>udisksctl unlock</c> w terminalu) - Explorer3000 nie
/// pyta o hasło dysku i go nie zna.
/// </summary>
public static partial class Drives
{
    [DllImport("libc")] static extern uint getuid();
    [DllImport("libc")] static extern uint getgid();

    /// <summary>Niezamontowane partycje z systemem plików (pusta lista bez lsblk).</summary>
    public static List<BlockDevice> Unmounted()
    {
        var json = Desktop.Capture("lsblk", "-J", "-b", "-o", BlockDevices.LsblkColumns);
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return BlockDevices.Unmounted(BlockDevices.Parse(json)); }
        catch { return []; }
    }

    /// <summary>Urządzenie po ścieżce /dev (np. źródło zamontowanego dysku).</summary>
    public static BlockDevice? Find(string devicePath)
    {
        var json = Desktop.Capture("lsblk", "-J", "-b", "-o", BlockDevices.LsblkColumns);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return BlockDevices.Parse(json).FirstOrDefault(d => d.Path == devicePath); }
        catch { return null; }
    }

    [GeneratedRegex(@" at (.+?)\.?\s*$", RegexOptions.Multiline)]
    private static partial Regex MountedAt();

    /// <summary>Montuje partycję (udisks). Zwraca punkt montowania albo null (komunikat już pokazany).</summary>
    public static async Task<string?> MountAsync(Window owner, BlockDevice d)
    {
        if (d.IsLocked)
        {
            if (await Dialogs.Confirm(owner, L.T("Zaszyfrowany dysk"),
                    L.T($"„{d.Name}” jest zaszyfrowany (LUKS). Hasło podasz w oknie terminala - trafia prosto do systemu (udisks), Explorer3000 go nie widzi.\n\nPo odblokowaniu dysk pojawi się na liście jako zwykła partycja."),
                    L.T("Odblokuj w terminalu"), L.T("Anuluj")))
            {
                if (Desktop.RunInTerminal(["udisksctl", "unlock", "-b", d.Path], "/", L.T("Odblokowanie dysku")) is { } error) App.Ops.Warn(error);
            }
            return null;
        }
        var (code, output) = await RunAsync("udisksctl", ["mount", "-b", d.Path]);
        if (code != 0)
        {
            App.Ops.Warn(L.T($"Nie udało się zamontować {d.Name}:\n{output.Trim()}"));
            return null;
        }
        var m = MountedAt().Match(output);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    /// <summary>Odmontowuje (udisks). Zwraca null albo opis błędu.</summary>
    public static async Task<string?> UnmountAsync(string devicePath)
    {
        var (code, output) = await RunAsync("udisksctl", ["unmount", "-b", devicePath]);
        return code == 0 ? null : output.Trim();
    }

    /// <summary>
    /// „Zamontuj na stałe…”: punkt montowania (domyślnie /mnt/etykieta), podgląd wiersza fstab, zapis przez pkexec.
    /// Zwraca punkt montowania po udanym zapisie.
    /// </summary>
    public static async Task<string?> MountPermanentlyAsync(Window owner, BlockDevice d)
    {
        if (d.IsLocked)
        {
            App.Ops.Warn(L.T("Zaszyfrowany dysk najpierw odblokuj (prawy klik → Zamontuj). Montowanie LUKS na stałe wymaga też wpisu w /etc/crypttab - tego Explorer3000 nie zmienia."));
            return null;
        }
        if (Desktop.Which("pkexec") == null)
        {
            App.Ops.Warn(L.T("Brak pkexec (polkit) - nie da się zmienić /etc/fstab z programu."));
            return null;
        }
        var suggested = BlockDevices.SuggestedMountPoint(d);
        var mountPoint = (await Dialogs.Input(owner, L.T("Zamontuj na stałe"),
            L.T($"Gdzie montować „{d.Name}” przy każdym starcie systemu? (folder pod /mnt albo /media)"), suggested))?.Trim();
        if (string.IsNullOrEmpty(mountPoint)) return null;
        if (!BlockDevices.IsSafeMountPoint(mountPoint))
        {
            App.Ops.Warn(L.T("Punkt montowania musi być folderem pod /mnt albo /media (np. /mnt/dane)."));
            return null;
        }
        string fstab;
        try { fstab = await File.ReadAllTextAsync("/etc/fstab"); }
        catch { fstab = ""; }
        if (BlockDevices.FstabConflict(fstab, d, mountPoint) is { } conflict)
        {
            App.Ops.Warn(conflict);
            return null;
        }
        var line = BlockDevices.FstabLine(d, mountPoint, getuid(), getgid());
        if (line == null)
        {
            App.Ops.Warn(L.T($"Nie umiem przygotować wpisu fstab dla systemu plików „{d.FsType}” (albo dysk nie ma UUID)."));
            return null;
        }
        if (!await Dialogs.Confirm(owner, L.T("Zamontuj na stałe"),
                L.T($"Do /etc/fstab zostanie dopisany wiersz:\n\n{line}\n\n• kopia obecnego pliku: /etc/fstab.explorer3000-<data>\n• nofail: brak dysku nie zatrzyma startu systemu\n• montowanie przy pierwszym otwarciu folderu {mountPoint}\n\nPotrzebne hasło administratora."),
                L.T("Zapisz"), L.T("Anuluj")))
            return null;

        // Dysk zamontowany teraz przez udisks (/run/media/…) najpierw odmontowujemy - potem zamontuje go system.
        if (d.IsMounted && await UnmountAsync(d.Path) is { } busy)
        {
            App.Ops.Warn(L.T($"Najpierw zamknij pliki z tego dysku - nie udało się go odmontować:\n{busy}"));
            return null;
        }
        // Skrypt stały; ścieżka i wiersz tylko jako argumenty ($1, $2), nigdy w treści skryptu.
        const string script = """
            set -e
            b="/etc/fstab.explorer3000-$(date +%Y%m%d-%H%M%S)"
            cp -p /etc/fstab "$b"
            mkdir -p "$1"
            t=$(mktemp /etc/.fstab.explorer3000.XXXXXX)
            cat /etc/fstab > "$t"
            printf '%s\n' "$2" >> "$t"
            if ! findmnt --verify --tab-file "$t" >/dev/null 2>&1; then
              findmnt --verify --tab-file "$t" 2>&1 | tail -n 5
              rm -f "$t"
              exit 3
            fi
            chmod 644 "$t"
            mv "$t" /etc/fstab
            systemctl daemon-reload
            systemctl start "$(systemd-escape -p --suffix=automount "$1")" 2>/dev/null || mount "$1"
            ls "$1" >/dev/null 2>&1 || true
            """; // i18n: bez tłumaczenia
        var (code, output) = await RunAsync("pkexec", ["/bin/sh", "-c", script, "sh", mountPoint, line]);
        switch (code)
        {
            case 0:
                App.Ops.Status(L.T($"Dysk montowany na stałe w {mountPoint}"));
                return mountPoint;
            case 126:
                App.Ops.Status(L.T("Anulowano podawanie hasła."));
                return null;
            case 3:
                App.Ops.Warn(L.T($"fstab po zmianie nie przeszedł sprawdzenia (findmnt --verify) - nic nie zmieniono:\n{output.Trim()}"));
                return null;
            default:
                App.Ops.Warn(L.T($"Nie udało się zapisać /etc/fstab (kod {code}):\n{output.Trim()}"));
                return null;
        }
    }

    static async Task<(int Code, string Output)> RunAsync(string program, IEnumerable<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            return (p.ExitCode, await stdout + await stderr);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
