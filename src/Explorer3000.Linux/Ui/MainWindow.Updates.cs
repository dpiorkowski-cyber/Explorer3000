using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Aktualizacje z GitHub Releases: sprawdzanie przy starcie, ręczne sprawdzenie i instalacja .deb.</summary>
public sealed partial class MainWindow
{
    bool _updateBusy;

    /// <summary>Automatyczne sprawdzenie po starcie: najwyżej raz na dobę, bez komunikatów o błędach.</summary>
    async void CheckForUpdatesOnStartup()
    {
        if (!Updates.ShouldCheckOnStartup(Cfg, DateTime.UtcNow)) return;
        await Task.Delay(TimeSpan.FromSeconds(5)); // nie przeszkadzaj przy starcie
        await CheckForUpdatesAsync(manual: false);
    }

    async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        if (manual) SetStatus("Sprawdzanie aktualizacji…");
        try
        {
            var info = await LinuxUpdates.CheckAsync(Updates.UseExperimental(Cfg));
            Cfg.LastUpdateCheck = DateTime.UtcNow;
            ScheduleSave();

            if (info == null)
            {
                if (manual)
                {
                    SetStatus("Gotowe");
                    ShowToast($"Masz najnowszą wersję ({Updates.CurrentLabel}).", null, null);
                }
                return;
            }

            if (!Updates.ShouldNotify(Cfg, info, manual)) return;
            if (manual) SetStatus("Gotowe");
            ShowUpdatePrompt(info, manual);
        }
        catch (Exception ex)
        {
            if (manual)
            {
                SetStatus("Gotowe");
                ShowToast("Nie udało się sprawdzić aktualizacji: " + ex.Message, "Otwórz Releases", () => Desktop.OpenUrl(Updates.ReleasesUrl));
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
            ? $"Powrót na oficjalne wydanie {ver} (masz wersję testową {Updates.CurrentLabel}). Przed instalacją program zrobi kopię konfiguracji."
            : info.Experimental != null
                ? $"Dostępna jest wersja testowa Explorer3000: {ver} (masz {Updates.CurrentLabel})."
                : $"Dostępna jest nowa wersja Explorer3000: {ver} (masz {Updates.CurrentLabel}).";
        if (!LinuxUpdates.CanInstall(info) && LinuxUpdates.ManualHint is { } hint) text += " " + hint;
        var buttons = new List<(string, Action)>();

        if (LinuxUpdates.CanInstall(info))
            buttons.Add((info.IsDowngrade ? "Wróć" : "Zainstaluj", () => InstallUpdate(info)));
        else
            buttons.Add(("Pobierz", () => Desktop.OpenUrl(info.PageUrl)));

        buttons.Add(("Co nowego", () =>
        {
            Desktop.OpenUrl(info.PageUrl);
            ShowUpdatePrompt(info, manual);
        }));

        if (!manual)
            buttons.Add(("Pomiń tę wersję", () =>
            {
                Cfg.SkippedUpdateVersion = ver;
                ScheduleSave();
            }));

        buttons.Add(("Później", () => { }));
        ShowPrompt(text, buttons.ToArray());
    }

    async void InstallUpdate(UpdateInfo info)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        try
        {
            var ver = info.Label;
            if (info.IsDowngrade && !await ConfirmDowngradeAsync(info)) return;
            var progress = new Progress<double>(p => SetStatus($"Pobieranie aktualizacji {ver}… {p:P0}"));
            var deb = await Updates.DownloadAsync(info, progress);

            SetStatus(LinuxUpdates.IsDebInstall ? $"Instalowanie wersji {ver}… (podaj hasło w oknie systemowym)" : $"Instalowanie wersji {ver}…");
            var error = await LinuxUpdates.InstallAsync(deb, info.IsDowngrade);
            if (error != null)
            {
                SetStatus("Gotowe");
                ShowToast("Aktualizacja nie powiodła się: " + error, "Otwórz Releases", () => Desktop.OpenUrl(info.PageUrl));
                return;
            }
            try { File.Delete(deb); } catch { }

            // Pakiet podmienił pliki programu - uruchamiamy nową wersję po zamknięciu tej (konfiguracja zapisze się w Closing).
            if (!LinuxUpdates.ScheduleRestart())
            {
                SetStatus($"Zainstalowano wersję {ver}");
                ShowToast($"Zainstalowano wersję {ver}. Uruchom program ponownie, aby jej używać.", null, null);
                return;
            }
            if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
            else
                Close();
        }
        catch (Exception ex)
        {
            SetStatus("Gotowe");
            ShowToast("Aktualizacja nie powiodła się: " + ex.Message, "Otwórz Releases", () => Desktop.OpenUrl(info.PageUrl));
        }
        finally
        {
            _updateBusy = false;
        }
    }

