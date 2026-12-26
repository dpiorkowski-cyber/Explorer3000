using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;
using Tmds.DBus.Protocol;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Dyski jak w „Ten komputer” w Windows: niezamontowane partycje (<c>lsblk</c>), montowanie bez roota przez
/// udisks (<c>udisksctl</c>; okno hasła pokazuje polkit systemu, gdy jest potrzebne), odmontowanie i montowanie na
/// stałe wpisem w <c>/etc/fstab</c> przez pkexec (decyzja D25: kopia fstab, sprawdzenie <c>findmnt --verify</c>
/// przed podmianą). Zaszyfrowane LUKS odblokowuje system: kluczem z <c>/etc/crypttab</c>, a bez niego hasłem podanym
/// w terminalu (<c>udisksctl unlock</c>). Explorer3000 nie pyta o hasło dysku i go nie zna.
/// </summary>
public static partial class Drives
{
    [DllImport("libc")] static extern uint getuid();
    [DllImport("libc")] static extern uint getgid();

    /// <summary>Niezamontowane partycje z systemem plików (pusta lista bez lsblk).</summary>
    public static List<BlockDevice> Unmounted() => BlockDevices.Unmounted(All());

    /// <summary>Urządzenie po ścieżce /dev (np. źródło zamontowanego dysku).</summary>
    public static BlockDevice? Find(string devicePath) => All().FirstOrDefault(d => d.Path == devicePath);

