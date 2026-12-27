using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Udostępnianie w oknach Linuksa: nowe / edycja / usuwanie (lista w config.json, hasła w pęku kluczy albo w bazie
/// z hasłem głównym), start, okno szczegółów z dziennikiem. Pasek boczny i menu folderu wołają tylko to.
/// </summary>
public static class ShareUi
{
    /// <summary>Lista udostępnień w ustawieniach się zmieniła (pasek boczny przebudowuje sekcję).</summary>
    public static event Action? ListChanged;

    static Window? Owner =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.IsActive)
        ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public static void StartAuto()
    {
        ShareManager.System = new Explorer3000.Linux.Services.SambaShares();
        SystemServices.Scanner = new Explorer3000.Linux.Services.SystemServicesLinux();
        var list = App.Config.SharedFolders.ToList();
        _ = ShareManager.StartAutoAsync(list);
        _ = ShareManager.RefreshSystemAsync(list); // udziały Samby z poprzedniej sesji
        // Jednorazowe linki: lista prosto z ustawień; serwer linków rusza tylko, gdy są aktywne.
        ShareLinks.Install(App.Config.ShareLinks, App.Config.ShareLinkPort);
        ShareLinks.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            ShareLinks.Prune();
            App.Ops.Save();
            LinksChanged?.Invoke();
        });
        _ = ShareLinks.StartIfNeededAsync();
    }

    /// <summary>Przy zamykaniu programu: serwery wbudowane kończą się razem z nim (najwyżej 3 s).</summary>
    public static void StopAll()
    {
        try { Task.Run(async () => { await ShareManager.StopAllAsync(); await ShareLinks.StopAsync(); }).Wait(TimeSpan.FromSeconds(3)); } catch { }
    }

    /// <summary>Lista jednorazowych linków albo licznik pobrań się zmienił (pasek boczny, okno linków).</summary>
    public static event Action? LinksChanged;

    static ShareLinkWindow? _links;

    /// <summary>„Udostępnij link…” z menu pliku / folderu albo lista linków z paska bocznego (path = null).</summary>
    public static void ShowLinks(string? path)
    {
        if (_links != null)
        {
            if (path != null) _links.ForPath(path);
            _links.Activate();
            return;
        }
        _links = new ShareLinkWindow(path);
        _links.Closed += (_, _) => _links = null;
        _links.Show();
    }

    /// <summary>Nowy link (serwer linków); błąd w oknie, null = nie powstał.</summary>
    public static async Task<ShareLink?> CreateLinkAsync(string path, TimeSpan valid, int maxDownloads)
    {
        try
        {
            return await Task.Run(() => ShareLinks.CreateAsync(path, valid, maxDownloads));
        }
        catch (Exception ex)
        {
            await Warn(L.T($"Nie udało się utworzyć linku:\n{ex.Message}"));
            return null;
        }
    }

    /// <summary>Kod dla telewizora: 6 cyfr do wpisania na stronie logowania (10 minut, jednorazowy).</summary>
    public static (string Code, DateTime UntilUtc)? NewTvCode(SharedFolder share)
    {
        try { return ShareManager.NewTvCode(share); }
        catch (Exception ex)
        {
            _ = Warn(ex.Message);
            return null;
        }
    }

    /// <summary>Włączone zapory i komendy otwierające w nich podane porty tylko dla sieci lokalnej (ufw, firewalld).</summary>
    public static IEnumerable<(string Firewall, string Command)> FirewallCommands(string ports)
    {
        if (UfwEnabled) yield return ("ufw", ShareEdit.UfwCommand(ports));
        if (FirewalldRunning) yield return ("firewalld", ShareEdit.FirewalldCommand(ports));
    }

    /// <summary>Komenda dla usługi systemu: firewalld, gdy działa (razem z ufw, gdy też włączony), inaczej ufw.</summary>
    public static string ServiceFirewallCommand(SystemService svc)
    {
        if (!FirewalldRunning) return SystemServices.FirewallCommand(svc);
        var firewalld = ShareEdit.FirewalldCommand(SystemServices.Ports(svc));
        return UfwEnabled ? SystemServices.FirewallCommand(svc) + "\n" + firewalld : firewalld;
    }

    /// <summary>firewalld działa (Fedora, openSUSE).</summary>
    public static bool FirewalldRunning =>
        ProcessCapture.Run(ShareEdit.FirewalldCheck.Program, ShareEdit.FirewalldCheck.Args, TimeSpan.FromSeconds(3)) is { ExitCode: 0 };

    static async Task Warn(string text)
    {
        if (Owner is { } o) await Dialogs.Info(o, L.T("Udostępnianie"), text);
    }

    /// <summary>Zapora ufw włączona (odczyt bez roota z /etc/ufw/ufw.conf).</summary>
    public static bool UfwEnabled
    {
        get
        {
            try
            {
                return File.ReadLines("/etc/ufw/ufw.conf").Any(l => l.Trim().Replace(" ", "").Equals("ENABLED=yes", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }
    }

    public static async void New(string? path)
    {
        if (path != null && App.Config.SharedFolders.FirstOrDefault(s => PathUtil.SamePath(s.Path, path)) is { } existing)
        {
            ShowDetails(existing);
            return;
        }
        if (Owner is not { } owner) return;
        var share = new SharedFolder { Path = path ?? "", Name = path != null ? ShareEdit.DefaultName(path) : "" };
        var r = await ShareDialog.Show(owner, share, isNew: true, null, App.Config.SharedFolders);
        if (r == null) return;
        var s = r.Value.Share;
        if (!await SavePasswordAsync(s, r.Value.Password)) return;
        App.Config.SharedFolders.Add(s);
        App.Config.SidebarSharesExpanded = true;
        App.Ops.Save();
        ListChanged?.Invoke();
        if (!r.Value.StartNow) return;
        await OfferSambaLoginAsync(s);
        if (await StartAsync(s)) ShowDetails(s);
    }

    static readonly Dictionary<string, Window?> Editing = new(); // otwarte edycje; null - okno jeszcze się otwiera

    public static async void Edit(SharedFolder share)
    {
        if (Owner is not { } owner) return;
        // Szczegóły udostępnienia i pasek boczny otwierały dwa okna: zapis drugiego cofał zmiany z pierwszego.
        if (Editing.TryGetValue(share.Id, out var open))
        {
            open?.Activate();
            return;
        }
        Editing[share.Id] = null;
        ShareDialog.Result? r;
        try
        {
            var current = share.Login == ShareLogin.Password ? await Task.Run(() => ShareManager.Password(share)) : null;
            var others = App.Config.SharedFolders.Where(x => x.Id != share.Id).ToList();
            r = await ShareDialog.Show(owner, share, isNew: false, current, others, w => Editing[share.Id] = w);
        }
        finally
        {
            Editing.Remove(share.Id);
        }
        if (r == null) return;
        var s = r.Value.Share;
        if (!await SavePasswordAsync(s, r.Value.Password)) return;
        int i = App.Config.SharedFolders.FindIndex(x => x.Id == share.Id);
        if (i < 0) return;
        bool wasRunning = ShareManager.Status(share.Id).State is ShareState.Running or ShareState.Starting;
        // Działające: najpierw stare zatrzymane (udział SMB pod starą nazwą znika), potem od nowa z nowymi ustawieniami.
        if (wasRunning && !await StopAsync(share)) return;
        App.Config.SharedFolders[i] = s;
        App.Ops.Save();
        ListChanged?.Invoke();
        if (wasRunning || r.Value.StartNow) await StartAsync(s);
    }

    /// <summary>
    /// Udział Samby ustawiony poza programem (np. w Nemo) → udostępnienie Explorer3000: okno z jego ustawieniami,
    /// potem start, który zastępuje udział systemowy (<see cref="SharedFolder.ReplaceSystemShare"/>).
    /// </summary>
    public static async void Adopt(SystemService svc)
    {
        if (svc.Kind != SystemServiceKind.Smb || svc.Path == null || Owner is not { } owner) return;
        if (!await Dialogs.Confirm(owner, L.T("Udostępnianie"), SystemServices.AdoptQuestion(svc))) return;
        var share = new SharedFolder
        {
            Name = svc.Name, Path = svc.Path, Protocol = ShareProtocol.Smb, ReadOnly = svc.ReadOnly,
            Login = svc.Guest ? ShareLogin.Guest : ShareLogin.Password, User = svc.Guest ? "" : Environment.UserName,
        };
        var r = await ShareDialog.Show(owner, share, isNew: true, null, App.Config.SharedFolders.ToList());
        if (r == null) return;
        var s = r.Value.Share;
        if (!await SavePasswordAsync(s, r.Value.Password)) return;
        App.Config.SharedFolders.Add(s);
        App.Config.SidebarSharesExpanded = true;
        App.Ops.Save();
        ListChanged?.Invoke();
        if (s.Protocol == ShareProtocol.Smb) s.ReplaceSystemShare = svc.Name;
        await OfferSambaLoginAsync(s);
        try
        {
            if (await StartAsync(s)) ShowDetails(s);
        }
        finally
        {
            s.ReplaceSystemShare = null;
            _ = SystemServices.RefreshAsync();
        }
    }

    /// <summary>Zatrzymanie (z pytaniem) albo uruchomienie usługi systemu - okno hasła administratora.</summary>
    public static async void SetServiceRunning(SystemService svc, bool run)
    {
        if (SystemServices.Scanner is not { } scanner || Owner is not { } owner) return;
        if (!run && !await Dialogs.Confirm(owner, L.T("Udostępnianie"), SystemServices.StopQuestion(svc))) return;
        App.Ops.Status(run ? L.T($"Uruchamianie: {svc.Name}…") : L.T($"Zatrzymywanie: {svc.Name}…"));
        var error = await scanner.SetRunningAsync(svc, run);
        App.Ops.Status(error == null ? (run ? L.T($"Uruchomiono: {svc.Name}") : L.T($"Zatrzymano: {svc.Name}")) : "");
        if (error != null) await Warn(error);
        await SystemServices.RefreshAsync();
    }

    /// <summary>Szczegóły usługi systemu: opis, uwagi, adresy; kopiowanie adresów i komendy zapory.</summary>
    public static async void ShowSystemDetails(SystemService svc)
    {
        if (Owner is not { } owner) return;
        var w = new DialogWindow(svc.Name, 560);
        w.Body.Children.Add(new SelectableTextBlock { Text = SystemServices.Details(svc), TextWrapping = TextWrapping.Wrap, FontSize = 13 });
        var addresses = string.Join("\n", SystemServices.Addresses(svc));
        if (addresses.Length > 0)
            w.AddButton(L.T("Kopiuj adresy"), async () =>
            {
                if (w.Clipboard is { } clip) await clip.SetTextAsync(addresses);
            });
        w.AddButton(L.T("Kopiuj komendę zapory"), async () =>
        {
            if (w.Clipboard is { } clip) await clip.SetTextAsync(ServiceFirewallCommand(svc));
        });
        w.AddButton(L.T("Zamknij"), () => w.Close(true), primary: true);
        await w.ShowDialog<bool>(owner);
    }

    static async Task<bool> SavePasswordAsync(SharedFolder s, string? password)
    {
        if (password == null) return true;
        while (true)
        {
            try
            {
                await Task.Run(() => ShareManager.SetPassword(s, password));
                return true;
            }
            catch (Exception ex)
            {
                // Bez secret-tool hasła nie ma gdzie zapisać - instalacja jednym oknem hasła.
                if (!Explorer3000.Linux.Services.SecretToolStore.Available && Owner is { } owner)
                {
                    var package = SystemPackages.SecretTool.Name(SystemPackages.Current);
                    int choice = await Dialogs.Choose(owner, L.T("Udostępnianie"),
                        L.T($"Hasło udostępnienia program trzyma w pęku kluczy systemu, a do tego potrzebny jest program secret-tool (pakiet {package}), którego brak.\n\nExplorer3000 może go zainstalować (zapyta o hasło administratora)."),
                        L.T("Zainstaluj (hasło administratora)"), L.T("Anuluj"));
                    if (choice != 0) return false;
                    App.Ops.Status(L.T($"Instalowanie {package}…"));
                    var error = await Explorer3000.Linux.Services.SecretToolStore.InstallAsync();
                    if (error == null) continue;
                    await Warn(L.T($"Nie udało się zainstalować secret-tool:\n{error}"));
                    return false;
                }
                await Warn(L.T($"Nie udało się zapisać hasła udostępnienia:\n{ex.Message}"));
                return false;
            }
        }
    }

    public static async void Remove(SharedFolder share)
    {
        if (Owner is not { } owner) return;
        if (!await Dialogs.Confirm(owner, L.T("Udostępnianie"),
                L.T($"Usunąć udostępnienie „{share.Name}”?\n\nFolder i pliki zostają, inni tracą tylko dostęp przez sieć.")))
            return;
        try { await ShareManager.ForgetAsync(share); }
        catch (Exception ex)
        {
            await Warn(L.T($"Nie udało się usunąć udziału z systemu:\n{ex.Message}"));
            return;
        }
        App.Config.SharedFolders.RemoveAll(x => x.Id == share.Id);
        App.Ops.Save();
        ListChanged?.Invoke();
    }

    public static async void Stop(SharedFolder share) => await StopAsync(share);

    static async Task<bool> StopAsync(SharedFolder share)
    {
        try
        {
            await ShareManager.StopAsync(share);
            return true;
        }
        catch (Exception ex)
        {
            await Warn(L.T($"Nie udało się zatrzymać udostępnienia „{share.Name}”:\n{ex.Message}"));
            return false;
        }
    }

    public static async void Start(SharedFolder share, bool details = false)
    {
        if (await StartAsync(share) && details) ShowDetails(share);
    }

    public static async Task<bool> StartAsync(SharedFolder share)
    {
        try
        {
            await ShareManager.StartAsync(share);
            App.Ops.Status(L.T($"Udostępniono: {share.Name}"));
            return true;
        }
        catch (Explorer3000.Linux.Services.SambaSetupException ex) when (Owner is { } owner)
        {
            return await FixSambaAsync(owner, share, ex.Message);
        }
        catch (Exception ex)
        {
            await Warn(L.T($"Nie udało się uruchomić udostępnienia „{share.Name}”:\n{ex.Message}"));
            return false;
        }
    }

    /// <summary>
    /// Samba nie jest gotowa na udziały użytkowników (brak pakietu, katalogu, grupy albo usershare wyłączone):
    /// naprawa jednym oknem hasła administratora albo komendy do terminala; po naprawie start od nowa.
    /// </summary>
    static async Task<bool> FixSambaAsync(Window owner, SharedFolder share, string problem)
    {
        bool guest = share.Login == ShareLogin.Guest;
        while (true)
        {
            var group = Explorer3000.Linux.Services.SambaShares.Group;
            var guests = guest ? "\n\n" + L.T("Dla udziału „dla gości” ustawi też w /etc/samba/smb.conf „usershare allow guests = yes” i „map to guest = Bad User” (dla całej Samby). Do tego udziału wejdzie bez hasła każdy w sieci lokalnej.") : "";
            guests += SelinuxNote;
            int choice = await Dialogs.Choose(owner, L.T("Udostępnianie SMB"),
                L.T($"Nie udało się utworzyć udziału „{share.Name}”:\n{problem}\n\nExplorer3000 może to ustawić za Ciebie (zapyta o hasło administratora): zainstaluje Sambę, jeśli jej brak, utworzy katalog udziałów, doda Twoje konto do grupy {group} i włączy udziały użytkowników. Zwykle udział zadziała od razu; jeśli system tego nie pozwala, wystarczy wylogować się i zalogować ponownie.") + guests,
                L.T("Napraw (hasło administratora)"), L.T("Pokaż komendy"), L.T("Anuluj"));
            if (choice == 1)
            {
                await ShowCommandsAsync(owner, guest);
                continue;
            }
            if (choice != 0) return false;
            App.Ops.Status(L.T("Ustawianie Samby…"));
            var error = await Explorer3000.Linux.Services.SambaShares.FixAsync(guest);
            if (error != null)
            {
                problem = error;
                continue;
            }
            try
            {
                await ShareManager.StartAsync(share);
                App.Ops.Status(L.T($"Udostępniono: {share.Name}"));
                return true;
            }
            catch (Explorer3000.Linux.Services.SambaSetupException again)
            {
                problem = again.Message;
            }
            catch (Exception ex)
            {
                await Warn(L.T($"Nie udało się uruchomić udostępnienia „{share.Name}”:\n{ex.Message}"));
                return false;
            }
        }
    }

    /// <summary>Naprawa zmienia też ustawienie SELinux (na stałe) - mówimy to przed hasłem administratora.</summary>
    static string SelinuxNote => Explorer3000.Linux.Services.SambaShares.SelinuxEnabled
        ? " " + L.T("Na tym systemie z SELinux włączy też na stałe samba_enable_home_dirs, czyli dostęp serwera Samby do katalogów domowych.")
        : "";

    static async Task ShowCommandsAsync(Window owner, bool guest)
    {
        var cmd = Explorer3000.Linux.Services.SambaShares.FixCommands(guest);
        var w = new DialogWindow(L.T("Włączenie udziałów Samby"), 640);
        w.Body.Children.Add(Look.Text(L.T("Wpisz w terminalu (po zmianie grupy wyloguj się i zaloguj ponownie albo uruchom udostępnienie z Explorer3000 - zadziała bez tego):"), 13));
        w.Body.Children.Add(new TextBox { Text = cmd, IsReadOnly = true, FontFamily = new FontFamily("monospace"), TextWrapping = TextWrapping.Wrap });
        // Debian ma te ustawienia w swoim smb.conf - tam komendy ich nie dopisują.
        if (guest && cmd.Contains("map to guest", StringComparison.Ordinal))
        {
            var note = Look.Text(L.T("Udział „dla gości”: komendy dopisują w /etc/samba/smb.conf „usershare allow guests = yes” i „map to guest = Bad User” (dla całej Samby). Do tego udziału wejdzie bez hasła każdy w sieci lokalnej."), 13);
            note.TextWrapping = TextWrapping.Wrap;
            w.Body.Children.Add(note);
        }
        w.AddButton(L.T("Kopiuj"), async () =>
        {
            if (w.Clipboard is { } clip) await clip.SetTextAsync(cmd);
        });
        w.AddButton(L.T("Zamknij"), () => w.Close(true), primary: true);
        await w.ShowDialog<bool>(owner);
    }

    /// <summary>
    /// Udostępnienie SMB z logowaniem kontem, a program nie zna hasła Samby (kreator jeszcze nie przeszedł) - wtedy
    /// przed startem kreator z „Pomiń” (hasło mogło być ustawione w terminalu).
    /// </summary>
    static async Task OfferSambaLoginAsync(SharedFolder s)
    {
        if (s.Protocol != ShareProtocol.Smb || s.Login != ShareLogin.Password || ShareManager.System == null || Owner is not { } owner) return;
        if (await Task.Run(ShareManager.SambaPassword) != null) return;
        await ConfigureSambaLoginAsync(owner, s, offerSkip: true);
    }

    /// <summary>
    /// Kreator „Skonfiguruj logowanie”: hasło (losowe albo własne), jedno okno hasła administratora - Samba
    /// gotowa na udziały i konto Samby z tym hasłem; hasło zapamiętane w programie (szczegóły udziału pokazują je
    /// i kopiują), na końcu dane do połączenia z Windows, Maca i telefonu. True = ustawione.
    /// </summary>
    public static async Task<bool> ConfigureSambaLoginAsync(Window owner, SharedFolder? share, bool offerSkip = false)
    {
        var account = Environment.UserName;
        var currentLogin = SmbNames.LoginName(App.Config.SambaLogin);
        var saved = await Task.Run(ShareManager.SambaPassword);
        var w = new DialogWindow(L.T("Logowanie do udziałów SMB"), 580);
        w.Body.Children.Add(Look.Text(L.T("Inne komputery (Windows, Mac, Linux) i telefony połączą się z udziałami tego komputera nazwą logowania i hasłem poniżej. To osobne hasło, tylko do udziałów - nie zmienia hasła logowania do systemu."), 13));
        w.Body.Children.Add(Look.Text(L.T("Explorer3000 przy okazji przygotuje Sambę: zainstaluje ją, jeśli jej brak, i włączy udziały użytkowników. Wszystko jednym oknem hasła administratora.") + SelinuxNote, 13, muted: true));

        w.Body.Children.Add(Look.Text(L.T($"Nazwa logowania (domyślnie nazwa konta: {account}; inna nie zdradza nazwy konta, choć ta dalej też działa)"), 13, muted: true));
        var login = new TextBox { Text = currentLogin, FontFamily = new FontFamily("monospace") };
        w.Body.Children.Add(login);
        if (saved != null)
        {
            // Hasło już ustawione wcześniej: zielony znak zamiast długiego opisu; pole zostaje do zmiany.
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            label.Children.Add(Look.Text(L.T("Hasło"), 13, muted: true));
            label.Children.Add(new TextBlock
            {
                Text = "✓ " + L.T("Już ustawione"), FontSize = 13, FontWeight = FontWeight.SemiBold,
                Foreground = Look.Ok, VerticalAlignment = VerticalAlignment.Center,
            });
            w.Body.Children.Add(label);
        }
        else w.Body.Children.Add(Look.Text(L.T("Hasło (co najmniej 8 znaków; losowe można skopiować i wysłać)"), 13, muted: true));
        var password = new TextBox { Text = saved ?? SharePasswords.Generate(), FontFamily = new FontFamily("monospace") };
        var gen = new Button { Content = L.T("Losuj nowe"), Margin = new Thickness(6, 0, 0, 0) };
        gen.Click += (_, _) => password.Text = SharePasswords.Generate();
        var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0) };
        copy.Click += async (_, _) =>
        {
            if (w.Clipboard is { } clip) await clip.SetTextAsync(password.Text ?? "");
        };
        var passRow = new DockPanel();
        DockPanel.SetDock(copy, Dock.Right);
        DockPanel.SetDock(gen, Dock.Right);
        passRow.Children.Add(copy);
        passRow.Children.Add(gen);
        passRow.Children.Add(password);
        w.Body.Children.Add(passRow);
        var remember = new CheckBox { Content = L.T("Zapamiętaj hasło w Explorer3000 (szczegóły udziału pokażą je i skopiują)"), IsChecked = true };
        w.Body.Children.Add(remember);
        var error = new TextBlock { Foreground = Look.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        w.Body.Children.Add(error);

        string? done = null;
        string user = currentLogin;
        bool busy = false;
        // Zamknięcie w trakcie (Esc, „Anuluj”, krzyżyk) gubiło wynik: Samba miała już nowe hasło, a program
        // nie zapamiętywał go i dalej pokazywał poprzednie.
        w.Closing += (_, e) =>
        {
            if (busy && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true;
        };
        Button? ok = null;
        ok = w.AddButton(L.T("Skonfiguruj (hasło administratora)"), async () =>
        {
            var p = password.Text ?? "";
            var name = (login.Text ?? "").Trim();
            if (!string.Equals(name, account, StringComparison.Ordinal)) name = name.ToLowerInvariant();
            string? err = p.Length < 8 ? L.T("Hasło musi mieć co najmniej 8 znaków.")
                : name == account ? null : SmbNames.LoginNameError(name);
            if (err == null)
            {
                ok!.IsEnabled = false;
                busy = true;
                App.Ops.Status(L.T("Ustawianie Samby…"));
                // Zmiana hasła albo nazwy: zalogowane komputery rozłączone, żeby nie wchodziły dalej starymi danymi.
                bool changed = saved == null || p != saved || name != currentLogin;
                try
                {
                    err = await Explorer3000.Linux.Services.SambaShares.SetupLoginAsync(p, name, changed);
                    if (err == null)
                    {
                        user = name;
                        App.Config.SambaLogin = name == account ? null : name;
                        ConfigService.Save(App.Config);
                    }
                }
                catch (Exception ex) { err = ex.Message; }
                finally
                {
                    // Także po wyjątku: inaczej okna nie dałoby się już zamknąć.
                    App.Ops.Status("");
                    busy = false;
                    ok.IsEnabled = true;
                }
            }
            if (err != null)
            {
                error.Text = err;
                error.IsVisible = true;
                return;
            }
            done = p;
            w.Close(true);
        }, primary: true);
        w.AddButton(offerSkip ? L.T("Pomiń - hasło już ustawione") : L.T("Anuluj"), () => w.Close(false));
        await w.ShowDialog<bool>(owner);
        if (done == null) return false;

        if (remember.IsChecked == true)
        {
            try { await Task.Run(() => ShareManager.SetSambaPassword(done)); }
            catch (Exception ex) { await Warn(L.T($"Hasło Samby jest ustawione, ale programowi nie udało się go zapamiętać:\n{ex.Message}")); }
        }
        App.Ops.Status(L.T($"Ustawiono logowanie do udziałów dla {user}"));
        RaiseListChanged(); // szczegóły odświeżają hasło
        await ShowSambaLoginDoneAsync(owner, share, user, done);
        return true;
    }

    /// <summary>Koniec kreatora: jak połączyć się z innych urządzeń, „Kopiuj dane logowania”.</summary>
    static async Task ShowSambaLoginDoneAsync(Window owner, SharedFolder? share, string user, string password)
    {
        var ip = LanAddresses.Get().FirstOrDefault()?.Address.ToString();
        var name = share?.Name.Trim() is { Length: > 0 } n ? n : L.T("nazwa-udziału");
        var w = new DialogWindow(L.T("Logowanie gotowe"), 600);
        w.Body.Children.Add(Look.Text(L.T($"Samba jest gotowa, a konto {user} ma hasło do udziałów."), 14, bold: true));
        w.Body.Children.Add(new SelectableTextBlock { Text = SmbNames.ConnectInstructions(name, ip, user), TextWrapping = TextWrapping.Wrap, FontSize = 13 });
        if (Explorer3000.Linux.Services.SambaShares.NeedsRelogin)
            w.Body.Children.Add(Look.Text(L.T("Twoje konto dostało prawo do udziałów, ale ten system wymaga ponownego zalogowania, zanim udział ruszy."), 12, muted: true));
        if (FirewallCommands("139,445").Select(f => f.Firewall).ToList() is { Count: > 0 } firewalls)
            w.Body.Children.Add(Look.Text(L.T($"Zapora {string.Join(", ", firewalls)} jest włączona - komendę otwierającą porty SMB znajdziesz w szczegółach udziału."), 12, muted: true));
        var credentials = SmbNames.CredentialsText(name, ip, user, password);
        w.AddButton(L.T("Kopiuj dane logowania"), async () =>
        {
            if (w.Clipboard is { } clip) await clip.SetTextAsync(credentials);
        });
        w.AddButton(L.T("Gotowe"), () => w.Close(true), primary: true);
        await w.ShowDialog<bool>(owner);
    }

    static readonly Dictionary<string, ShareDetailsWindow> Open = new();

    public static void ShowDetails(SharedFolder share)
    {
        if (Open.TryGetValue(share.Id, out var w))
        {
            w.Activate();
            return;
        }
        w = new ShareDetailsWindow(share);
        Open[share.Id] = w;
        w.Closed += (_, _) => Open.Remove(share.Id);
        w.Show();
    }

    internal static void RaiseListChanged() => ListChanged?.Invoke();
}

/// <summary>Okno nowego udostępnienia i edycji (jak na Windows).</summary>
public static class ShareDialog
{
    public readonly record struct Result(SharedFolder Share, string? Password, bool StartNow);

    public static async Task<Result?> Show(Window owner, SharedFolder share, bool isNew, string? currentPassword, IReadOnlyList<SharedFolder> others,
        Action<Window>? created = null)
    {
        var src = share.Clone();
        if (src.User.Length == 0) src.User = ShareEdit.DefaultUser();
        var w = new DialogWindow(isNew ? L.T("Udostępnij w sieci") : L.T($"Udostępnienie: {share.Name}"), 600);
        created?.Invoke(w);

        TextBlock Head(string text)
        {
            var t = Look.Text(text, 14, bold: true);
            t.Margin = new Thickness(0, 6, 0, 0);
            return t;
        }

        var path = new TextBox { Text = src.Path };
        var name = new TextBox { Text = src.Name.Length > 0 ? src.Name : src.Path.Length > 0 ? ShareEdit.DefaultName(src.Path) : "" };
        var browse = new Button { Content = "…", Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(browse, L.T("Wybierz folder"));
        browse.Click += async (_, _) =>
        {
            if (await FolderPickerWindow.PickAsync(w, L.T("Folder do udostępnienia"), path.Text) is { } p)
            {
                if ((name.Text ?? "").Trim().Length == 0 || name.Text == ShareEdit.DefaultName(path.Text ?? "")) name.Text = ShareEdit.DefaultName(p);
                path.Text = p;
            }
        };
        var pathRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        pathRow.Children.Add(browse);
        pathRow.Children.Add(path);
        w.Body.Children.Add(Head(L.T("Folder")));
        w.Body.Children.Add(pathRow);
        w.Body.Children.Add(Head(L.T("Nazwa")));
        w.Body.Children.Add(name);

        // --- sposób
        w.Body.Children.Add(Head(L.T("Sposób")));
        var protoRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        var protos = new List<(RadioButton Button, ShareProtocol Protocol)>();
        var protoHelp = Look.Text("", 13, muted: true);
        foreach (var p in new[] { ShareProtocol.Ftps, ShareProtocol.Smb, ShareProtocol.Https })
        {
            var rb = new RadioButton { Content = ShareEdit.ProtocolName(p), GroupName = "proto", IsChecked = src.Protocol == p, IsEnabled = ShareEdit.Available(p) };
            if (!ShareEdit.Available(p)) ToolTip.SetTip(rb, L.T("Niedostępne na tym komputerze"));
            protos.Add((rb, p));
            protoRow.Children.Add(rb);
        }
        if (!protos.Any(x => x.Button.IsChecked == true && x.Button.IsEnabled)) protos[0].Button.IsChecked = true;
        ShareProtocol Protocol() => protos.FirstOrDefault(x => x.Button.IsChecked == true).Protocol;
        w.Body.Children.Add(protoRow);
        w.Body.Children.Add(protoHelp);

        // --- dostęp i logowanie
        w.Body.Children.Add(Head(L.T("Dostęp")));
        var readOnly = new RadioButton { Content = L.T("Tylko odczyt"), GroupName = "access", IsChecked = src.ReadOnly && !src.UploadOnly };
        var readWrite = new RadioButton { Content = L.T("Odczyt i zapis"), GroupName = "access", IsChecked = !src.ReadOnly && !src.UploadOnly };
        ToolTip.SetTip(readWrite, L.T("Inni mogą dodawać, zmieniać i usuwać pliki w tym folderze"));
        // Skrzynka: tylko strona HTTPS z hasłem - inni wysyłają pliki, ale nie widzą zawartości folderu.
        var uploadOnly = new RadioButton { Content = L.T("Tylko wysyłanie (skrzynka)"), GroupName = "access", IsChecked = src.UploadOnly };
        ToolTip.SetTip(uploadOnly, L.T("Inni mogą tylko wrzucać pliki - bez przeglądania i pobierania; plik o zajętej nazwie dostaje dopisek (2). Tylko HTTPS z hasłem."));
        w.Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { readOnly, readWrite, uploadOnly } });

        w.Body.Children.Add(Head(L.T("Logowanie")));
        var loginPassword = new RadioButton { Content = L.T("Użytkownik i hasło"), GroupName = "login", IsChecked = src.Login == ShareLogin.Password };
        var loginGuest = new RadioButton { Content = L.T("Gość bez hasła (tylko odczyt)"), GroupName = "login", IsChecked = src.Login == ShareLogin.Guest };
        ToolTip.SetTip(loginGuest, L.T("Każdy w sieci lokalnej może przeglądać i pobierać pliki"));
        w.Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { loginPassword, loginGuest } });
        var smbHelp = Look.Text("", 13, muted: true);
        w.Body.Children.Add(smbHelp);
        var sambaPassword = new Button { Content = L.T("Skonfiguruj logowanie…"), HorizontalAlignment = HorizontalAlignment.Left };
        ToolTip.SetTip(sambaPassword, L.T("Hasło, którym inne komputery logują się do udziałów tego komputera, i przygotowanie Samby (wymaga hasła administratora)"));
        sambaPassword.Click += async (_, _) => await ShareUi.ConfigureSambaLoginAsync(w, new SharedFolder { Name = (name.Text ?? "").Trim() });
        w.Body.Children.Add(sambaPassword);

        var user = new TextBox { Text = src.User };
        var password = new TextBox { Text = ShareEdit.InitialPassword(share, isNew, currentPassword), FontFamily = new FontFamily("monospace") };
        var gen = new Button { Content = L.T("Losuj nowe"), Margin = new Thickness(6, 0, 0, 0) };
        gen.Click += (_, _) => password.Text = SharePasswords.Generate();
        var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0) };
        copy.Click += async (_, _) =>
        {
            if (w.Clipboard is { } clip) await clip.SetTextAsync(password.Text ?? "");
        };
        var passRow = new DockPanel();
        DockPanel.SetDock(copy, Dock.Right);
        DockPanel.SetDock(gen, Dock.Right);
        passRow.Children.Add(copy);
        passRow.Children.Add(gen);
        passRow.Children.Add(password);
        var passBlock = new StackPanel { Spacing = 6 };
        passBlock.Children.Add(Look.Text(L.T("Użytkownik"), 13, muted: true));
        passBlock.Children.Add(user);
        passBlock.Children.Add(Look.Text(L.T("Hasło (zapisane w magazynie haseł, nie w ustawieniach)"), 13, muted: true));
        passBlock.Children.Add(passRow);
        if (string.IsNullOrEmpty(password.Text))
            passBlock.Children.Add(Look.Text(L.T("Nie udało się odczytać dotychczasowego hasła (zablokowany magazyn haseł). Puste pole zostawia je bez zmian."), 12, muted: true));
        w.Body.Children.Add(passBlock);

        w.Body.Children.Add(Head(L.T("Port")));
        var port = new TextBox { Text = src.Port > 0 ? src.Port.ToString() : "", Width = 140, HorizontalAlignment = HorizontalAlignment.Left };
        w.Body.Children.Add(port);
        var auto = new CheckBox { Content = L.T("Uruchamiaj razem z Explorer3000"), IsChecked = src.AutoStart };
        ToolTip.SetTip(auto, L.T("Domyślnie wyłączone: udostępnienie startuje dopiero po kliknięciu"));
        w.Body.Children.Add(auto);
        var error = new TextBlock { Foreground = Look.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        w.Body.Children.Add(error);

        void Update()
        {
            protoHelp.Text = ShareEdit.ProtocolHelp(Protocol());
            bool guest = loginGuest.IsChecked == true;
            readWrite.IsEnabled = !guest;
            if (guest) readOnly.IsChecked = true;
            bool dropOk = !guest && Protocol() == ShareProtocol.Https;
            uploadOnly.IsEnabled = dropOk;
            if (!dropOk && uploadOnly.IsChecked == true) readOnly.IsChecked = true;
            bool smb = Protocol() == ShareProtocol.Smb;
            // SMB: logowanie kontem Samby albo gość (hasło programu nie ma tu zastosowania).
            passBlock.IsVisible = !guest && !smb;
            loginPassword.Content = smb ? L.T("Konto tego komputera") : L.T("Użytkownik i hasło");
            smbHelp.Text = smb && ShareManager.System is { } sys ? sys.LoginHelp(new SharedFolder { Login = guest ? ShareLogin.Guest : ShareLogin.Password }) : "";
            smbHelp.IsVisible = smbHelp.Text.Length > 0;
            sambaPassword.IsVisible = smb && !guest && ShareManager.System != null;
            port.PlaceholderText = L.T($"domyślny {SharedFolder.DefaultPort(Protocol())}");
            port.IsEnabled = Protocol() != ShareProtocol.Smb;
        }
        foreach (var (rb, _) in protos) rb.IsCheckedChanged += (_, _) => Update();
        loginGuest.IsCheckedChanged += (_, _) => Update();
        Update();
        protoHelp.MinHeight = 36; // opisy sposobów mają jedną albo dwie linie
        w.Reserve(passBlock);

        Result? result = null;
        void Save(bool startNow)
        {
            int portValue = 0;
            var portText = (port.Text ?? "").Trim();
            string? err = portText.Length > 0 && !int.TryParse(portText, out portValue) ? L.T("Port to liczba, np. 2121 (puste = domyślny).") : null;
            var s = src.Clone();
            s.Path = (path.Text ?? "").Trim().Trim('"');
            var n = (name.Text ?? "").Trim();
            s.Name = n.Length > 0 ? n : ShareEdit.DefaultName(s.Path);
            s.Protocol = Protocol();
            s.Login = loginGuest.IsChecked == true ? ShareLogin.Guest : ShareLogin.Password;
            s.UploadOnly = s.Login == ShareLogin.Password && s.Protocol == ShareProtocol.Https && uploadOnly.IsChecked == true;
            // Skrzynka zapisana jako „tylko odczyt” - poza stroną HTTPS (i w starszych wersjach) nic nie zapisze.
            s.ReadOnly = s.Login == ShareLogin.Guest || readOnly.IsChecked == true || s.UploadOnly;
            s.User = (user.Text ?? "").Trim();
            s.Port = portValue == SharedFolder.DefaultPort(s.Protocol) ? 0 : portValue;
            s.AutoStart = auto.IsChecked == true;
            var pw = password.Text ?? "";
            err ??= ShareEdit.Validate(s, others);
            bool ownPassword = s.Login == ShareLogin.Password && s.Protocol != ShareProtocol.Smb;
            if (err == null && ownPassword && pw.Length < 8 && !ShareEdit.KeepsPassword(share, isNew, currentPassword, pw))
                err = L.T("Hasło musi mieć co najmniej 8 znaków.");
            if (err != null)
            {
                error.Text = err;
                error.IsVisible = true;
                return;
            }
            result = new Result(s, ownPassword && pw.Length > 0 && (isNew || pw != currentPassword) ? pw : null, startNow);
            w.Close(true);
        }
        w.AddButton(L.T("Zapisz i uruchom"), () => Save(true), primary: true);
        w.AddButton(L.T("Zapisz"), () => Save(false));
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) => (string.IsNullOrEmpty(path.Text) ? path : name).Focus();
        await w.ShowDialog<bool>(owner);
        return result;
    }
}

