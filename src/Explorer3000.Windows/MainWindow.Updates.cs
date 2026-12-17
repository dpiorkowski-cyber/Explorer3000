using System.Windows;
using System.Windows.Controls;
using Explorer3000.Services;

namespace Explorer3000;

/// <summary>Aktualizacje z GitHub Releases: sprawdzanie przy starcie, ręczne sprawdzenie, instalacja i kanał testowy.</summary>
public partial class MainWindow
{
    bool _updateBusy;

    /// <summary>Automatyczne sprawdzenie po starcie: najwyżej raz na dobę, bez komunikatów o błędach.</summary>
    async void CheckForUpdatesOnStartup()
    {
        if (!Updates.ShouldCheckOnStartup(Cfg, DateTime.UtcNow)) return;

        await Task.Delay(TimeSpan.FromSeconds(5)); // nie przeszkadzaj przy starcie (np. "Polecane programy")
        await CheckForUpdatesAsync(manual: false);
    }

    async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        if (manual) SetStatus(L.T("Sprawdzanie aktualizacji…"));
        try
        {
            var info = await UpdateService.CheckAsync(Updates.UseExperimental(Cfg));
            Cfg.LastUpdateCheck = DateTime.UtcNow;
            ScheduleSave();

            if (info == null)
            {
                if (manual)
                {
                    SetStatus(L.T("Gotowe"));
                    ShowToast(L.T($"Masz najnowszą wersję ({Updates.CurrentLabel})."), null, null);
                }
                return;
            }

            if (!Updates.ShouldNotify(Cfg, info, manual)) return;
            if (manual) SetStatus(L.T("Gotowe"));
            ShowUpdatePrompt(info, manual);
        }
        catch (Exception ex)
        {
            if (manual)
            {
                SetStatus(L.T("Gotowe"));
                ShowToast(L.T($"Nie udało się sprawdzić aktualizacji: {ex.Message}"), L.T("Otwórz Releases"), () => UpdateService.OpenReleasePage());
            }
        }
        finally
        {
            _updateBusy = false;
        }
    }

    void ShowUpdatePrompt(UpdateInfo info, bool manual)
    {
        var ver = info.Label;
        var text = info.IsDowngrade
            ? L.T($"Powrót na oficjalne wydanie {ver} (masz wersję testową {Updates.CurrentLabel}). Przed instalacją program zrobi kopię konfiguracji.")
            : info.Experimental != null
                ? L.T($"Dostępna jest wersja testowa Explorer3000: {ver} (masz {Updates.CurrentLabel}).")
                : L.T($"Dostępna jest nowa wersja Explorer3000: {ver} (masz {Updates.CurrentLabel}).");
        var buttons = new List<(string, Action)>();

        if (UpdateService.IsInstalled && info.InstallerUrl != null)
            buttons.Add((info.IsDowngrade ? L.T("Wróć") : L.T("Zainstaluj"), () => InstallUpdate(info)));
        else
            buttons.Add((L.T("Pobierz"), () => UpdateService.OpenReleasePage(info.PageUrl)));

        buttons.Add((L.T("Co nowego"), () =>
        {
            UpdateService.OpenReleasePage(info.PageUrl);
            ShowUpdatePrompt(info, manual);
        }));

        if (!manual)
            buttons.Add((L.T("Pomiń tę wersję"), () =>
            {
                Cfg.SkippedUpdateVersion = ver;
                ScheduleSave();
            }));

        buttons.Add((L.T("Później"), () => { }));
        ShowPrompt(text, buttons.ToArray(), emphasis: true);
    }

    async void InstallUpdate(UpdateInfo info)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        try
        {
            var ver = info.Label;
            if (info.IsDowngrade && !ConfirmDowngrade(info)) return;
            var progress = new Progress<double>(p => SetStatus(L.T($"Pobieranie {ver}… {p:P0}")));
            var installer = await UpdateService.DownloadAsync(info, progress);

            SetStatus(L.T($"Instalowanie wersji {ver}…"));
            UpdateService.RunInstaller(installer, info.IsDowngrade);

            // Instalator podmienia pliki programu - zamykamy się (konfiguracja zapisze się w Closing).
            App.IsExiting = true;
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            SetStatus(L.T("Gotowe"));
            ShowToast(L.T($"Aktualizacja nie powiodła się: {ex.Message}"), L.T("Otwórz Releases"), () => UpdateService.OpenReleasePage(info.PageUrl));
        }
        finally
        {
            _updateBusy = false;
        }
    }

    /// <summary>Powrót na starsze wydanie pełne: ostrzeżenie i kopia folderu konfiguracji. False = przerwij.</summary>
    bool ConfirmDowngrade(UpdateInfo info)
    {
        if (System.Windows.MessageBox.Show(this,
                L.T($"Wersja {info.Label} jest starsza niż ta, której używasz ({Updates.CurrentLabel}).\n\nNie zna funkcji dodanych w wersji testowej: przy zapisie ustawień pominie to, czego nie zna (np. grupy synchronizacji), a hostów nie pokaże (baza hostów zostaje w pliku).\n\nPrzed instalacją program skopiuje cały folder konfiguracji obok obecnego - po powrocie na wersję testową albo nowszą możesz go przywrócić.\n\nKontynuować?"),
                L.T("Powrót na oficjalne wydanie"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return false;
        try
        {
            ConfigService.Save(Cfg);
            var copy = Updates.BackupConfigBeforeDowngrade(ConfigService.Dir, info.Label, DateTime.Now);
            System.Windows.MessageBox.Show(this, L.T($"Kopia konfiguracji:\n{copy}"), L.T("Powrót na oficjalne wydanie"), MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            return System.Windows.MessageBox.Show(this, L.T($"Nie udało się skopiować konfiguracji:\n{ex.Message}\n\nInstalować mimo to?"),
                L.T("Powrót na oficjalne wydanie"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
    }

    MenuItem BuildUpdatesMenu()
    {
        var root = new MenuItem { Header = L.T("Aktualizacje") };
        root.Items.Add(new MenuItem { Header = UpdateService.IsInstalled ? L.T($"Wersja {Updates.CurrentLabel}") : L.T($"Wersja {Updates.CurrentLabel} (przenośna)"), IsEnabled = false });

        var check = new MenuItem { Header = L.T("Sprawdź teraz…"), IsEnabled = !_updateBusy };
        check.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);
        root.Items.Add(check);

        var auto = new MenuItem { Header = L.T("Sprawdzaj przy uruchomieniu"), IsCheckable = true, IsChecked = Cfg.CheckUpdatesOnStartup };
        auto.Click += (_, _) =>
        {
            Cfg.CheckUpdatesOnStartup = auto.IsChecked;
            ScheduleSave();
        };
        root.Items.Add(auto);

        root.Items.Add(new Separator());
        if (!Updates.UseExperimental(Cfg))
        {
            var exp = new MenuItem { Header = L.T("Pobierz wersję testową…"), IsEnabled = !_updateBusy, ToolTip = L.T("Wydania „experimental”: nowe funkcje przed wydaniem pełnym") };
            exp.Click += async (_, _) =>
            {
                if (System.Windows.MessageBox.Show(this,
                        L.T("Wersje testowe (experimental) mają nowe funkcje przed wydaniem pełnym i mogą zawierać błędy.\n\nPo włączeniu program sprawdza też wydania testowe. Wrócić możesz w tym samym menu („Wróć na oficjalne wydanie”) - przed powrotem program zrobi kopię konfiguracji.\n\nWłączyć wersje testowe i sprawdzić teraz?"),
                        L.T("Wersja testowa"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                Cfg.ExperimentalUpdates = true;
                Cfg.SkippedUpdateVersion = null;
                ScheduleSave();
                await CheckForUpdatesAsync(manual: true);
            };
            root.Items.Add(exp);
        }
        else
        {
            var back = new MenuItem { Header = L.T("Wróć na oficjalne wydanie…"), IsEnabled = !_updateBusy, ToolTip = L.T("Wyłącza wersje testowe; w wersji testowej proponuje instalację wydania pełnego") };
            back.Click += async (_, _) =>
            {
                Cfg.ExperimentalUpdates = false;
                Cfg.SkippedUpdateVersion = null;
                ScheduleSave();
                if (Updates.CurrentExperimental == null)
                {
                    ShowToast(L.T("Wersje testowe wyłączone - program sprawdza tylko wydania pełne."), null, null);
                    return;
                }
                await CheckForUpdatesAsync(manual: true);
            };
            root.Items.Add(back);
        }

        var page = new MenuItem { Header = L.T("Strona wydań na GitHubie") };
        page.Click += (_, _) => UpdateService.OpenReleasePage();
        root.Items.Add(page);
        return root;
    }
}