using Explorer3000.Controls;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Microsoft.Win32;
using MessageBox = System.Windows.MessageBox;

namespace Explorer3000.Services;

/// <summary>
/// Hasło główne i okno „Baza hostów” (eksport, import, hasło główne, kopie zapasowe, blokada).
/// <see cref="Install"/> (z App.SetupRemote) podpina magazyn haseł <see cref="VaultSecretStore"/>, automatyczną blokadę
/// (bezczynność, Win+L, uśpienie) i kopie zapasowe. Sekcja „Hosty” woła <see cref="EnsureUnlockedAsync"/> i <see cref="Show"/>.
///
/// Blokada: klucz zerowany, baza i hasła zapomniane; połączenia z serwerami, które w tej sesji wzięły hasło z bazy,
/// są rozłączane (biblioteki trzymają hasło w pamięci, dopóki sesja żyje). Połączenie z trwającym kopiowaniem zostaje
/// do jego końca, a bezczynność w ogóle nie blokuje w trakcie kopiowania.
/// </summary>
public static class HostsVaultUi
{
    /// <summary>Pozycja w menu „Hosty” i w Ustawieniach (na górze, pogrubiona).</summary>
    public static string MenuHeader => L.T("Baza hostów: hasło główne, kopie zapasowe…");

    static VaultSecretStore? _vault;
    static AutoLock? _autoLock;
    static HostsBackupScheduler? _backups;
    static DispatcherTimer? _timer;
    static TaskCompletionSource<bool>? _pending;
    static HostsVaultDialog? _window;

    public static VaultSecretStore? Vault => _vault;
    public static HostsBackupScheduler? Backups => _backups;

    /// <summary>Widok magazynu haseł bez śledzenia (do eksportu, kopii, sprawdzenia hasła kopii).</summary>
    public static ISecretStore? Quiet => _vault?.Quiet ?? Remote.Secrets;

    /// <summary>Gdzie teraz trafiają zapamiętane hasła (do tekstów w oknach).</summary>
    public static string SecretsPlace => App.Hosts?.IsEncrypted == true ? L.T("zaszyfrowanej bazie hostów") : L.T("Menedżerze poświadczeń Windows");

    static Dispatcher Ui => Application.Current.Dispatcher;

    static Window? Owner() =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
        ?? (Application.Current?.MainWindow?.IsVisible == true ? Application.Current.MainWindow : null);