/// <summary>
/// Szczegóły udostępnienia (jedno okno na udostępnienie): stan, adresy, użytkownik i hasło, odcisk certyfikatu,
/// komenda ufw (gdy zapora włączona), dziennik połączeń na bieżąco.
/// </summary>
public sealed class ShareDetailsWindow : DialogWindow
{
    readonly string _id;
    readonly TextBlock _state = Look.Text("", 15, bold: true);
    readonly StackPanel _info = new() { Spacing = 4 };
    readonly Button _toggle;
    readonly ListBox _log = new() { MinHeight = 160, MaxHeight = 260, FontFamily = new FontFamily("monospace"), FontSize = 12 };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    ShareLog? _logSource;
    string? _password;
    bool _passwordShown;
    (ShareState, int)? _shown;
    bool _closed;

    SharedFolder? Share => App.Config.SharedFolders.FirstOrDefault(s => s.Id == _id);

    public ShareDetailsWindow(SharedFolder share) : base(L.T($"Udostępnienie: {share.Name}"), 700)
    {
        _id = share.Id;
        ShowInTaskbar = true;
        CanResize = true;
        Body.MinHeight = share.Protocol == ShareProtocol.Https ? 700 : 520; // adresy, hasło i kody dochodzą po otwarciu
        Body.Children.Add(_state);
        Body.Children.Add(_info);
        Body.Children.Add(Look.Text(L.T("Dziennik połączeń (od uruchomienia programu)"), 14, bold: true));
        Body.Children.Add(Look.Framed(_log));

        _toggle = AddButton(L.T("Uruchom"), () =>
        {
            if (Share is not { } s) return;
            if (ShareManager.IsRunning(s.Id)) ShareUi.Stop(s);
            else ShareUi.Start(s);
        });
        AddButton(L.T("Edytuj…"), () =>
        {
            if (Share is { } s) ShareUi.Edit(s);
        });
        AddButton(L.T("Zamknij"), () => Close());

        ShareManager.Changed += OnChanged;
        ShareUi.ListChanged += OnListChanged;
        _timer.Tick += (_, _) => Refresh();
        Opened += async (_, _) =>
        {
            _timer.Start();
            if (Share is { Login: ShareLogin.Password } s) _password = await LoadPasswordAsync(s);
            Refresh(force: true);
            if (Share is { Protocol: ShareProtocol.Smb } smb) await ShareManager.RefreshSystemAsync(new[] { smb });
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            ShareManager.Changed -= OnChanged;
            ShareUi.ListChanged -= OnListChanged;
            if (_logSource != null) _logSource.Added -= OnLog;
        };
    }

