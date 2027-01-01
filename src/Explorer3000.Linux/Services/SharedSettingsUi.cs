using Avalonia.Controls;
using Avalonia.Threading;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Synchronizacja wspólnych ustawień w oknie programu (logika: <see cref="SharedSettingsSync"/>).</summary>
public static class SharedSettingsUi
{
    /// <summary>Po zastosowaniu zmian z drugiego komputera (wątek UI): panele odświeżają listy.</summary>
    public static event Action? Applied;

    /// <summary>Synchronizacja trwa albo pyta użytkownika.</summary>
    public static bool Running => _running;

    static bool _running;

    static SharedSettingsOptions Options => App.Config.SharedSettings;

    static List<ISharedSection> Sections() =>
        [new SharedHosts(App.Hosts), new SharedFavorites(App.Config), new SharedThemes(), new SharedKeys(App.Config), new SharedSearches(App.Config)];

    /// <summary>Po starcie, gdy włączone. Przy zablokowanej bazie hostów czeka na pierwsze odblokowanie.</summary>
    public static void OnStart()
    {
        if (!Options.AtStart || string.IsNullOrEmpty(Options.Folder) || AdminMode.Active) return;
        if (!App.Hosts.IsLocked)
        {
            Quiet();
            return;
        }
        void Unlocked()
        {
            if (App.Hosts.IsLocked) return;
            App.Hosts.Changed -= Unlocked;
            Dispatcher.UIThread.Post(Quiet);
        }
        App.Hosts.Changed += Unlocked;
    }

    static async void Quiet()
    {
        try
        {
            var message = await RunAsync(null);
            if (message != null) App.Ops.Status(message);
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "shared-settings");
        }
    }

    /// <summary>
    /// Jedna synchronizacja. <paramref name="owner"/> null = sama przy starcie: o nic nie pyta, a gdy trzeba by zapytać,
    /// niczego nie zmienia. Zwraca komunikat dla użytkownika (null = nic do powiedzenia).
    /// </summary>
    public static async Task<string?> RunAsync(Window? owner)
    {
        var folder = Options.Folder;
        if (string.IsNullOrEmpty(folder)) return owner == null ? null : L.T("Wybierz folder wspólnych ustawień.");
        if (_running) return owner == null ? null : L.T("Synchronizacja już trwa.");
        _running = true;
        try
        {
            var secrets = Remote.Secrets;
            var password = await Task.Run(() => secrets?.Get(SharedSettingsSync.SecretTarget));
            if (string.IsNullOrEmpty(password)) return L.T("Wspólne ustawienia: brak zapamiętanego hasła pliku. Ustaw je jeszcze raz.");
            var sync = new SharedSettingsSync(folder, password);
            var state = await Task.Run(sync.Load);
            if (state.FileMissing)
            {
                if (owner == null) return L.T("Wspólne ustawienia: pliku nie ma w folderze (może jeszcze się nie pobrał).");
                if (!await Dialogs.Confirm(owner, L.T("Wspólne ustawienia"),
                        L.T($"W folderze nie ma już pliku wspólnych ustawień:\n{sync.FilePath}\n\nUtworzyć go od nowa z ustawień tego komputera?"),
                        L.T("Utwórz"), L.T("Anuluj")))
                    return null;
            }
            var plan = sync.Prepare(state, Sections());
            while (owner != null && plan.Conflicts.Count > 0)
            {
                if (await SharedConflictsWindow.AskAsync(owner, plan) is not { } choices) return null;
                var seen = state;
                state = await Task.Run(sync.Load);
                plan = sync.Prepare(state, Sections(), state.SameFile(seen) ? choices : null); // plik zmienił się w trakcie: pytanie od nowa
            }
            if (plan.MassDelete.Count > 0)
            {
                if (owner == null) return L.T("Wspólne ustawienia: dużo elementów miałoby zniknąć, więc nic nie zmieniłem. Otwórz okno wspólnych ustawień i zsynchronizuj ręcznie.");
                if (!await Dialogs.Confirm(owner, L.T("Wspólne ustawienia"),
                        L.T("Synchronizacja usunie dużo elementów (na tym komputerze albo we wspólnym pliku). Sprawdź listę niżej, bo tego nie da się cofnąć z tego okna. Usunąć?"),
                        L.T("Usuń"), L.T("Anuluj"), string.Join("\n", plan.MassDelete)))
                    return null;
            }
            var report = sync.Apply(plan, () => ConfigService.TrySave(App.Config));
            Keys.Reload(); // własne skróty z drugiego komputera
            Applied?.Invoke();
            await Task.Run(() => sync.Store(plan));
            return owner == null ? report.Headline : report.Details;
        }
        catch (Exception ex) when (ex is SharedSettingsException or WrongPasswordException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return L.T($"Wspólne ustawienia: {SystemMessages.Explain(ex)}");
        }
        finally
        {
            _running = false;
        }
    }
}
