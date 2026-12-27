using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Bezpiecznie odłącz”: odmontowanie wszystkich partycji dysku, zamknięcie LUKS i wyłączenie zasilania (udisks).
/// Otwarty obraz dysku odłącza się tak samo, tylko na końcu puszcza swój plik.
/// Nic nie dzieje się na siłę: gdy z dysku korzysta program, użytkownik dowiaduje się który.
/// </summary>
public static partial class Drives
{
    /// <summary>Trwające odłączania (cały dysk). Tylko w wątku okna.</summary>
    static readonly HashSet<string> Ejecting = new(StringComparer.Ordinal);

    /// <summary>Odłącza cały dysk, na którym leży <paramref name="device"/>. Komunikaty pokazuje sam.</summary>
    /// <returns>True, gdy dysk można wyjąć.</returns>
    public static async Task<bool> EjectAsync(MainWindow window, string device)
    {
        var plan = await Task.Run(() => DriveEject.For(All(), device, Fmt.Size));
        if (plan == null)
        {
            App.Ops.Status(L.T("Tego dysku już nie ma."));
            return false;
        }
        if (!Ejecting.Add(plan.Disk)) return false; // drugie kliknięcie
        using var waiting = new CancellationTokenSource();
        string done = "";
        try
        {
            var points = plan.Mounted.SelectMany(d => d.MountPoints).ToList();
            if (await InUseAsync(plan.Name, points) is { } inUse)
            {
                App.Ops.Warn(inUse);
                return false;
            }
            _ = ShowEjectingAsync(plan, waiting.Token);
            foreach (var part in plan.Mounted)
                if (await UnmountAllAsync(part) is { } error)
                {
                    var now = await InUseAsync(plan.Name, points);
                    waiting.Cancel();
                    if (plan.Image) App.Ops.Warn(now ?? L.T($"Nie udało się odłączyć obrazu „{plan.Name}”:\n{error}"));
                    else App.Ops.Warn(now != null
                        ? now + "\n\n" + L.T("Nie wyjmuj go jeszcze.")
                        : L.T($"Nie udało się odłączyć dysku „{plan.Name}”, nie wyjmuj go jeszcze.\n\n{error}"));
                    return false;
                }
            foreach (var container in plan.Unlocked)
            {
                var (code, output) = await RunAsync("udisksctl", ["lock", "-b", container.Path]);
                if (code == 0) continue;
                waiting.Cancel();
                App.Ops.Warn(L.T($"Dysk „{plan.Name}” jest odmontowany, ale nie udało się go zamknąć (LUKS):\n{output.Trim()}"));
                return false;
            }
            if (plan.Image)
            {
                var failed = await ReleaseImageAsync(plan.Disk);
                waiting.Cancel();
                if (failed != null)
                {
                    App.Ops.Warn(L.T($"Nie udało się odłączyć obrazu „{plan.Name}”:\n{failed}"));
                    return false;
                }
                done = L.T($"Obraz „{plan.Name}” jest odłączony. Jego plik został na swoim miejscu.");
                window.ShowToast(done, null, null);
                return true;
            }
            var drive = await Udisks.DriveOfAsync(plan.Disk);
            bool off = false;
            if (drive != null && DriveEject.PowersOff(drive.CanPowerOff, drive.Media))
            {
                var (code, output) = await RunAsync("udisksctl", ["power-off", "-b", plan.Disk]);
                off = code == 0;
                if (!off) ErrorLog.WriteShown("udisksctl power-off: " + output.Trim()); // i18n: bez tłumaczenia
            }
            waiting.Cancel();
            done = off || drive?.CanPowerOff != true
                ? L.T($"Dysk „{plan.Name}” można teraz wyjąć.")
                : L.T($"Dysk „{plan.Name}” jest odmontowany. Wyjmij go, gdy przestanie migać.");
            window.ShowToast(done, null, null);
            return true;
        }
        finally
        {
            waiting.Cancel();
            App.Ops.Status(done); // powiadomienie znika po chwili, a to odpowiedź na „czy mogę go wyjąć”
            Ejecting.Remove(plan.Disk);
        }
    }

    /// <summary>
    /// Puszcza plik obrazu. Obraz otwarty w tym programie robi to sam chwilę po odmontowaniu, podłączony inaczej
    /// (np. poleceniem) trzeba odłączyć. Null albo opis błędu.
    /// </summary>
    static async Task<string?> ReleaseImageAsync(string loop)
    {
        for (int i = 0; i < 5; i++)
        {
            if (await Task.Run(() => DiskImages.FileOf(loop)) == null) return null;
            await Task.Delay(200);
        }
        var (_, output) = await RunAsync("udisksctl", ["loop-delete", "-b", loop]);
        return await Task.Run(() => DiskImages.FileOf(loop)) == null ? null : output.Trim();
    }

    /// <summary>
    /// Odmontowuje dysk ze wszystkich miejsc (podwoluminy btrfs bywają zamontowane kilka razy, a udisks zdejmuje po jednym).
    /// Null albo opis błędu.
    /// </summary>
    static async Task<string?> UnmountAllAsync(BlockDevice part)
    {
        for (int left = part.MountPoints.Count; ; left--)
        {
            if (await UnmountAsync(part.Path) is { } error)
                return await Task.Run(() => Find(part.Path)) is { IsMounted: true } ? error : null; // odmontował go w tej chwili ktoś inny
            if (await Task.Run(() => Find(part.Path)) is not { IsMounted: true }) return null;
            if (left <= 0) return L.T("Inny program od razu montuje go z powrotem.");
        }
    }

    /// <summary>Co trzyma dysk i co z tym zrobić; null, gdy nic (z widocznych).</summary>
    public static async Task<string?> InUseAsync(string name, IReadOnlyList<string> points)
    {
        var working = await App.Ops.WorkingOnAsync(points);
        if (working.Count > 0) return MountUsers.Reason(name, working, [], Environment.ProcessId);
        for (int attempt = 0; ; attempt++)
        {
            var users = await Task.Run(() => MountUsers.Find(points));
            // Sam Explorer3000: miniatura albo podgląd kończy się po chwili, trwające kopiowanie nie.
            if (attempt < 6 && users.Count > 0 && users.All(u => u.Pid == Environment.ProcessId))
            {
                await Task.Delay(500);
                continue;
            }
            return MountUsers.Reason(name, [], users, Environment.ProcessId);
        }
    }

    /// <summary>Zapis tego, co czekało w pamięci, trwa na wolnym pendrive nawet kilka minut: bez napisu ktoś wyjąłby go za wcześnie.</summary>
    static async Task ShowEjectingAsync(DriveEject plan, CancellationToken done)
    {
        var name = plan.Name;
        App.Ops.Status(L.T($"Odłączanie: {name}…"));
        if (plan.Image) return;
        try { await Task.Delay(3000, done); }
        catch (OperationCanceledException) { return; }
        App.Ops.Status(L.T($"Odłączanie: {name}. Trwa zapisywanie danych, nie wyjmuj go jeszcze."));
    }
}