    /// <summary>Hasło do pokazania: SMB = hasło Samby z kreatora logowania, inne = hasło udostępnienia.</summary>
    static Task<string?> LoadPasswordAsync(SharedFolder s) =>
        Task.Run(() => s.Protocol == ShareProtocol.Smb ? ShareManager.SambaPassword() : ShareManager.Password(s));

    void OnChanged(string id)
    {
        if (id != _id) return;
        Dispatcher.UIThread.Post(() =>
        {
            _tvCode = null; // zmiana stanu = serwer zatrzymany albo od nowa - stary kod już nie działa
            Refresh(force: true);
        });
    }

    void OnListChanged() => Dispatcher.UIThread.Post(async () =>
    {
        if (Share is not { } s)
        {
            Close();
            return;
        }
        Title = L.T($"Udostępnienie: {s.Name}");
        if (s.Login == ShareLogin.Password) _password = await LoadPasswordAsync(s);
        Refresh(force: true);
    });

    void OnLog(ShareEvent e) => Dispatcher.UIThread.Post(() =>
    {
        _log.Items.Add(LogLine(e));
        _log.ScrollIntoView(_log.Items.Count - 1);
    });

    static string LogLine(ShareEvent e) => $"{e.Time:HH:mm:ss}  {(e.Client ?? "").PadRight(15)}  {e.Text}";

