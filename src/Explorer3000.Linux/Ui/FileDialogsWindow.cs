using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Linux.Services.Portal;
using Explorer3000.Linux.Services.X11;

namespace Explorer3000.Linux.Ui;

/// <summary>⚙ → „Okna otwierania i zapisu…”: backend portalu (część 1) i pasek folderów X11 (część 2).</summary>
public sealed class FileDialogsWindow : DialogWindow
{
    readonly MainWindow _main;
    readonly CheckBox _portal = new() { Content = L.T("Używaj Explorer3000 jako okna otwierania i zapisu plików") };
    readonly StackPanel _status = new() { Spacing = 2 };
    readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    readonly CheckBox _bar = new() { Content = L.T("Pasek folderów przy oknach otwierania i zapisu (X11)") };
    bool _busy;

    public FileDialogsWindow(MainWindow main) : base(L.T("Okna otwierania i zapisu"), 680)
    {
        _main = main;
        Body.Children.Add(Look.Text(L.T("Okno Explorer3000 zamiast systemowego"), 15, bold: true));
        Body.Children.Add(Look.Text(
            L.T("Gdy program prosi o wybór pliku (np. „Prześlij plik” w przeglądarce), pokaże się okno Explorer3000 z folderami otwartymi w panelach, przypiętymi i ulubionymi. Działa w programach korzystających z portalu XDG: Chrome i Chromium, programy Flatpak, GTK4 i nowsze Qt. Firefox: about:config → widget.use-xdg-desktop-portal.file-picker = 1."), 13, muted: true));
        Body.Children.Add(_portal);
        _status.MinHeight = 64; // opis stanu ma od jednej do czterech linii
        _actions.MinHeight = 32;
        Body.Children.Add(_status);
        Body.Children.Add(_actions);

        Body.Children.Add(new Border { Height = 1, Background = Look.Stroke, Margin = new Thickness(0, 6) });
        Body.Children.Add(Look.Text(L.T("Pasek folderów"), 15, bold: true));
        Body.Children.Add(Look.Text(
            L.T("Programy, które rysują własne okno „Otwórz / Zapisz”, dostają obok mały pasek z folderami Explorer3000. W oknach GTK klik przełącza folder (Explorer3000 wpisuje ścieżkę za Ciebie), w pozostałych kopiuje ścieżkę do schowka. Klawisze idą tylko po kliknięciu w pasek i tylko do tego okna."), 13, muted: true));
        Body.Children.Add(_bar);
        if (!Xlib.IsX11Session)
        {
            _bar.IsEnabled = false;
            Body.Children.Add(Look.Text(L.T("Niedostępne w sesji Wayland: system nie pozwala programom obserwować ani sterować cudzymi oknami."), 12, muted: true));
        }
        _bar.IsChecked = App.Config.FolderBarEnabled;
        _bar.IsCheckedChanged += (_, _) =>
        {
            App.Config.FolderBarEnabled = _bar.IsChecked == true;
            _main.ApplyFolderBar(save: true);
        };

        AddButton(L.T("Zamknij"), () => Close(), primary: true);
        Refresh();
        _portal.IsCheckedChanged += async (_, _) =>
        {
            if (_busy) return;
            await Toggle(_portal.IsChecked == true);
        };
    }

    void Refresh()
    {
        var s = PortalSetup.Status();
        _busy = true;
        _portal.IsChecked = s.Enabled;
        _busy = false;
        _portal.IsEnabled = s.XdpInstalled;

        _status.Children.Clear();
        if (!s.XdpInstalled)
            _status.Children.Add(Look.Text(L.T("Brak xdg-desktop-portal w systemie: zainstaluj pakiet xdg-desktop-portal."), 12, muted: true));
        foreach (var line in PortalSetup.Describe(s))
        {
            var t = Look.Text(line, 12, muted: true);
            _status.Children.Add(t);
        }
        if (s.Enabled && s.NeedsSystemPortalFile)
            _status.Children.Add(Look.Text(
                s.UsesPortalsConf
                    ? L.T("Ta wersja xdg-desktop-portal czyta pliki portalu tylko z /usr/share. Pakiety .deb, .rpm i pacmana instalują je same; w wersji tar.gz użyj przycisku niżej (wymaga hasła).")
                    : L.T("Ta wersja xdg-desktop-portal (bez portals.conf, np. Mint 21) wybiera okno przez plik w /usr/share. Użyj przycisku niżej (wymaga hasła)."),
                12));

        _actions.Children.Clear();
        if (s.Enabled && s.NeedsSystemPortalFile)
            _actions.Children.Add(Look.Button(L.T("Zainstaluj plik portalu (pkexec)"), async () =>
            {
                var (ok, msg) = await PortalSetup.InstallSystemPortalFileAsync();
                if (!ok) await Dialogs.Info(this, L.T("Plik portalu"), L.T("Nie udało się zainstalować pliku:\n") + msg);
                Refresh();
                if (ok) await OfferRestart(this, _main);
            }));
        if (s.XdpInstalled)
            _actions.Children.Add(Look.Button(L.T("Odśwież usługę okien wyboru plików"),async () => await Restart(this, _main),
                L.T("Wybór okna xdg-desktop-portal robi tylko przy starcie: ") + PortalSetup.RestartCommand));
    }