    /// <summary>
    /// Wołane raz przy starcie (wątek UI): magazyn haseł aplikacji = baza przy haśle głównym, inaczej <paramref name="system"/>.
    /// Zwraca magazyn do ustawienia w <see cref="Remote.Secrets"/>.
    /// </summary>
    public static VaultSecretStore Install(ISecretStore system)
    {
        var app = Application.Current;
        var hosts = App.Hosts;
        hosts.EventContext = new DispatcherSynchronizationContext(app.Dispatcher);
        _vault = new VaultSecretStore(hosts, system)
        {
            UnlockHook = UnlockFromBackground,
            IsUiThread = () => app.Dispatcher.CheckAccess(),
        };
        _autoLock = new AutoLock(hosts, () => App.Config?.HostsVault.AutoLockMinutes ?? 15, () => Remote.AnyTransferRunning);
        _vault.Used += _autoLock.Touch;
        _vault.Locked += DisconnectServed;

        _backups = new HostsBackupScheduler(hosts, () => Remote.Secrets, () => App.Config.HostsVault,
            () => app.Dispatcher.BeginInvoke(SaveConfig));
        _backups.Done += path => app.Dispatcher.BeginInvoke(() => App.Ops?.Status(L.T($"Kopia zapasowa bazy hostów: {path}")));
        _backups.Failed += message => app.Dispatcher.BeginInvoke(() => App.Ops?.Status(message));
        hosts.Changed += () =>
        {
            if (!hosts.IsLocked) _backups.Check(); // przy haśle głównym kopia „przy starcie” czeka na pierwsze odblokowanie
        };

        // Aktywność: klawiatura i mysz w dowolnym oknie programu.
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new KeyEventHandler((_, _) => _autoLock.Touch()), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => _autoLock.Touch()), true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler((_, _) => _autoLock.Touch()), true);

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        app.Exit += (_, _) =>
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        };

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => Tick(), app.Dispatcher);
        _timer.Start();
        return _vault;
    }

    static void SaveConfig()
    {
        if (App.Ops != null) App.Ops.SaveConfig();
        else ConfigService.Save(App.Config);
    }

    static void Tick()
    {
        if (_autoLock?.Tick() == true) App.Ops?.Status(L.T("Baza hostów zablokowana po bezczynności"));
        _backups?.Check();
    }

    static void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            LockFromSystem(L.T("blokada ekranu"));
    }

    static void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) LockFromSystem(L.T("uśpienie"));
    }

    /// <summary>Zdarzenia systemu mogą przyjść z wątku zdarzeń systemowych - blokada w wątku UI, a gdy ten nie odpowie, wprost.</summary>
    static void LockFromSystem(string why)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null || d.CheckAccess())
        {
            LockNow(why);
            return;
        }
        try { d.Invoke(() => LockNow(why), DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(3)); }
        catch { }
        if (!App.Hosts.IsLocked) App.Hosts.Lock();
    }

    /// <summary>„Zablokuj teraz” i blokady automatyczne.</summary>
    public static void LockNow(string why)
    {
        if (!App.Hosts.IsEncrypted || App.Hosts.IsLocked) return;
        App.Hosts.Lock();
        App.Ops?.Status(L.T($"Baza hostów zablokowana ({why})"));
    }

    /// <summary>Przed blokadą: rozłącza połączenia, które wzięły hasło z bazy (bez tych z trwającym kopiowaniem).</summary>
    static void DisconnectServed(IReadOnlyCollection<string> served)
    {
        if (served.Count == 0) return;
        var set = new HashSet<string>(served, StringComparer.OrdinalIgnoreCase);
        var all = (Remote.Connections?.Invoke() ?? Array.Empty<RemoteConnection>()).Concat(App.Hosts.Connections);
        var toClose = all.Where(c => set.Contains(c.CredentialTarget) && !Remote.IsBusy(c)).DistinctBy(c => c.Id).ToList();
        if (toClose.Count == 0) return;
        _ = Task.Run(() =>
        {
            foreach (var c in toClose)
            {
                try { Remote.Disconnect(c); } catch { }
            }
        });
    }

    /// <summary>Z wątku łączenia (magazyn haseł): pytanie o hasło główne w wątku UI, wątek czeka na odpowiedź.</summary>
    static bool UnlockFromBackground()
    {
        var d = Application.Current?.Dispatcher;
        if (d == null) return false;
        return d.Invoke(() => EnsureUnlockedAsync(Owner())).GetAwaiter().GetResult();
    }

    /// <summary>Przed użyciem sekcji: gdy baza jest zaszyfrowana i zablokowana, pyta o hasło główne. False = anulowano.</summary>
    public static Task<bool> EnsureUnlockedAsync(Window? owner)
    {
        if (!App.Hosts.IsLocked) return Task.FromResult(true);
        if (!Ui.CheckAccess()) return Ui.Invoke(() => EnsureUnlockedAsync(owner));
        if (_pending != null) return _pending.Task; // okno hasła już jest otwarte
        var tcs = _pending = new TaskCompletionSource<bool>();
        bool ok = false;
        try
        {
            var dlg = new PasswordPromptDialog(L.T("Baza hostów"),
                L.T("Baza hostów jest zaszyfrowana hasłem głównym. Podaj je, żeby zobaczyć hosty i używać zapamiętanych haseł."), L.T("Odblokuj"),
                async pw =>
                {
                    try
                    {
                        await Task.Run(() => App.Hosts.Unlock(pw));
                        return null;
                    }
                    catch (WrongPasswordException) { return L.T("Złe hasło. Spróbuj jeszcze raz."); }
                    catch (Exception ex) { return L.T($"Nie udało się otworzyć bazy: {ex.Message}"); }
                },
                hint: L.T("Hasła głównego nie da się odzyskać ani zresetować. Jeśli go nie pamiętasz, możesz odłożyć zaszyfrowaną bazę i przywrócić hosty z kopii zapasowej (.e3kbak, ma osobne hasło)."),
                extra: L.T("Nie pamiętam hasła…"));
            dlg.Owner = owner ?? Owner();
            ok = dlg.ShowDialog() == true && !App.Hosts.IsLocked;
            // „Nie pamiętam hasła…”: okno hasła się zamyka, dalej wyjaśnienie i ewentualnie odłożenie bazy.
            if (dlg.ExtraChosen) ForgotPassword(dlg.Owner);
        }
        finally
        {
            _pending = null;
            tcs.TrySetResult(ok);
        }
        if (ok)
        {
            _autoLock?.Touch();
            App.Ops?.Status(L.T("Baza hostów odblokowana")); // inaczej na pasku zostaje „zablokowana po bezczynności”
        }
        return tcs.Task;
    }

    /// <summary>
    /// Zapomniane hasło główne: uczciwie - odzyskać się nie da. Można odłożyć zaszyfrowany plik (zostaje na dysku)
    /// i zacząć od pustej bazy, a potem przywrócić hosty z kopii zapasowej.
    /// </summary>
    public static void ForgotPassword(Window? owner)
    {
        owner ??= Owner();
        var text = L.T("Hasła głównego nie da się odzyskać ani zresetować - to jedyny klucz do pliku bazy. Program go nie zna i nigdzie nie wysyła.\n\nCo możesz zrobić:\n• spróbować jeszcze raz (wielkość liter, układ klawiatury),\n• przywrócić hosty z kopii zapasowej (.e3kbak) - kopie mają osobne hasło kopii.\n\nOdłożyć zaszyfrowaną bazę i zacząć od pustej? Plik zostanie na dysku pod inną nazwą (gdyby hasło się przypomniało), a w oknie „Baza hostów” zaimportujesz kopię.");
        if (!Pieces.Confirm(owner, L.T("Nie pamiętam hasła głównego"), text, L.T("Odłóż i zacznij od pustej"), L.T("Anuluj"))) return;
        try
        {
            var aside = App.Hosts.SetAsideEncrypted();
            App.Ops?.Status(L.T($"Zaszyfrowana baza odłożona: {aside}"));
            Show(owner);
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.T($"Nie udało się odłożyć pliku bazy na bok:\n{SystemMessages.Explain(ex)}\n\nPlik został na miejscu i nic w nim nie zmieniono. Zamknij inne programy, które mogą go używać, i spróbuj jeszcze raz."), L.T("Baza hostów"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>Okno „Baza hostów” (niemodalne, jedno na raz).</summary>
    public static void Show(Window? owner)
    {
        if (_window != null)
        {
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
            return;
        }
        _window = new HostsVaultDialog();
        var o = owner ?? Owner();
        if (o != null && o != _window) _window.Owner = o;
        _window.Closed += (_, _) => _window = null;
        _window.Show();
    }
}
