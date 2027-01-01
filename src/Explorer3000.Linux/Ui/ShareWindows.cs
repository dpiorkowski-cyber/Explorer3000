using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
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

    /// <summary>Kod dla telewizora: 6 cyfr do wpisania na stronie logowania (10 minut, jednorazowy).</summary>
    public static (string Code, DateTime UntilUtc)? NewTvCode(SharedFolder share)
    {
        try { return ShareManager.NewTvCode(share); }
        catch (Exception ex)
        {
            _ = Warn(L.T("Nie udało się przygotować kodu dla telewizora. Zatrzymaj udostępnienie, uruchom je i spróbuj ponownie.") + "\n\n" + SystemMessages.Explain(ex.Message));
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

    /// <summary>Coś się nie udało: komunikat z radą i „Spróbuj ponownie”. True = spróbuj.</summary>
    static async Task<bool> Failed(string what, string error) =>
        Owner is { } o && await Dialogs.Retry(o, L.T("Udostępnianie"), what + "\n\n" + SystemMessages.Explain(error));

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
        var share = new SharedFolder { Protocol = ShareEdit.Ways[0], Path = path ?? "", Name = path != null ? ShareEdit.DefaultName(path) : "" };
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
        if (!await Dialogs.Confirm(owner, L.T("Udostępnianie"), SystemServices.AdoptQuestion(svc), L.T("Przejmij"), L.T("Anuluj"))) return;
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
        if (!run && !await Dialogs.Confirm(owner, L.T("Udostępnianie"), SystemServices.StopQuestion(svc), L.T("Zatrzymaj"), L.T("Anuluj"))) return;
        App.Ops.Status(run ? L.T($"Uruchamianie: {svc.Name}…") : L.T($"Zatrzymywanie: {svc.Name}…"));
        var error = await scanner.SetRunningAsync(svc, run);
        App.Ops.Status(error == null ? (run ? L.T($"Uruchomiono: {svc.Name}") : L.T($"Zatrzymano: {svc.Name}")) : "");
        if (error != null) await Warn(error);
        await SystemServices.RefreshAsync();
    }

    /// <summary>Szczegóły usługi systemu: opis, uwagi, adresy; kopiowanie adresów i komendy zapory.</summary>
    public static async void ShowSystemDetails(SystemService svc)
    {
        if (Owner is { } owner) await SystemDetails(svc).ShowDialog<bool>(owner);
    }

    public static DialogWindow SystemDetails(SystemService svc)
    {
        var w = new DialogWindow(svc.Name, 620);
        // Najpierw, czy działa i jaki adres wpisać; skąd program to wie, na końcu.
        var form = Pieces.Form(out var row, 90);
        var state = Look.Text(svc.Running switch { true => L.T("działa"), false => L.T("zatrzymane"), _ => L.T("nie wiadomo, czy działa") }, 16, bold: true);
        state.Foreground = svc.Running switch { true => Look.Ok, _ => Look.TextColor };
        row(L.T("Stan"), state, null);
        row(L.T("Folder"), new TextBox { Text = svc.Where, IsReadOnly = true, Height = 32, MinHeight = 0 }, null);
        w.Body.Children.Add(form);
        var copies = CopyRow.Grid(90);
        var addresses = SystemServices.Addresses(svc);
        new CopyRow(copies, L.T("Adres"), addresses.Count > 1 ? 2 : 1).Set(addresses.Count > 0 ? string.Join("\n", addresses) : null,
            addresses.Count > 0 ? null : L.T("Ten komputer nie jest teraz w sieci."), L.T("Ten komputer nie jest teraz w sieci."));
        var firewall = ServiceFirewallCommand(svc);
        new CopyRow(copies, L.T("Zapora"), firewall.Contains('\n') ? 2 : 1).Set(firewall);
        w.Body.Children.Add(copies);
        void Text(string text, IBrush color)
        {
            var t = Look.Text(text, 13);
            t.Foreground = color;
            t.TextWrapping = TextWrapping.Wrap;
            w.Body.Children.Add(t);
        }
        Text(L.T("Adres wpisz na drugim urządzeniu w tej samej sieci. Gdy się nie łączy, polecenie z wiersza „Zapora”, wpisane w terminalu, przepuści to połączenie."), Look.Muted);
        foreach (var warning in svc.Warnings) Text("⚠ " + warning, Look.Warning);
        foreach (var info in svc.Info) Text("• " + info, Look.TextColor);
        Text(SystemServices.About(svc), Look.Muted);
        w.AddButton(L.T("Zamknij"), () => w.Close(true), primary: true);
        return w;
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
                    if (await Failed(L.T($"Nie udało się zainstalować secret-tool. Zainstaluj go sam ({SystemPackages.Hint(SystemPackages.SecretTool)}) albo spróbuj jeszcze raz."), error)) continue;
                    return false;
                }
                if (await Failed(L.T("Nie udało się zapisać hasła udostępnienia. Odblokuj pęk kluczy systemu i spróbuj ponownie."), ex.Message)) continue;
                return false;
            }
        }
    }

    public static async void Remove(SharedFolder share)
    {
        if (Owner is not { } owner) return;
        if (!await Dialogs.Confirm(owner, L.T("Udostępnianie"),
                L.T($"Usunąć udostępnienie „{share.Name}”?\n\nFolder i pliki zostają, inni tracą tylko dostęp przez sieć."), L.T("Usuń"), L.T("Anuluj")))
            return;
        while (true)
        {
            try
            {
                await ShareManager.ForgetAsync(share);
                break;
            }
            catch (Exception ex)
            {
                if (!await Failed(L.T($"Nie udało się usunąć udziału „{share.Name}” z systemu. Udostępnienie zostaje na liście."), ex.Message)) return;
            }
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
            if (await Failed(L.T($"Nie udało się zatrzymać udostępnienia „{share.Name}”. Może dalej być widoczne w sieci."), ex.Message)) return await StopAsync(share);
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
            if (await Failed(L.T($"Nie udało się uruchomić udostępnienia „{share.Name}”. Popraw przyczynę (np. inny port w „Edytuj…”) i spróbuj ponownie."), ex.Message)) return await StartAsync(share);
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
                if (await Failed(L.T($"Nie udało się uruchomić udostępnienia „{share.Name}”. Popraw przyczynę i spróbuj ponownie."), ex.Message)) continue;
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
        w.Footer.Children.Add(Pieces.CopyButton(() => cmd));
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
        var copy = Pieces.CopyButton(() => password.Text ?? "");
        copy.Margin = new Thickness(6, 0, 0, 0);
        var passRow = new DockPanel();
        DockPanel.SetDock(copy, Dock.Right);
        DockPanel.SetDock(gen, Dock.Right);
        passRow.Children.Add(copy);
        passRow.Children.Add(gen);
        passRow.Children.Add(password);
        w.Body.Children.Add(passRow);
        var remember = new CheckBox { Content = L.T("Zapamiętaj hasło w Explorer3000 (szczegóły udziału pokażą je i skopiują)"), IsChecked = true };
        w.Body.Children.Add(remember);
        var status = w.Status; // postęp i błąd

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
                Pieces.Enable(ok!, false, L.T("Trwa ustawianie Samby."));
                busy = true;
                App.Ops.Status(L.T("Ustawianie Samby…"));
                status.Info(L.T("Ustawiam Sambę. System może zapytać o hasło administratora."));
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
                    Pieces.Enable(ok, true, "");
                }
                if (err != null)
                {
                    status.Error(L.T($"Nie udało się ustawić Samby. {SystemMessages.Explain(err)}"),
                        (L.T("Pokaż komendy"), () => _ = ShowCommandsAsync(w, share?.Login == ShareLogin.Guest)));
                    return;
                }
            }
            if (err != null)
            {
                status.Error(err);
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
            catch (Exception ex) { await Warn(L.T($"Hasło Samby jest ustawione, ale programowi nie udało się go zapamiętać. Zapisz je sobie (przycisk „Kopiuj adres i hasło do wysłania” w następnym oknie) albo odblokuj pęk kluczy i skonfiguruj logowanie jeszcze raz.") + "\n\n" + SystemMessages.Explain(ex.Message)); }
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
        var smb = share ?? new SharedFolder { Name = name, Protocol = ShareProtocol.Smb };
        var (unc, url) = SmbNames.ConnectAddresses(name, ip);
        var w = new DialogWindow(L.T("Logowanie gotowe"), 700);
        w.Body.Children.Add(Look.Text(L.T("Gotowe. Tymi danymi zalogujesz się z innego urządzenia."), 15, bold: true));
        var rows = CopyRow.Grid(150, extra: true);
        new CopyRow(rows, "Windows").Set(unc); // i18n: bez tłumaczenia
        new CopyRow(rows, L.T("Mac, Linux, telefon")).Set(url);
        new CopyRow(rows, L.T("Użytkownik")).Set(user);
        new CopyRow(rows, L.T("Hasło")).Set(password);
        var help = new HelpMark(L.T("Jak się połączyć"), ShareEdit.HowToConnectMore(smb)) { Height = 32, Margin = new Thickness(6, 0, 0, 0) };
        Grid.SetColumn(help, 3);
        rows.Children.Add(help);
        w.Body.Children.Add(rows);
        if (Explorer3000.Linux.Services.SambaShares.NeedsRelogin)
            w.Body.Children.Add(new TextBlock { Text = L.T("Wyloguj się i zaloguj ponownie na tym komputerze, zanim uruchomisz udział. Dopiero wtedy Twoje konto dostanie do niego prawo."), FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Look.Warning });
        if (FirewallCommands("139,445").Select(f => f.Firewall).ToList() is { Count: > 0 } firewalls)
            w.Body.Children.Add(new TextBlock { Text = L.T($"Zapora {string.Join(", ", firewalls)} jest włączona i może zatrzymać połączenia. Polecenie, które ją otwiera, jest w szczegółach udziału, w sekcji „Zapora”."), FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Look.Warning });
        var message = ShareEdit.Message(smb, [unc, url], user, password);
        var copy = Pieces.CopyButton(() => message, L.T("Kopiuj adres i hasło do wysłania"));
        copy.Classes.Add("accent");
        w.Footer.Children.Add(copy);
        w.AddButton(L.T("Zamknij"), () => w.Close(true));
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

        const double Label = 100;
        var path = new TextBox { Text = src.Path };
        var name = new TextBox { Text = src.Name.Length > 0 ? src.Name : src.Path.Length > 0 ? ShareEdit.DefaultName(src.Path) : "" };
        var browse = new Button { Content = "…" };
        ToolTip.SetTip(browse, L.T("Wybierz folder"));
        browse.Click += async (_, _) =>
        {
            if (await FolderPickerWindow.PickAsync(w, L.T("Folder do udostępnienia"), path.Text) is { } p)
            {
                if ((name.Text ?? "").Trim().Length == 0 || name.Text == ShareEdit.DefaultName(path.Text ?? "")) name.Text = ShareEdit.DefaultName(p);
                path.Text = p;
            }
        };
        var place = Pieces.Form(out var placeRow, Label);
        placeRow(L.T("Folder:"), path, browse);
        placeRow(L.T("Nazwa:"), name, null);
        w.Body.Children.Add(place);

        // --- kto to otworzy: od tego zależy sposób udostępnienia
        w.Body.Children.Add(Head(L.T("Kto ma to otworzyć?")));
        var ways = new List<(RadioButton Button, ShareProtocol Protocol)>();
        var cards = new StackPanel { Spacing = 6 };
        foreach (var p in ShareEdit.Ways)
        {
            var rb = new RadioButton { GroupName = "proto", IsChecked = src.Protocol == p };
            cards.Children.Add(Pieces.ChoiceCard(rb, ShareEdit.Audience(p), ShareEdit.AudienceHelp(p)));
            Pieces.Enable(rb, ShareEdit.Available(p), L.T("Na tym komputerze nie da się tak udostępniać."));
            ways.Add((rb, p));
        }
        if (!ways.Any(x => x.Button.IsChecked == true && x.Button.IsEnabled)) ways[0].Button.IsChecked = true;
        ShareProtocol Protocol() => ways.FirstOrDefault(x => x.Button.IsChecked == true).Protocol;
        w.Body.Children.Add(cards);
        var lifetime = Steady.Lines(Look.Text("", 13, muted: true), 1);
        w.Body.Children.Add(lifetime);

        // --- dostęp i logowanie
        w.Body.Children.Add(Head(L.T("Co wolno?")));
        var readOnly = new RadioButton { Content = L.T("Tylko odczyt"), GroupName = "access", IsChecked = src.ReadOnly && !src.UploadOnly };
        var readWrite = new RadioButton { Content = L.T("Odczyt i zapis"), GroupName = "access", IsChecked = !src.ReadOnly && !src.UploadOnly };
        ToolTip.SetTip(readWrite, L.T("Inni mogą dodawać, zmieniać i usuwać pliki w tym folderze"));
        // Tylko strona HTTPS z hasłem: inni wysyłają pliki, ale nie widzą zawartości folderu.
        var uploadOnly = new RadioButton { Content = L.T("Tylko wysyłanie do mnie"), GroupName = "access", IsChecked = src.UploadOnly };
        ToolTip.SetTip(uploadOnly, L.T("Inni mogą tylko wrzucać pliki, bez przeglądania i pobierania. Plik o zajętej nazwie dostaje dopisek (2)."));
        w.Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { readOnly, readWrite, uploadOnly } });
        var accessWhy = Steady.Lines(Look.Text("", 12, muted: true), 1); // powód szarej opcji widać, nie tylko w dymku
        w.Body.Children.Add(accessWhy);

        w.Body.Children.Add(Head(L.T("Logowanie")));
        var loginPassword = Steady.Captions(new RadioButton { Content = L.T("Użytkownik i hasło"), MinWidth = 220, GroupName = "login", IsChecked = src.Login == ShareLogin.Password },
            L.T("Użytkownik i hasło"), L.T("Konto tego komputera"));
        loginPassword.HorizontalContentAlignment = HorizontalAlignment.Left;
        var loginGuest = new RadioButton { Content = L.T("Gość bez hasła (tylko odczyt)"), GroupName = "login", IsChecked = src.Login == ShareLogin.Guest };
        ToolTip.SetTip(loginGuest, L.T("Każdy w sieci lokalnej może przeglądać i pobierać pliki"));
        w.Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { loginPassword, loginGuest } });
        var smbHelp = Steady.Lines(Look.Text("", 13, muted: true), 4);
        var sambaPassword = new Button { Content = L.T("Skonfiguruj logowanie…"), HorizontalAlignment = HorizontalAlignment.Left };
        ToolTip.SetTip(sambaPassword, L.T("Hasło, którym inne komputery logują się do udziałów tego komputera, i przygotowanie Samby (wymaga hasła administratora)"));
        sambaPassword.Click += async (_, _) => await ShareUi.ConfigureSambaLoginAsync(w, new SharedFolder { Name = (name.Text ?? "").Trim() });
        var sambaSlot = new Slot(sambaPassword);
        var smbBlock = new StackPanel { Spacing = 6, Children = { smbHelp, sambaSlot } };

        var user = new TextBox { Text = src.User };
        var password = new TextBox { Text = ShareEdit.InitialPassword(share, isNew, currentPassword), FontFamily = new FontFamily("monospace") };
        ToolTip.SetTip(password, L.T("Zapisane w magazynie haseł systemu, nie w ustawieniach programu"));
        var gen = new Button { Content = L.T("Losuj nowe") };
        gen.Click += (_, _) => password.Text = SharePasswords.Generate();
        var copy = Pieces.CopyButton(() => password.Text ?? "");
        var passBlock = new StackPanel { Spacing = 6 };
        var passForm = Pieces.Form(out var passRow, Label);
        passRow(L.T("Użytkownik:"), user, null);
        passRow(L.T("Hasło:"), password, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { gen, copy } });
        passBlock.Children.Add(passForm);
        if (string.IsNullOrEmpty(password.Text))
        {
            var kept = Look.Text(L.T("Nie udało się odczytać dotychczasowego hasła (zablokowany magazyn haseł). Puste pole zostawia je bez zmian."), 12, muted: true);
            kept.TextWrapping = TextWrapping.Wrap;
            passBlock.Children.Add(kept);
        }
        // Pola hasła, opis Samby albo nic (gość): w tym samym miejscu.
        var login = new Variants(passBlock, smbBlock);
        w.Body.Children.Add(login);

        var port = new TextBox { Text = src.Port > 0 ? src.Port.ToString() : "", Width = 150, HorizontalAlignment = HorizontalAlignment.Left };
        var auto = new CheckBox { Content = L.T("Uruchamiaj razem z Explorer3000"), IsChecked = src.AutoStart };
        ToolTip.SetTip(auto, L.T("Domyślnie wyłączone: udostępnienie startuje dopiero po kliknięciu"));
        var rest = Pieces.Form(out var restRow, Label);
        restRow(L.T("Port:"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { port, auto } }, null);
        w.Body.Children.Add(rest);
        var status = w.Status;

        void Update()
        {
            lifetime.Text = ShareEdit.Lifetime(Protocol());
            bool guest = loginGuest.IsChecked == true;
            Pieces.Enable(readWrite, !guest, L.T("Gość bez hasła może tylko czytać."));
            if (guest) readOnly.IsChecked = true;
            bool dropOk = !guest && Protocol() == ShareProtocol.Https;
            var dropWhy = L.T("„Tylko wysyłanie do mnie” działa w przeglądarce i z hasłem.");
            Pieces.Enable(uploadOnly, dropOk, dropWhy);
            if (!dropOk && uploadOnly.IsChecked == true) readOnly.IsChecked = true;
            accessWhy.Text = guest ? L.T("Gość bez hasła może tylko czytać.") : dropOk ? "" : dropWhy;
            bool smb = Protocol() == ShareProtocol.Smb;
            // SMB: logowanie kontem Samby albo gość (hasło programu nie ma tu zastosowania).
            loginPassword.Content = smb ? L.T("Konto tego komputera") : L.T("Użytkownik i hasło");
            smbHelp.Text = smb && ShareManager.System is { } sys ? sys.LoginHelp(new SharedFolder { Login = guest ? ShareLogin.Guest : ShareLogin.Password }) : "";
            sambaSlot.Shown = smb && !guest && ShareManager.System != null;
            login.Show(smb ? smbBlock : guest ? null : passBlock);
            port.PlaceholderText = L.T($"domyślny {SharedFolder.DefaultPort(Protocol())}");
            Pieces.Enable(port, !smb, L.T("Udział Samby ma zawsze te same porty."));
        }
        foreach (var (rb, _) in ways) rb.IsCheckedChanged += (_, _) => Update();
        loginGuest.IsCheckedChanged += (_, _) => Update();
        Update();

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
                status.Error(err);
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
