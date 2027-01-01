using System.IO;
using System.Windows;
using System.Windows.Threading;
using Explorer3000.Dialogs;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Synchronizacja wspólnych ustawień w oknie programu (logika: <see cref="SharedSettingsSync"/>).</summary>
public static class SharedSettingsUi
{
    /// <summary>Po zastosowaniu zmian z drugiego komputera (wątek UI): okno odświeża listy.</summary>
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
        if (!Options.AtStart || string.IsNullOrEmpty(Options.Folder)) return;
        if (!App.Hosts.IsLocked)
        {
            Quiet();
            return;
        }
        void Unlocked()
        {
            if (App.Hosts.IsLocked) return;
            App.Hosts.Changed -= Unlocked;
            Application.Current.Dispatcher.BeginInvoke(Quiet, DispatcherPriority.Background);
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
                if (!Confirm(owner, L.T($"W folderze nie ma już pliku wspólnych ustawień:\n{sync.FilePath}\n\nUtworzyć go od nowa z ustawień tego komputera?"), L.T("Utwórz")))
                    return null;
            }
            var plan = sync.Prepare(state, Sections());
            while (owner != null && plan.Conflicts.Count > 0)
            {
                if (SharedConflictsDialog.Ask(owner, plan) is not { } choices) return null;
                var seen = state;
                state = await Task.Run(sync.Load);
                plan = sync.Prepare(state, Sections(), state.SameFile(seen) ? choices : null); // plik zmienił się w trakcie: pytanie od nowa
            }
            if (plan.MassDelete.Count > 0)
            {
                if (owner == null) return L.T("Wspólne ustawienia: dużo elementów miałoby zniknąć, więc nic nie zmieniłem. Otwórz okno wspólnych ustawień i zsynchronizuj ręcznie.");
                if (!Confirm(owner, L.T("Synchronizacja usunie dużo elementów (na tym komputerze albo we wspólnym pliku). Sprawdź listę niżej, bo tego nie da się cofnąć z tego okna. Usunąć?")
                        + "\n\n" + string.Join("\n", plan.MassDelete), L.T("Usuń")))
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
            return L.T($"Wspólne ustawienia: {ex.Message}");
        }
        finally
        {
            _running = false;
        }
    }

    static bool Confirm(Window owner, string text, string yes) =>
        new CautionDialog(L.T("Wspólne ustawienia"), text, yes) { Owner = owner }.ShowDialog() == true;
}
