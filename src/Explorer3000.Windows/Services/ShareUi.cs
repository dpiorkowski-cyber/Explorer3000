using System.Windows;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Services;

/// <summary>
/// Udostępnianie w oknach Windows: nowe / edycja / usuwanie (lista w config.json, hasła w magazynie haseł),
/// start z pytaniem o zaporę, okno szczegółów. Pasek boczny i menu folderu wołają tylko to.
/// </summary>
public static class ShareUi
{
    /// <summary>Lista udostępnień w ustawieniach się zmieniła (pasek boczny przebudowuje sekcję).</summary>
    public static event Action? ListChanged;

    static bool _firewallDeclined;

    static Window? Owner =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;

    /// <summary>Przy starcie programu (App): hak sprawdzenia sieci, autostart.</summary>
    public static void Install()
    {
        ShareManager.NetworkCheck = () =>
        {
            var (pub, priv) = ShareSystem.PublicNetworks();
            return pub.Count > 0 && !priv ? PublicMessage(pub) : null;
        };
        ShareManager.System = new WindowsSmb();
        SystemServices.Scanner = new SystemServicesWindows();
        Application.Current.Exit += (_, _) => StopAll();
    }

    public static void StartAuto()
    {
        var list = App.Config.SharedFolders.ToList();
        _ = ShareManager.StartAutoAsync(list);
        _ = ShareManager.RefreshSystemAsync(list); // udziały SMB z poprzedniej sesji
        // Jednorazowe linki: lista prosto z ustawień; serwer linków rusza tylko, gdy są aktywne.
        ShareLinks.Install(App.Config.ShareLinks, App.Config.ShareLinkPort);
        ShareLinks.Changed += () => Application.Current.Dispatcher.InvokeAsync(() =>
        {
            ShareLinks.Prune();
            App.Ops.SaveConfig();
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

    static ShareLinkDialog? _links;

    /// <summary>„Udostępnij link…” z menu pliku / folderu albo lista linków z paska bocznego (path = null).</summary>
    public static void ShowLinks(string? path)
    {
        if (_links != null)
        {
            if (path != null) _links.ForPath(path);
            _links.Activate();
            return;
        }
        _links = new ShareLinkDialog(path) { Owner = Application.Current.MainWindow?.IsVisible == true ? Application.Current.MainWindow : null };
        _links.Closed += (_, _) => _links = null;
        _links.Show();
    }

    /// <summary>Nowy link (zapora, serwer linków); błąd w oknie, null = nie powstał.</summary>
    public static async Task<ShareLink?> CreateLinkAsync(string path, TimeSpan valid, int maxDownloads)
    {
        if (!await EnsureFirewallAsync()) return null;
        try
        {
            var link = await Task.Run(() => ShareLinks.CreateAsync(path, valid, maxDownloads));
            App.Ops.Status(L.T($"Utworzono link: {link.Name}"));
            return link;
        }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się utworzyć linku:\n{ex.Message}"));
            return null;
        }
    }

    /// <summary>Kod dla telewizora: 6 cyfr do wpisania na stronie logowania (10 minut, jednorazowy).</summary>
    public static (string Code, DateTime UntilUtc)? NewTvCode(SharedFolder share)
    {
        try { return ShareManager.NewTvCode(share); }
        catch (Exception ex)
        {
            Warn(ex.Message);
            return null;
        }
    }

    static string PublicMessage(IReadOnlyList<string> networks) =>
        L.T($"Sieć „{string.Join("”, „", networks)}” ma w Windows profil „Publiczna” (np. kawiarnia, hotel) - w takiej sieci udostępnianie jest wyłączone. Jeśli to Twoja sieć domowa albo firmowa, zmień profil na „Prywatna”: Ustawienia → Sieć i Internet → właściwości połączenia.");

    static void Warn(string text) =>
        MessageBox.Show(Owner!, text, L.T("Udostępnianie"), MessageBoxButton.OK, MessageBoxImage.Warning);

    static bool Ask(string text) =>
        MessageBox.Show(Owner!, text, L.T("Udostępnianie"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Nowe udostępnienie (z menu folderu albo „+” w pasku). Ten sam folder już udostępniony = jego okno.</summary>
    public static async void New(string? path)
    {
        if (path != null && App.Config.SharedFolders.FirstOrDefault(s => PathUtil.SamePath(s.Path, path)) is { } existing)
        {
            ShowDetails(existing);
            return;
        }
        var share = new SharedFolder { Path = path ?? "", Name = path != null ? ShareEdit.DefaultName(path) : "" };
        var dlg = new ShareDialog(share, isNew: true, null, App.Config.SharedFolders) { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        var s = dlg.Result;
        if (!await SavePasswordAsync(s, dlg.Password)) return;
        App.Config.SharedFolders.Add(s);
        App.Config.SidebarSharesExpanded = true;
        App.Ops.SaveConfig();
        ListChanged?.Invoke();
        if (dlg.StartNow && await StartAsync(s)) ShowDetails(s);
    }

    public static async void Edit(SharedFolder share)
    {
        var current = share.Login == ShareLogin.Password ? await Task.Run(() => ShareManager.Password(share)) : null;
        var others = App.Config.SharedFolders.Where(x => x.Id != share.Id).ToList();
        var dlg = new ShareDialog(share, isNew: false, current, others) { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        var s = dlg.Result;
        if (!await SavePasswordAsync(s, dlg.Password)) return;
        int i = App.Config.SharedFolders.FindIndex(x => x.Id == share.Id);
        if (i < 0) return;
        bool wasRunning = ShareManager.Status(share.Id).State is ShareState.Running or ShareState.Starting;
        // Działające: najpierw stare zatrzymane (udział SMB pod starą nazwą znika), potem od nowa z nowymi ustawieniami.
        if (wasRunning && !await StopAsync(share)) return;
        App.Config.SharedFolders[i] = s;
        App.Ops.SaveConfig();
        ListChanged?.Invoke();
        if (wasRunning || dlg.StartNow) await StartAsync(s);
    }

    /// <summary>
    /// Udział SMB ustawiony poza programem → udostępnienie Explorer3000: okno z jego ustawieniami, potem start, który
    /// zastępuje udział systemowy (<see cref="SharedFolder.ReplaceSystemShare"/>).
    /// </summary>
    public static async void Adopt(SystemService svc)
    {
        if (svc.Kind != SystemServiceKind.Smb || svc.Path == null) return;
        if (!Ask(SystemServices.AdoptQuestion(svc))) return;
        var share = new SharedFolder { Name = svc.Name, Path = svc.Path, Protocol = ShareProtocol.Smb, ReadOnly = svc.ReadOnly };
        var others = App.Config.SharedFolders.ToList();
        var dlg = new ShareDialog(share, isNew: true, null, others) { Owner = Owner };
        if (dlg.ShowDialog() != true) return;
        var s = dlg.Result;
        if (!await SavePasswordAsync(s, dlg.Password)) return;
        App.Config.SharedFolders.Add(s);
        App.Config.SidebarSharesExpanded = true;
        App.Ops.SaveConfig();
        ListChanged?.Invoke();
        if (s.Protocol == ShareProtocol.Smb) s.ReplaceSystemShare = svc.Name;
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

    /// <summary>Zatrzymanie (z pytaniem) albo uruchomienie usługi systemu - okno administratora.</summary>
    public static async void SetServiceRunning(SystemService svc, bool run)
    {
        if (SystemServices.Scanner is not { } scanner) return;
        if (!run && !Ask(SystemServices.StopQuestion(svc))) return;
        App.Ops.Status(run ? L.T($"Uruchamianie: {svc.Name}…") : L.T($"Zatrzymywanie: {svc.Name}…"));
        var error = await scanner.SetRunningAsync(svc, run);
        App.Ops.Status(error == null ? (run ? L.T($"Uruchomiono: {svc.Name}") : L.T($"Zatrzymano: {svc.Name}")) : "");
        if (error != null) Warn(error);
        await SystemServices.RefreshAsync();
    }

    /// <summary>Szczegóły usługi systemu (opis, uwagi, adresy) z kopiowaniem adresów.</summary>
    public static void ShowSystemDetails(SystemService svc)
    {
        var text = SystemServices.Details(svc);
        if (MessageBox.Show(Owner!, text + "\n\n" + L.T("Skopiować adresy do schowka?"), svc.Name, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            CopyText(string.Join("\n", SystemServices.Addresses(svc)), L.T("Skopiowano adresy"));
    }

    public static void CopyText(string text, string status)
    {
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
            App.Ops.Status(status);
        }
        catch (Exception ex)
        {
            Warn(ex.Message);
        }
    }

    static async Task<bool> SavePasswordAsync(SharedFolder s, string? password)
    {
        if (password == null) return true;
        try
        {
            await Task.Run(() => ShareManager.SetPassword(s, password));
            return true;
        }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się zapisać hasła udostępnienia:\n{ex.Message}"));
            return false;
        }
    }

    public static async void Remove(SharedFolder share)
    {
        if (!Ask(L.T($"Usunąć udostępnienie „{share.Name}”?\n\nFolder i pliki zostają, inni tracą tylko dostęp przez sieć.")))
            return;
        try { await ShareManager.ForgetAsync(share); }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się usunąć udziału z systemu:\n{ex.Message}"));
            return;
        }
        App.Config.SharedFolders.RemoveAll(x => x.Id == share.Id);
        App.Ops.SaveConfig();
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
            Warn(L.T($"Nie udało się zatrzymać udostępnienia „{share.Name}”:\n{ex.Message}"));
            return false;
        }
    }

    public static async void Start(SharedFolder share, bool details = false)
    {
        if (await StartAsync(share) && details) ShowDetails(share);
    }

    /// <summary>
    /// Kreator osobnego konta do udziałów; po założeniu - jak połączyć się z innych urządzeń i „Kopiuj dane logowania”.
    /// True = konto gotowe.
    /// </summary>
    public static async Task<bool> ConfigureAccountAsync(SharedFolder? share)
    {
        var saved = await Task.Run(ShareManager.SambaPassword);
        var dlg = new ShareAccountDialog(saved) { Owner = Owner };
        if (dlg.ShowDialog() != true || dlg.Account == null || dlg.Password == null) return false;
        ListChanged?.Invoke(); // szczegóły odświeżają konto i hasło
        var ip = LanAddresses.Get().FirstOrDefault()?.Address.ToString();
        var name = share?.Name.Trim() is { Length: > 0 } n ? n : L.T("nazwa-udziału");
        var user = WindowsSmb.SeparateAccountFull ?? dlg.Account;
        var text = L.T($"Konto {user} jest gotowe.") + "\n\n" + SmbNames.ConnectInstructions(name, ip, user)
            + "\n\n" + L.T("Skopiować dane logowania (adres, użytkownik, hasło) do schowka?");
        if (MessageBox.Show(Owner!, text, L.T("Logowanie gotowe"), MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            CopyText(SmbNames.CredentialsText(name, ip, user, dlg.Password), L.T("Skopiowano dane logowania"));
        return true;
    }

    /// <summary>Uruchomienie z okna: pytanie o zaporę, błąd w oknie (profil „Publiczna” z przyciskiem do ustawień).</summary>
    public static async Task<bool> StartAsync(SharedFolder share)
    {
        // Osobne konto jeszcze nie założone: najpierw kreator (anulowany = bez startu).
        if (share.Protocol == ShareProtocol.Smb && share.SeparateAccount && WindowsSmb.SeparateAccountName == null
            && !await ConfigureAccountAsync(share))
            return false;
        if (share.Protocol != ShareProtocol.Smb && !await EnsureFirewallAsync()) return false;
        try
        {
            await ShareManager.StartAsync(share);
            App.Ops.Status(L.T($"Udostępniono: {share.Name}"));
            return true;
        }
        catch (Exception ex)
        {
            var (pub, priv) = await Task.Run(ShareSystem.PublicNetworks);
            if (pub.Count > 0 && !priv)
            {
                if (MessageBox.Show(Owner!, ex.Message + "\n\n" + L.T("Otworzyć ustawienia sieci?"), L.T("Udostępnianie"),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                    ShareSystem.OpenNetworkSettings();
            }
            else Warn(L.T($"Nie udało się uruchomić udostępnienia „{share.Name}”:\n{ex.Message}"));
            return false;
        }
    }

    /// <summary>
    /// Zapora przed startem wbudowanego serwera (udostępnienie albo serwer linków): brak reguły = pytanie o dodanie.
    /// False = anulowane.
    /// </summary>
    static async Task<bool> EnsureFirewallAsync()
    {
        if (_firewallDeclined) return true;
        var fw = await Task.Run(() => ShareSystem.Check());
        if (fw is not (ShareSystem.Firewall.NoRule or ShareSystem.Firewall.Blocked)) return true;
        var text = (fw == ShareSystem.Firewall.Blocked
                ? L.T("Zapora Windows blokuje połączenia do Explorer3000 - inne urządzenia nie połączą się z udostępnieniem.")
                : L.T("Zapora Windows nie ma reguły dla Explorer3000 - inne urządzenia mogą się nie połączyć."))
            + "\n\n" + L.T("Dodać regułę (tylko sieci prywatne)? Potrzebne uprawnienia administratora.\n\nTak - dodaj regułę\nNie - uruchom bez reguły\nAnuluj - nie uruchamiaj");
        var r = MessageBox.Show(Owner!, text, L.T("Udostępnianie"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.No) _firewallDeclined = true;
        else if (!await Task.Run(() => ShareSystem.AddRule()))
            Warn(L.T("Reguła zapory nie została dodana (anulowane albo brak uprawnień). Udostępnienie i tak wystartuje; Windows może zapytać o zgodę osobno."));
        return true;
    }

    static readonly Dictionary<string, ShareDetailsDialog> Open = new();

    /// <summary>Okno szczegółów (adresy, hasło, odcisk certyfikatu, dziennik) - jedno na udostępnienie.</summary>
    public static void ShowDetails(SharedFolder share)
    {
        if (Open.TryGetValue(share.Id, out var w))
        {
            w.Activate();
            return;
        }
        w = new ShareDetailsDialog(share) { Owner = Application.Current.MainWindow?.IsVisible == true ? Application.Current.MainWindow : null };
        Open[share.Id] = w;
        w.Closed += (_, _) => Open.Remove(share.Id);
        w.Show();
    }
}