    /// <summary>Powrót na starsze wydanie pełne: ostrzeżenie i kopia folderu konfiguracji. False = przerwij.</summary>
    async Task<bool> ConfirmDowngradeAsync(UpdateInfo info)
    {
        const string title = "Powrót na oficjalne wydanie";
        if (!await Dialogs.Confirm(this, title,
                $"Wersja {info.Label} jest starsza niż ta, której używasz ({Updates.CurrentLabel}).\n\n" +
                "Nie zna funkcji dodanych w wersji testowej: przy zapisie ustawień pominie to, czego nie zna (np. grupy synchronizacji), " +
                "a hostów nie pokaże (baza hostów zostaje w pliku).\n\n" +
                "Przed instalacją program skopiuje cały folder konfiguracji obok obecnego - po powrocie na wersję testową albo nowszą " +
                "możesz go przywrócić.\n\nKontynuować?", "Kontynuuj", "Anuluj"))
            return false;
        try
        {
            ConfigService.Save(Cfg);
            var copy = Updates.BackupConfigBeforeDowngrade(ConfigService.Dir, info.Label, DateTime.Now);
            await Dialogs.Info(this, title, "Kopia konfiguracji:\n" + copy);
            return true;
        }
        catch (Exception ex)
        {
            return await Dialogs.Confirm(this, title, "Nie udało się skopiować konfiguracji:\n" + ex.Message + "\n\nInstalować mimo to?", "Instaluj", "Anuluj");
        }
    }

    MenuItem BuildUpdatesMenu()
    {
        var root = new MenuItem { Header = "Aktualizacje" };
        root.Items.Add(new MenuItem { Header = $"Wersja {Updates.CurrentLabel} ({LinuxUpdates.InstallKind})", IsEnabled = false });

        var check = new MenuItem { Header = "Sprawdź teraz…", IsEnabled = !_updateBusy };
        check.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);
        root.Items.Add(check);

        var auto = new MenuItem { Header = "Sprawdzaj przy uruchomieniu", ToggleType = MenuItemToggleType.CheckBox, IsChecked = Cfg.CheckUpdatesOnStartup };
        auto.Click += (_, _) =>
        {
            Cfg.CheckUpdatesOnStartup = !Cfg.CheckUpdatesOnStartup;
            ScheduleSave();
        };
        root.Items.Add(auto);

        root.Items.Add(new Separator());
        if (!Updates.UseExperimental(Cfg))
        {
            var exp = new MenuItem { Header = "Pobierz wersję testową…", IsEnabled = !_updateBusy };
            ToolTip.SetTip(exp, "Wydania „experimental”: nowe funkcje przed wydaniem pełnym");
            exp.Click += async (_, _) =>
            {
                if (!await Dialogs.Confirm(this, "Wersja testowa",
                        "Wersje testowe (experimental) mają nowe funkcje przed wydaniem pełnym i mogą zawierać błędy.\n\n" +
                        "Po włączeniu program sprawdza też wydania testowe. Wrócić możesz w tym samym menu („Wróć na oficjalne wydanie”) - " +
                        "przed powrotem program zrobi kopię konfiguracji.\n\nWłączyć wersje testowe i sprawdzić teraz?", "Włącz", "Anuluj")) return;
                Cfg.ExperimentalUpdates = true;
                Cfg.SkippedUpdateVersion = null;
                ScheduleSave();
                await CheckForUpdatesAsync(manual: true);
            };
            root.Items.Add(exp);
        }
        else
        {
            var back = new MenuItem { Header = "Wróć na oficjalne wydanie…", IsEnabled = !_updateBusy };
            ToolTip.SetTip(back, "Wyłącza wersje testowe; w wersji testowej proponuje instalację wydania pełnego");
            back.Click += async (_, _) =>
            {
                Cfg.ExperimentalUpdates = false;
                Cfg.SkippedUpdateVersion = null;
                ScheduleSave();
                if (Updates.CurrentExperimental == null)
                {
                    ShowToast("Wersje testowe wyłączone - program sprawdza tylko wydania pełne.", null, null);
                    return;
                }
                await CheckForUpdatesAsync(manual: true);
            };
            root.Items.Add(back);
        }

        var page = new MenuItem { Header = "Strona wydań na GitHubie" };
        page.Click += (_, _) => Desktop.OpenUrl(Updates.ReleasesUrl);
        root.Items.Add(page);
        return root;
    }
}
