using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;
using Tmds.DBus.Protocol;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Hasło główne i okno „Baza hostów” (eksport, import, hasło główne, kopie zapasowe, blokada).
/// <see cref="Install"/> (z App.SetupRemote) podpina magazyn haseł <see cref="VaultSecretStore"/>, automatyczną blokadę
/// (bezczynność, wygaszacz / blokada ekranu, uśpienie przez logind) i kopie zapasowe.
/// Sekcja „Hosty” woła <see cref="EnsureUnlockedAsync"/> i <see cref="ShowAsync"/>.
///
/// Blokada: klucz zerowany, baza i hasła zapomniane; połączenia z serwerami, które w tej sesji wzięły hasło z bazy,
/// są rozłączane. Połączenie z trwającym kopiowaniem zostaje do jego końca, a bezczynność nie blokuje w trakcie kopiowania.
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
    static HostsVaultWindow? _window;

    public static VaultSecretStore? Vault => _vault;
    public static HostsBackupScheduler? Backups => _backups;

    /// <summary>Widok magazynu haseł bez śledzenia (eksport, kopie, sprawdzenie hasła kopii).</summary>
    public static ISecretStore? Quiet => _vault?.Quiet ?? Remote.Secrets;

    /// <summary>Gdzie teraz trafiają zapamiętane hasła (do tekstów w oknach).</summary>
    public static string SecretsPlace => App.Hosts?.IsEncrypted == true ? L.T("zaszyfrowanej bazie hostów") : L.T("pęku kluczy systemu (Secret Service)");

    static IReadOnlyList<Window> Windows =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? (IReadOnlyList<Window>)Array.Empty<Window>();

    public static Window? Owner() => Windows.FirstOrDefault(w => w.IsActive) ?? Windows.FirstOrDefault(w => w.IsVisible);

    /// <summary>Wołane raz przy starcie (wątek UI). Zwraca magazyn do ustawienia w <see cref="Remote.Secrets"/>.</summary>
    public static VaultSecretStore Install(ISecretStore system)
    {
        var hosts = App.Hosts;
        hosts.EventContext = SynchronizationContext.Current ?? new AvaloniaSynchronizationContext();
        _vault = new VaultSecretStore(hosts, system)
        {
            UnlockHook = UnlockFromBackground,
            IsUiThread = () => Dispatcher.UIThread.CheckAccess(),
        };
        _autoLock = new AutoLock(hosts, () => App.Config?.HostsVault.AutoLockMinutes ?? 15, () => Remote.AnyTransferRunning);
        _vault.Used += _autoLock.Touch;
        _vault.Locked += DisconnectServed;

        _backups = new HostsBackupScheduler(hosts, () => Remote.Secrets, () => App.Config.HostsVault,
            () => Dispatcher.UIThread.Post(SaveConfig));
        _backups.Done += path => Dispatcher.UIThread.Post(() => App.Ops?.Status(L.T($"Kopia zapasowa bazy hostów: {path}")));
        _backups.Failed += message => Dispatcher.UIThread.Post(() => App.Ops?.Status(message));
        hosts.Changed += () =>
        {
            ProcessHardening.Apply(hosts.IsEncrypted);
            if (!hosts.IsLocked) _backups.Check(); // przy haśle głównym kopia „przy starcie” czeka na pierwsze odblokowanie
        };
        ProcessHardening.Apply(hosts.IsEncrypted);

        // Aktywność: klawiatura i mysz w dowolnym oknie programu.
        InputElement.KeyDownEvent.AddClassHandler<Window>((_, _) => _autoLock.Touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerPressedEvent.AddClassHandler<Window>((_, _) => _autoLock.Touch(), RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerWheelChangedEvent.AddClassHandler<Window>((_, _) => _autoLock.Touch(), RoutingStrategies.Tunnel, handledEventsToo: true);

        _ = LockSignals.StartAsync(LockFromSystem);

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
        return _vault;
    }

    static void SaveConfig()
    {
        if (App.Ops != null) App.Ops.Save();
        else ConfigService.Save(App.Config);
    }

    static void Tick()
    {
        if (_autoLock?.Tick() == true) App.Ops?.Status(L.T("Baza hostów zablokowana po bezczynności"));
        _backups?.Check();
    }

    /// <summary>Sygnał z D-Bus (wątek w tle): blokada od razu (magazyn jest bezpieczny wątkowo), komunikat w wątku UI.</summary>
    static void LockFromSystem(string why)
    {
        if (!App.Hosts.IsEncrypted || App.Hosts.IsLocked) return;
        App.Hosts.Lock();
        Dispatcher.UIThread.Post(() => App.Ops?.Status(L.T($"Baza hostów zablokowana ({why})")));
    }

    /// <summary>„Zablokuj teraz” i blokada po bezczynności.</summary>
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
    static bool UnlockFromBackground() =>
        Dispatcher.UIThread.InvokeAsync(() => EnsureUnlockedAsync(Owner())).GetAwaiter().GetResult();

    /// <summary>Przed użyciem sekcji: gdy baza jest zaszyfrowana i zablokowana, pyta o hasło główne. False = anulowano.</summary>
    public static async Task<bool> EnsureUnlockedAsync(Window? owner)
    {
        if (!App.Hosts.IsLocked) return true;
        if (!Dispatcher.UIThread.CheckAccess()) return await Dispatcher.UIThread.InvokeAsync(() => EnsureUnlockedAsync(owner));
        if (_pending != null) return await _pending.Task; // okno hasła już jest otwarte
        var tcs = _pending = new TaskCompletionSource<bool>();
        bool ok = false;
        try
        {
            var result = await VaultDialogs.PasswordPrompt(owner ?? Owner(), L.T("Baza hostów"),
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
            ok = result == PromptResult.Ok && !App.Hosts.IsLocked;
            if (result == PromptResult.Extra) await ForgotPasswordAsync(owner);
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
        return ok;
    }

    /// <summary>
    /// Zapomniane hasło główne: uczciwie - odzyskać się nie da. Można odłożyć zaszyfrowany plik (zostaje na dysku)
    /// i zacząć od pustej bazy, a potem przywrócić hosty z kopii zapasowej.
    /// </summary>
    public static async Task ForgotPasswordAsync(Window? owner)
    {
        owner ??= Owner();
        if (owner == null) return;
        var text = L.T("Hasła głównego nie da się odzyskać ani zresetować - to jedyny klucz do pliku bazy. Program go nie zna i nigdzie nie wysyła.\n\nCo możesz zrobić:\n• spróbować jeszcze raz (wielkość liter, układ klawiatury),\n• przywrócić hosty z kopii zapasowej (.e3kbak) - kopie mają osobne hasło kopii.\n\nOdłożyć zaszyfrowaną bazę i zacząć od pustej? Plik zostanie na dysku pod inną nazwą (gdyby hasło się przypomniało), a w oknie „Baza hostów” zaimportujesz kopię.");
        if (!await Dialogs.Confirm(owner, L.T("Nie pamiętam hasła głównego"), text, L.T("Odłóż i zacznij od pustej"), L.T("Anuluj"))) return;
        try
        {
            var aside = App.Hosts.SetAsideEncrypted();
            App.Ops?.Status(L.T($"Zaszyfrowana baza odłożona: {aside}"));
            await ShowAsync(owner);
        }
        catch (Exception ex)
        {
            await Dialogs.Info(owner, L.T("Baza hostów"), L.T($"Nie udało się odłożyć pliku bazy na bok:\n{SystemMessages.Explain(ex)}\n\nPlik został na miejscu i nic w nim nie zmieniono. Zamknij inne programy, które mogą go używać, i spróbuj jeszcze raz."));
        }
    }

    /// <summary>Okno „Baza hostów” (niemodalne, jedno na raz).</summary>
    public static Task ShowAsync(Window? owner)
    {
        if (_window != null)
        {
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
            return Task.CompletedTask;
        }
        _window = new HostsVaultWindow();
        _window.Closed += (_, _) => _window = null;
        var o = owner ?? Owner();
        if (o != null && o.IsVisible) _window.Show(o);
        else _window.Show();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Ochrona 4: <c>prctl(PR_SET_DUMPABLE, 0)</c> - inne procesy tego samego użytkownika nie czytają pamięci programu
/// (ptrace, /proc/&lt;pid&gt;/mem), a zrzut pamięci (core dump) się nie tworzy.
///
/// Włączana tylko przy haśle głównym: bez niego hasła są w Secret Service, który każdy proces użytkownika może
/// zapytać wprost, więc blokada pamięci nic by nie dała. Skutek uboczny: xdg-desktop-portal nie może otworzyć
/// /proc/&lt;pid&gt;/root nieczytelnego procesu i odrzuca jego okna wyboru plików - na czas takiego okna
/// <see cref="AllowPortalAsync{T}"/> chwilowo przywraca zwykły stan. Błąd prctl: tylko wpis w Trace.
/// </summary>
public static class ProcessHardening
{
    const int PR_SET_DUMPABLE = 4;
    static int _portalUsers;
    static bool _wanted;

    [DllImport("libc", SetLastError = true, EntryPoint = "prctl")]
    static extern int Prctl(int option, ulong arg2, ulong arg3, ulong arg4, ulong arg5);

    /// <summary>Włącza (przy haśle głównym) albo wyłącza ochronę pamięci.</summary>
    public static void Apply(bool protect)
    {
        _wanted = protect;
        if (Volatile.Read(ref _portalUsers) == 0) Set(dumpable: !protect);
    }

    static void Set(bool dumpable)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (Prctl(PR_SET_DUMPABLE, dumpable ? 1UL : 0UL, 0, 0, 0) != 0)
                Trace.WriteLine(L.T($"prctl(PR_SET_DUMPABLE, {(dumpable ? 1 : 0)}) nie powiódł się: errno {Marshal.GetLastWin32Error()}"));
        }
        catch (Exception ex)
        {
            Trace.WriteLine(L.T($"prctl niedostępny: {ex.Message}"));
        }
    }

    /// <summary>Okno wyboru plików przez portal XDG: na ten czas proces jest zwykły (inaczej portal odrzuca żądanie).</summary>
    public static async Task<T> AllowPortalAsync<T>(Func<Task<T>> picker)
    {
        if (Interlocked.Increment(ref _portalUsers) == 1 && _wanted) Set(dumpable: true);
        try
        {
            return await picker();
        }
        finally
        {
            if (Interlocked.Decrement(ref _portalUsers) == 0 && _wanted) Set(dumpable: false);
        }
    }
}

/// <summary>
/// Sygnały blokady z D-Bus (ten sam Tmds.DBus.Protocol, co backend portalu): wygaszacz / blokada ekranu
/// (<c>ActiveChanged(true)</c> z org.cinnamon / org.freedesktop / org.gnome / org.mate .ScreenSaver na szynie sesji),
/// <c>org.freedesktop.login1.Session.Lock</c> (loginctl lock-session) i <c>PrepareForSleep(true)</c> z logind
/// na szynie systemowej. Brak szyny albo usługi: po cichu (zostaje blokada po bezczynności).
/// </summary>
static class LockSignals
{
    static readonly List<IDisposable> _subscriptions = new();
    static readonly List<DBusConnection> _connections = new();

    public static async Task StartAsync(Action<string> onLock)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (DBusAddress.Session is { } session)
            {
                var conn = new DBusConnection(session);
                await conn.ConnectAsync();
                _connections.Add(conn);
                foreach (var iface in new[] { "org.cinnamon.ScreenSaver", "org.freedesktop.ScreenSaver", "org.gnome.ScreenSaver", "org.mate.ScreenSaver" })
                    await WatchBool(conn, iface, "ActiveChanged", active => { if (active) onLock(L.T("blokada ekranu")); });
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine(L.T($"Sygnały wygaszacza (D-Bus sesji) niedostępne: {ex.Message}"));
        }
        try
        {
            if (DBusAddress.System is { } system)
            {
                var conn = new DBusConnection(system);
                await conn.ConnectAsync();
                _connections.Add(conn);
                await WatchBool(conn, "org.freedesktop.login1.Manager", "PrepareForSleep", sleeping => { if (sleeping) onLock(L.T("uśpienie")); });
                var rule = new MatchRule { Type = MessageType.Signal, Interface = "org.freedesktop.login1.Session", Member = "Lock" };
                _subscriptions.Add(await conn.AddMatchAsync(rule, static (Message _, object? _) => true,
                    (Notification<bool> n) => { if (n.HasValue) onLock(L.T("blokada sesji")); }, emitOnCapturedContext: false, ObserverFlags.None, null));
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine(L.T($"Sygnały logind (D-Bus systemowy) niedostępne: {ex.Message}"));
        }
    }

    static async Task WatchBool(DBusConnection conn, string iface, string member, Action<bool> handler)
    {
        var rule = new MatchRule { Type = MessageType.Signal, Interface = iface, Member = member };
        _subscriptions.Add(await conn.AddMatchAsync(rule, static (Message m, object? _) => m.GetBodyReader().ReadBool(),
            (Notification<bool> n) =>
            {
                if (!n.HasValue) return; // błąd albo koniec połączenia
                try { handler(n.Value); } catch (Exception e) { Trace.WriteLine($"{iface}.{member}: {e.Message}"); }
            }, emitOnCapturedContext: false, ObserverFlags.None, null));
    }
}
