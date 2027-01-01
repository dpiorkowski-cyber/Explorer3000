using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Explorer3000.Linux.Services.Portal;
using Explorer3000.Linux.Services.X11;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>⚙ → Ustawienia programu → „Okna otwierania i zapisu…”: backend portalu (część 1) i pasek folderów X11 (część 2).</summary>
public sealed class FileDialogsWindow : DialogWindow
{
    readonly MainWindow _main;
    readonly CheckBox _portal = new() { Content = L.T("Używaj Explorer3000 jako okna otwierania i zapisu plików") };
    readonly Notice _state = new(4);
    readonly Button _restart, _details;
    readonly CheckBox _bar = new() { Content = L.T("Pasek folderów przy oknach otwierania i zapisu (X11)") };
    bool _busy;

    public FileDialogsWindow(MainWindow main) : base(L.T("Okna otwierania i zapisu"), 680)
    {
        _main = main;
        Body.Children.Add(Look.Text(L.T("Okno Explorer3000 zamiast systemowego"), 15, bold: true));
        Body.Children.Add(Look.Text(
            L.T("Gdy program prosi o wybór pliku (np. „Prześlij plik” w przeglądarce), pokaże się okno Explorer3000 z folderami otwartymi w panelach, przypiętymi i ulubionymi. Działa w programach korzystających z portalu XDG: Chrome i Chromium, programy Flatpak, GTK4 i nowsze Qt. Firefox: about:config → widget.use-xdg-desktop-portal.file-picker = 1."), 13, muted: true));
        Body.Children.Add(_portal);
        Body.Children.Add(_state);
        _restart = Look.Button(L.T("Odśwież usługę okien wyboru plików"), async () => await Restart(this, _main),
            L.T("Inne programy zauważą zmianę dopiero po odświeżeniu tej usługi albo po ponownym zalogowaniu. Polecenie: ") + PortalSetup.RestartCommand);
        _details = Look.Button(L.T("Szczegóły techniczne…"), () => _ = Dialogs.Info(this, L.T("Okna otwierania i zapisu"), string.Join("\n\n", PortalSetup.Describe(PortalSetup.Status()))),
            L.T("Pliki i usługi, od których zależy to ustawienie"));
        Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _restart, _details } });

        Body.Children.Add(new Border { Height = 1, Background = Look.Stroke, Margin = new Thickness(0, 6) });
        Body.Children.Add(Look.Text(L.T("Pasek folderów"), 15, bold: true));
        Body.Children.Add(Look.Text(
            L.T("Programy, które rysują własne okno „Otwórz / Zapisz”, dostają obok mały pasek z folderami Explorer3000. W oknach GTK klik przełącza folder (Explorer3000 wpisuje ścieżkę za Ciebie), w pozostałych kopiuje ścieżkę do schowka. Klawisze idą tylko po kliknięciu w pasek i tylko do tego okna."), 13, muted: true));
        Body.Children.Add(_bar);
        if (!Xlib.IsX11Session)
        {
            Pieces.Enable(_bar, false, L.T("Działa tylko w sesji X11"));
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
        Pieces.Enable(_portal, s.XdpInstalled || s.Enabled, L.T("Najpierw zainstaluj xdg-desktop-portal"));
        Pieces.Enable(_restart, s.XdpInstalled, L.T("Najpierw zainstaluj xdg-desktop-portal"));

        if (!s.XdpInstalled)
            Pieces.MissingPackage(_state, this, L.T("Inne programy pytają o pliki przez program xdg-desktop-portal, a nie ma go w systemie."), SystemPackages.XdgPortal, Refresh);
        else if (!s.Enabled) _state.Info(L.T("Wyłączone: programy pokazują swoje albo systemowe okno wyboru pliku."));
        else if (s.NeedsSystemPortalFile)
            _state.Warn(L.T("Brakuje jeszcze jednego pliku w folderze systemowym, bez niego programy dalej pokazują okno systemowe. System zapyta o hasło administratora."),
                (L.T("Zainstaluj plik"), () => _ = InstallFileAsync()));
        else if (!s.Ready) _state.Warn(L.T("Coś w ustawieniach systemu nie pozwala na okno Explorer3000, więc programy pokazują systemowe. Wyłącz tę opcję i włącz ją ponownie, a jeśli to nie pomoże, zajrzyj do szczegółów."));
        else if (s.SafeMode) _state.Warn(L.T("Okno Explorer3000 dwa razy się zamknęło z błędem, więc przez dobę programy dostają systemowe. Potem wróci samo."));
        else _state.Ok(L.T("Działa: gdy program poprosi o plik, pokaże się okno Explorer3000."));
    }

    async Task InstallFileAsync()
    {
        var (ok, msg) = await PortalSetup.InstallSystemPortalFileAsync();
        Refresh();
        if (ok) await OfferRestart(this, _main);
        else _state.Error(L.T("Nie udało się zainstalować pliku: ") + msg, (L.T("Spróbuj ponownie"), () => _ = InstallFileAsync()));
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
                        L.T("Żeby okno Explorer3000 działało, w folderze systemowym potrzebny jest jeszcze jeden mały plik (/usr/share/xdg-desktop-portal/portals).\n\nZainstalować go teraz? System zapyta o hasło administratora."),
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