    void Refresh(bool force = false)
    {
        // Po zamknięciu (hasło doczytane za późno) podpięłoby się znowu do dziennika i okno żyłoby dalej.
        if (_closed || Share is not { } s) return;
        var st = ShareManager.Status(s.Id);
        if (!force && _shown == (st.State, st.Connections)) return;
        _shown = (st.State, st.Connections);

        _state.Text = ShareEdit.StateText(st);
        _state.Foreground = st.State switch
        {
            ShareState.Running => Look.Connected,
            ShareState.Failed => Look.Error,
            _ => Look.Muted,
        };
        bool running = st.State == ShareState.Running;
        _toggle.Content = running ? L.T("Zatrzymaj") : L.T("Uruchom");
        _toggle.IsEnabled = st.State != ShareState.Starting;

        var log = ShareManager.Log(s.Id);
        if (!ReferenceEquals(log, _logSource))
        {
            if (_logSource != null) _logSource.Added -= OnLog;
            _logSource = log;
            _log.Items.Clear();
            foreach (var e in log.Items) _log.Items.Add(LogLine(e));
            log.Added += OnLog;
            if (_log.Items.Count > 0) _log.ScrollIntoView(_log.Items.Count - 1);
        }

        _info.Children.Clear();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        void Row(string label, string value, string? copy = null, Button? extra = null, bool mono = true)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(label, 13, muted: true);
            l.VerticalAlignment = VerticalAlignment.Center;
            var v = new TextBox { Text = value, IsReadOnly = true, Margin = new Thickness(0, 2), BorderThickness = new Thickness(0) };
            if (mono) v.FontFamily = new FontFamily("monospace");
            Grid.SetRow(l, r);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            grid.Children.Add(l);
            grid.Children.Add(v);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            if (extra != null) buttons.Children.Add(extra);
            if (copy != null)
            {
                var b = new Button { Content = L.T("Kopiuj") };
                b.Click += async (_, _) =>
                {
                    if (Clipboard is { } clip) await clip.SetTextAsync(copy);
                };
                buttons.Children.Add(b);
            }
            Grid.SetRow(buttons, r);
            Grid.SetColumn(buttons, 2);
            grid.Children.Add(buttons);
        }