    /// <summary>Wszystkie dyski i partycje (pusta lista bez lsblk).</summary>
    public static List<BlockDevice> All()
    {
        var json = Desktop.Capture("lsblk", "-J", "-b", "-o", BlockDevices.LsblkColumns);
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return BlockDevices.Parse(json); }
        catch { return []; }
    }

    [GeneratedRegex(@" at (.+?)\.?\s*$", RegexOptions.Multiline)]
    private static partial Regex MountedAt();

    /// <summary>
    /// Montuje partycję (udisks). Zwraca punkt montowania albo null (komunikat już pokazany). Dysk zamontowany
    /// w międzyczasie przez kogoś innego (Dolphin, automontowanie w Plasmie) to nie błąd: zwraca jego punkt.
    /// </summary>
    public static Task<string?> MountAsync(Window owner, BlockDevice d)
    {
        // Dwuklik i drugi panel: czekamy na trwające montowanie, zamiast zlecać drugie, które udisks odrzuci.
        if (Mounting.TryGetValue(d.Path, out var running))
        {
            App.Ops.Status(L.T($"Montowanie: {BlockDevices.DisplayName(d, Fmt.Size)}…")); // napis mógł już zniknąć
            return running;
        }
        Task<string?>? task = null;
        task = Run();
        if (!task.IsCompleted) Mounting[d.Path] = task;
        return task;

        async Task<string?> Run()
        {
            using var waiting = new CancellationTokenSource();
            try
            {
                if (d.IsLocked) return await UnlockAndMountAsync(owner, d);
                if (!await ConfirmBusyAsync(owner, d)) return null;
                _ = ShowWaitingAsync(d, waiting.Token);
                return await MountOnceAsync(owner, d);
            }
            finally
            {
                waiting.Cancel();
                if (!d.IsLocked) App.Ops.Status("");
                if (Mounting.TryGetValue(d.Path, out var current) && current == task) Mounting.Remove(d.Path); // przy haśle w terminalu może tu już być następne
            }
        }
    }

    /// <summary>
    /// Dysk właśnie kopiowany albo sprawdzany przez inny program (ntfsclone, dd): montowanie potrafi wtedy wisieć bez
    /// końca i ruszyć dopiero po nim, a zapis w trakcie psuje kopię dysku. Najpierw pytanie.
    /// </summary>
    static async Task<bool> ConfirmBusyAsync(Window owner, BlockDevice d)
    {
        // Zamontowany przed chwilą przez kogoś innego nie jest „zajęty”: MountOnceAsync tylko zwróci jego punkt.
        var program = await Task.Run(() => Find(d.Path) is { IsMounted: true } ? null : BlockDevices.UsedBy(d.Path, BlockDevices.CommandLines()));
        if (program == null) return true;
        return await Dialogs.Confirm(owner, L.T("Dysk jest zajęty"),
            L.T($"Dysku {BlockDevices.DisplayName(d, Fmt.Size)} używa teraz inny program ({program}).\n\nMontowanie może czekać, aż skończy, albo się nie udać. Jeśli to kopiowanie całego dysku, zamontowanie go w trakcie może zepsuć kopię."),
            L.T("Zamontuj mimo to"), L.T("Anuluj"));
    }

    /// <summary>
    /// Pasek stanu od pierwszej chwili: zajęty albo rozkręcający się dysk montuje się nawet kilkadziesiąt sekund
    /// i bez tego kliknięcie wyglądało, jakby nic nie zrobiło.
    /// </summary>
    static async Task ShowWaitingAsync(BlockDevice d, CancellationToken done)
    {
        var name = BlockDevices.DisplayName(d, Fmt.Size);
        App.Ops.Status(L.T($"Montowanie: {name}…"));
        try { await Task.Delay(5000, done); }
        catch (OperationCanceledException) { return; }
        App.Ops.Status(L.T($"Montowanie: {name} trwa dłużej niż zwykle. Dysk się rozkręca albo używa go inny program."));
    }

    /// <summary>Trwające montowania (ścieżka urządzenia). Tylko w wątku okna.</summary>
    static readonly Dictionary<string, Task<string?>> Mounting = new(StringComparer.Ordinal);

    /// <summary>Zaszyfrowany dysk: odblokowanie i montowanie tego, co jest w środku.</summary>
    static async Task<string?> UnlockAndMountAsync(Window owner, BlockDevice d)
    {
        var name = BlockDevices.DisplayName(d, Fmt.Size);
        var inside = await Task.Run(() => BlockDevices.Unlocked(All(), d.Path)); // mógł go już otworzyć ktoś inny
        if (inside == null)
        {
            App.Ops.Status(L.T($"Odblokowywanie: {name}…"));
            try
            {
                if (await Udisks.UnlockWithSystemKeyAsync(d.Path)) inside = await WaitForUnlockedAsync(d, TimeSpan.FromSeconds(10), default);
                else
                {
                    App.Ops.Status("");
                    return await UnlockInTerminalAsync(owner, d);
                }
            }
            catch (DBusErrorReplyException ex) when (ex.ErrorName == "org.freedesktop.UDisks2.Error.NotAuthorizedDismissed")
            {
                App.Ops.Status(L.T("Anulowano podawanie hasła."));
                return null;
            }
            catch (DBusExceptionBase ex)
            {
                App.Ops.Status("");
                inside = await Task.Run(() => BlockDevices.Unlocked(All(), d.Path)); // otwarty w tej samej chwili przez kopię albo Dolphina
                if (inside == null)
                {
                    App.Ops.Warn(L.T($"Nie udało się odblokować {name} kluczem z /etc/crypttab:\n{(ex as DBusErrorReplyException)?.ErrorMessage ?? ex.Message}"));
                    return null;
                }
            }
            App.Ops.Status("");
        }
        return await MountInsideAsync(owner, d, inside);
    }

    static async Task<string?> MountInsideAsync(Window owner, BlockDevice d, BlockDevice? inside)
    {
        if (inside == null) return null;
        if (inside.IsMounted) return inside.MountPoints[0];
        if (BlockDevices.HasUserData(inside)) return await MountOnceAsync(owner, inside);
        // LVM w środku: nie ma czego montować, a jego wolumeny same pojawią się na liście.
        App.Ops.Status(L.T($"Odblokowano: {BlockDevices.DisplayName(d, Fmt.Size)}"));
        return null;
    }

    /// <summary>Odblokowany dysk, z rozpoznanym już systemem plików, albo null po upływie czasu.</summary>
    static async Task<BlockDevice?> WaitForUnlockedAsync(BlockDevice d, TimeSpan limit, CancellationToken cancel)
    {
        for (var end = DateTime.UtcNow + limit; ;)
        {
            var inside = await Task.Run(() => BlockDevices.Unlocked(All(), d.Path));
            if (inside is { FsType: not null } || DateTime.UtcNow > end) return inside;
            try { await Task.Delay(500, cancel); }
            catch (OperationCanceledException) { return null; }
        }
    }

    /// <summary>Czekanie na hasło w terminalu. Następne kliknięcie zaszyfrowanego dysku kończy poprzednie.</summary>
    static CancellationTokenSource? _terminalWait;

    /// <summary>System nie ma klucza: hasło w terminalu, a po odblokowaniu dysk otwiera się tak jak zwykły.</summary>
    static async Task<string?> UnlockInTerminalAsync(Window owner, BlockDevice d)
    {
        if (!await Dialogs.Confirm(owner, L.T("Zaszyfrowany dysk"),
                L.T($"„{BlockDevices.DisplayName(d, Fmt.Size)}” jest zaszyfrowany (LUKS). Hasło podasz w oknie terminala - trafia prosto do systemu (udisks), Explorer3000 go nie widzi.\n\nPo odblokowaniu dysk otworzy się sam."),
                L.T("Odblokuj w terminalu"), L.T("Anuluj")))
            return null;
        if (Desktop.RunInTerminal(["udisksctl", "unlock", "-b", d.Path], "/", L.T("Odblokowanie dysku"), pauseOnlyOnError: true) is { } error)
        {
            App.Ops.Warn(error);
            return null;
        }
        _terminalWait?.Cancel();
        var wait = _terminalWait = new CancellationTokenSource();
        Mounting.Remove(d.Path); // zamknięty terminal nie może zablokować następnego kliknięcia
        var inside = await WaitForUnlockedAsync(d, TimeSpan.FromMinutes(3), wait.Token);
        return wait.IsCancellationRequested ? null : await MountInsideAsync(owner, d, inside);
    }

    static async Task<string?> MountOnceAsync(Window owner, BlockDevice d)
    {
        for (int attempt = 1; ; attempt++)
        {
            var (code, output) = await RunAsync("udisksctl", ["mount", "-b", d.Path]);
            // Punkt montowania mówi system, nie tekst udisksctl: bywa przetłumaczony, a „już zamontowany” to kod błędu.
            var now = await Task.Run(() => Find(d.Path));
            if (now is { IsMounted: true }) return now.MountPoints[0];
            if (code == 0) return MountedAt().Match(output) is { Success: true } m ? m.Groups[1].Value.Trim() : null;
            if (now != null && attempt < MountAttempts && BlockDevices.IsNotReadyYet(output))
            {
                await Task.Delay(500);
                continue;
            }
            // Inny program mógł zacząć montować ten sam dysk chwilę przed nami i jeszcze nie skończyć.
            await Task.Delay(700);
            now = await Task.Run(() => Find(d.Path));
            if (now is { IsMounted: true }) return now.MountPoints[0];
            var user = now == null ? null : await Task.Run(() => BlockDevices.UsedBy(d.Path, BlockDevices.CommandLines()));
            App.Ops.Warn(now == null
                ? L.T($"Dysk {d.Name} został odłączony.")
                : user != null
                    ? L.T($"Dysku {BlockDevices.DisplayName(d, Fmt.Size)} używa teraz inny program ({user}). Spróbuj ponownie, gdy skończy.\n\n{output.Trim()}")
                    : L.T($"Nie udało się zamontować {d.Name}:\n{output.Trim()}"));
            return null;
        }
    }

    /// <summary>Próby co pół sekundy, zanim udisks pozna dysk podłączony przed chwilą (dysk USB rozkręca się kilka sekund).</summary>
    const int MountAttempts = 12;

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
            App.Ops.Warn(L.T("Punkt montowania musi być folderem pod /mnt albo /media (np. /mnt/dysk)."));
            return null;
        }
        mountPoint = BlockDevices.RealMountPoint(mountPoint);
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
        var (code, output) = await RunAsync("pkexec", ["/bin/sh", "-c", BlockDevices.FstabScript.Replace("\r", ""), "sh", mountPoint, line]);
        switch (code)
        {
            case 0:
                App.Ops.Status(L.T($"Dysk montowany na stałe w {mountPoint}"));
                return mountPoint;
            case 126:
                App.Ops.Status(L.T("Anulowano podawanie hasła."));
                return null;
            case BlockDevices.FstabVerifyExit:
                App.Ops.Warn(L.T($"fstab po zmianie nie przeszedł sprawdzenia (findmnt --verify) - nic nie zmieniono:\n{output.Trim()}"));
                return null;
            case BlockDevices.FstabMountExit:
                App.Ops.Warn(L.T($"Wpis w /etc/fstab zapisany, ale dysk nie zamontował się teraz:\n{output.Trim()}"));
                return null;
            case BlockDevices.FstabPathExit:
                App.Ops.Warn(L.T($"Folder {mountPoint} prowadzi przez dowiązanie symboliczne - wybierz zwykły folder. Nic nie zmieniono."));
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