    async Task Toggle(bool enable)
    {
        await SetPortalAsync(this, _main, enable, Refresh);
        Refresh();
    }

    /// <summary>
    /// Włącza / wyłącza Explorer3000 jako okno otwierania i zapisu (to okno i okno powitalne). Pyta o plik w /usr/share
    /// (pkexec) i o restart usługi portalu; błąd pokazuje w oknie zamiast go wyrzucać. <paramref name="changed"/>
    /// odświeża widok po zmianie plików, przed pytaniem o restart.
    /// </summary>
    public static async Task<bool> SetPortalAsync(Window owner, MainWindow main, bool enable, Action? changed = null)
    {
        try
        {
            List<string> done;
            if (enable)
            {
                done = PortalSetup.Enable();
                var s = PortalSetup.Status();
                if (s.NeedsSystemPortalFile &&
                    await Dialogs.Confirm(owner, L.T("Plik portalu"),
                        L.T("Ta wersja xdg-desktop-portal wymaga pliku w /usr/share/xdg-desktop-portal/portals. Zainstalować go teraz? (pkexec zapyta o hasło)"),
                        L.T("Zainstaluj"), L.T("Później")))
                {
                    var (ok, msg) = await PortalSetup.InstallSystemPortalFileAsync();
                    done.Add(ok ? L.T("Zainstalowany plik portalu w /usr/share") : L.T("Plik portalu: ") + msg);
                }
            }
            else
            {
                done = PortalSetup.Disable();
                if (File.Exists(PortalSetup.LegacyPortalFile))
                {
                    var (ok, msg) = await PortalSetup.RemoveLegacyPortalFileAsync();
                    done.Add(ok ? L.T($"Usunięty plik: {PortalSetup.LegacyPortalFile}") : L.T($"Nie usunięto {PortalSetup.LegacyPortalFile}: {msg}"));
                }
            }
            changed?.Invoke();
            if (done.Count > 0) main.SetStatus(string.Join("; ", done));
            await OfferRestart(owner, main);
            return true;
        }
        catch (Exception ex)
        {
            await Dialogs.Info(owner, L.T("Okna otwierania i zapisu"), L.T("Nie udało się zmienić ustawienia:\n") + ex.Message);
            return false;
        }
    }

    static async Task OfferRestart(Window owner, MainWindow main)
    {
        // Restartujemy usługę systemową xdg-desktop-portal, nie Explorer3000 - tekst musi to mówić wprost
        // (wcześniej „Uruchom ponownie” wyglądało na restart programu, który „nie następował”).
        if (await Dialogs.Confirm(owner, L.T("Okna otwierania i zapisu"),
                L.T("Explorer3000 nie trzeba uruchamiać ponownie.\n\nZmiana zadziała w innych programach po odświeżeniu usługi systemowej okien wyboru plików (xdg-desktop-portal) albo po ponownym zalogowaniu. Odświeżyć ją teraz?\n\nOtwarte w tej chwili okna wyboru pliku w innych programach mogą się zamknąć."), L.T("Odśwież usługę"), L.T("Później")))
            await Restart(owner, main);
    }

    static async Task Restart(Window owner, MainWindow main)
    {
        var (ok, msg) = await PortalSetup.RestartPortalAsync();
        if (ok)
        {
            main.SetStatus(L.T("Usługa okien wyboru plików odświeżona"));
            main.ShowToast(L.T("Gotowe: usługa okien wyboru plików odświeżona. Zmiana działa w innych programach od następnego okna Otwórz / Zapisz."), null, null);
        }
        else await Dialogs.Info(owner, L.T("Okna otwierania i zapisu"), L.T($"Nie udało się odświeżyć usługi:\n{msg}\n\nPolecenie: {PortalSetup.RestartCommand}"));
    }
}