        Row(L.T("Folder"), s.Path, mono: false);
        Row(L.T("Dostęp"), $"{ShareEdit.ProtocolName(s.Protocol)} - {ShareEdit.AccessText(s)}", mono: false);
        if (running)
        {
            var addresses = ShareManager.Addresses(s);
            if (addresses.Count == 0)
                Row(L.T("Adres"), L.T("brak adresu w sieci lokalnej - czy komputer jest podłączony do sieci?"), mono: false);
            for (int i = 0; i < addresses.Count; i++)
                Row(i == 0 ? L.T("Adres") : "", addresses[i], addresses[i]);
        }
        else if (s.Protocol != ShareProtocol.Smb) Row(L.T("Port"), s.EffectivePort.ToString());
        if (s.Login == ShareLogin.Password && s.Protocol != ShareProtocol.Smb)
        {
            Row(L.T("Użytkownik"), s.User, s.User);
            if (_password != null)
            {
                var show = new Button { Content = _passwordShown ? L.T("Ukryj") : L.T("Pokaż") };
                show.Click += (_, _) =>
                {
                    _passwordShown = !_passwordShown;
                    Refresh(force: true);
                };
                Row(L.T("Hasło"), _passwordShown ? _password : new string('•', 12), _password, show);
            }
            else Row(L.T("Hasło"), L.T("brak - ustaw je w „Edytuj…”"), mono: false);
        }
        else if (s.Login == ShareLogin.Password && s.Protocol == ShareProtocol.Smb && ShareManager.System != null)
        {
            // Konto Samby: hasło tylko, gdy zapamiętał je kreator logowania.
            var login = SmbNames.LoginName(App.Config.SambaLogin);
            Row(L.T("Użytkownik"), login, login);
            if (_password != null)
            {
                var show = new Button { Content = _passwordShown ? L.T("Ukryj") : L.T("Pokaż") };
                show.Click += (_, _) =>
                {
                    _passwordShown = !_passwordShown;
                    Refresh(force: true);
                };
                Row(L.T("Hasło Samby"), _passwordShown ? _password : new string('•', 12), _password, show);
            }
            else Row(L.T("Hasło Samby"), L.T("nieznane - ustaw je w „Skonfiguruj logowanie…”"), mono: false);
        }
        if (running && s.Protocol != ShareProtocol.Smb && ShareCertificate.CurrentFingerprint is { } fp)
            Row(L.T("Certyfikat SHA-256"), fp, fp);
        _info.Children.Add(grid);

