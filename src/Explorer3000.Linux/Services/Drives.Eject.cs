using Avalonia.Controls;
using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Bezpiecznie odłącz”: odmontowanie wszystkich partycji dysku, zamknięcie LUKS i wyłączenie zasilania (udisks).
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
            if (await UsersAsync(plan) is { Length: > 0 } users)
            {
                App.Ops.Warn(L.T($"Dysku „{plan.Name}” używa teraz: {users}.\n\nZamknij w tych programach pliki i foldery z tego dysku i spróbuj ponownie. Niczego jeszcze nie odmontowano."));
                return false;
            }
            _ = ShowEjectingAsync(plan.Name, waiting.Token);
            foreach (var part in plan.Mounted)
                if (await UnmountAllAsync(part) is { } error)
                {
                    var now = await UsersAsync(plan);
                    waiting.Cancel();
                    App.Ops.Warn(now.Length > 0
                        ? L.T($"Dysku „{plan.Name}” używa teraz: {now}.\n\nNie wyjmuj go jeszcze.")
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

    /// <summary>Programy trzymające coś na tym dysku, po przecinku; pusty tekst, gdy żaden (z widocznych).</summary>
    static async Task<string> UsersAsync(DriveEject plan)
    {
        var points = plan.Mounted.SelectMany(d => d.MountPoints).ToList();
        for (int attempt = 0; ; attempt++)
        {
            var users = await Task.Run(() => MountUsers.Find(points));
            // Sam Explorer3000: miniatura albo podgląd kończy się po chwili, trwające kopiowanie nie.
            if (attempt < 6 && users.Count > 0 && users.All(u => u.Pid == Environment.ProcessId))
            {
                await Task.Delay(500);
                continue;
            }
            return string.Join(", ", users.Select(u => u.Pid == Environment.ProcessId ? L.T("Explorer3000 (kopiowanie albo podgląd)") : u.Name).Distinct());
        }
    }

    /// <summary>Zapis tego, co czekało w pamięci, trwa na wolnym pendrive nawet kilka minut: bez napisu ktoś wyjąłby go za wcześnie.</summary>
    static async Task ShowEjectingAsync(string name, CancellationToken done)
    {
        App.Ops.Status(L.T($"Odłączanie: {name}…"));
        try { await Task.Delay(3000, done); }
        catch (OperationCanceledException) { return; }
        App.Ops.Status(L.T($"Odłączanie: {name}. Trwa zapisywanie danych, nie wyjmuj go jeszcze."));
    }
}