        if (running && s.Protocol == ShareProtocol.Https && ShareManager.QrAddress(s) is { } qr)
            _info.Children.Add(QrPanel(s, qr));
        if (running && s.Protocol == ShareProtocol.Https)
        {
            if (s.Login == ShareLogin.Password) _info.Children.Add(TvPanel(s));
            _info.Children.Add(DavPanel(s));
        }

        if (s.Protocol == ShareProtocol.Smb && ShareManager.System is { } sys)
        {
            _info.Children.Add(Look.Text(sys.LoginHelp(s), 12, muted: true));
            if (s.Login == ShareLogin.Password)
            {
                var sambaPassword = new Button { Content = L.T("Skonfiguruj logowanie…"), HorizontalAlignment = HorizontalAlignment.Left };
                sambaPassword.Click += async (_, _) =>
                {
                    if (Share is { } cur) await ShareUi.ConfigureSambaLoginAsync(this, cur);
                };
                _info.Children.Add(sambaPassword);
            }
        }
        void CommandRow(string about, string cmd)
        {
            _info.Children.Add(Look.Text(about, 12, muted: true));
            var cmdRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var box = new TextBox { Text = cmd, IsReadOnly = true, FontFamily = new FontFamily("monospace"), TextWrapping = TextWrapping.Wrap };
            var copyCmd = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            copyCmd.Click += async (_, _) =>
            {
                if (Clipboard is { } clip) await clip.SetTextAsync(cmd);
            };
            Grid.SetColumn(copyCmd, 1);
            cmdRow.Children.Add(box);
            cmdRow.Children.Add(copyCmd);
            _info.Children.Add(cmdRow);
        }
        if (s.Protocol == ShareProtocol.Smb && Explorer3000.Linux.Services.SambaShares.SelinuxHint(s.Path) is { } selinux)
            CommandRow(L.T("SELinux nie wpuści serwera Samby do tego folderu - inne urządzenia dostaną odmowę dostępu. Wpisz w terminalu:"), selinux);
        foreach (var (firewall, command) in ShareUi.FirewallCommands(ShareEdit.Ports(s)))
            CommandRow(L.T($"Zapora {firewall} jest włączona - żeby inne urządzenia mogły się połączyć, otwórz port w terminalu (tylko dla sieci lokalnej):"), command);
        if (running && s.Protocol == ShareProtocol.Ftps)
            _info.Children.Add(Look.Text(L.T("Przy pierwszym połączeniu klient (FileZilla, Explorer3000, WinSCP) pokaże certyfikat tego komputera - porównaj odcisk z tym powyżej i zaakceptuj. Działa tylko w sieci lokalnej i tylko z szyfrowaniem (FTPS jawny, AUTH TLS)."), 12, muted: true));
    }

    (string Code, DateTime UntilUtc)? _tvCode;

    /// <summary>
    /// Telewizor: przycisk „Kod dla telewizora” → 6 cyfr dużą czcionką (10 minut, jednorazowy) do wpisania pilotem
    /// na stronie logowania zamiast hasła.
    /// </summary>
    Control TvPanel(SharedFolder s)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(Look.Text(L.T("Telewizor"), 13, bold: true));
        var button = new Button { Content = L.T("Kod dla telewizora"), VerticalAlignment = VerticalAlignment.Center };
        var code = new TextBlock { FontSize = 30, FontWeight = FontWeight.SemiBold, FontFamily = new FontFamily("monospace"), VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { button, code } });
        panel.Children.Add(Look.Text(L.T("Wpisz w przeglądarce telewizora adres strony (wyżej), a na stronie logowania - kod w polu „kod dla telewizora”. Kod działa 10 minut i tylko raz; złe kody liczą się jak złe hasła."), 12, muted: true));
        void Show()
        {
            if (_tvCode is { } c && c.UntilUtc > DateTime.UtcNow)
            {
                code.Text = c.Code[..3] + " " + c.Code[3..];
                ToolTip.SetTip(code, L.T($"Ważny do {c.UntilUtc.ToLocalTime():HH:mm}"));
                button.Content = L.T("Nowy kod");
            }
        }
        button.Click += (_, _) =>
        {
            _tvCode = ShareUi.NewTvCode(s);
            Show();
        };
        Show();
        return panel;
    }

    /// <summary>Folder jako dysk sieciowy (WebDAV): adresy dla Linuksa, Windows i innych, certyfikat do zaufania, opis.</summary>
    Control DavPanel(SharedFolder s)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(Look.Text(L.T("Dysk sieciowy (WebDAV)"), 13, bold: true));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*,Auto") };
        void Row(string label, string value)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(label, 13, muted: true);
            l.VerticalAlignment = VerticalAlignment.Center;
            var v = new TextBox { Text = value, IsReadOnly = true, Margin = new Thickness(0, 2), BorderThickness = new Thickness(0), FontFamily = new FontFamily("monospace") };
            var b = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            b.Click += async (_, _) =>
            {
                if (Clipboard is { } clip) await clip.SetTextAsync(value);
            };
            Grid.SetRow(l, r);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            Grid.SetRow(b, r);
            Grid.SetColumn(b, 2);
            grid.Children.Add(l);
            grid.Children.Add(v);
            grid.Children.Add(b);
        }
        var (https, davs) = ShareManager.DavAddresses(s);
        if (davs.Count > 0) Row(L.T("Linux"), davs[0]);
        Row(L.T("Windows"), ShareManager.DavWindowsAddress(s));
        Row(L.T("Certyfikat (Windows)"), ShareManager.CertificateAddress(s));
        if (https.Count > 0) Row(L.T("macOS, aplikacje"), https[0]);
        panel.Children.Add(grid);
        var help = Look.Text(ShareEdit.DavHelp(s), 12, muted: true);
        help.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(help);
        return panel;
    }

    /// <summary>Kod QR strony HTTPS z opisem (przy logowaniu hasłem adres zawiera klucz - logowanie bez wpisywania hasła).</summary>
    Control QrPanel(SharedFolder s, string address)
    {
        using var png = new MemoryStream(ShareQr.Png(address));
        var picture = new Image { Source = new Avalonia.Media.Imaging.Bitmap(png), Width = 200, Height = 200, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(picture, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        var frame = new Border { Background = Brushes.White, Padding = new Thickness(6), CornerRadius = new CornerRadius(6), Child = picture, VerticalAlignment = VerticalAlignment.Top };

        var text = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        text.Children.Add(Look.Text(L.T("Kod QR dla telefonu"), 13, bold: true));
        text.Children.Add(Look.Text(s.Login == ShareLogin.Password
            ? L.T("Zeskanuj aparatem telefonu - strona otworzy się od razu zalogowana. Kod działa do zatrzymania udostępnienia; pokazuj go tylko osobom, którym dajesz dostęp. Telewizor: wpisz adres powyżej i zaloguj się użytkownikiem i hasłem.")
            : L.T("Zeskanuj aparatem telefonu albo wpisz adres powyżej w przeglądarce telewizora."), 12, muted: true));
        text.Children.Add(Look.Text(L.T("Przeglądarka ostrzeże, że połączenie nie jest prywatne - to normalne przy certyfikacie z tego komputera (nie z urzędu certyfikacji). Wybierz „Zaawansowane” → „Przejdź dalej”; połączenie i tak jest szyfrowane. Odcisk certyfikatu powyżej pozwala sprawdzić, że to ten komputer."), 12, muted: true));
        var copy = new Button { Content = L.T("Kopiuj adres z kodu"), HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clip) await clip.SetTextAsync(address);
        };
        text.Children.Add(copy);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 8, 0, 0) };
        Grid.SetColumn(text, 1);
        grid.Children.Add(frame);
        grid.Children.Add(text);
        return grid;
    }
}