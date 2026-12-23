using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Aktualizacje z GitHub Releases: sprawdzanie przy starcie, ręczne sprawdzenie, instalacja od razu albo przy
/// zamknięciu programu, „Co nowego” po pierwszym uruchomieniu nowszej wersji.
/// </summary>
public sealed partial class MainWindow
{
    bool _updateBusy;

    /// <summary>Pobrana aktualizacja do zainstalowania przy zamknięciu programu („Przy zamknięciu”).</summary>
    (UpdateInfo Info, string File)? _pendingUpdate;

    /// <summary>
    /// Po starcie: „Co nowego”, gdy program jest nowszy niż przy poprzednim uruchomieniu (notatki z GitHuba w języku
    /// programu). Bez sieci - przy następnym uruchomieniu. Z wyłączonym sprawdzaniem aktualizacji program nie łączy
    /// się z GitHubem sam; notatki są wtedy w ⚙ → Aktualizacje → „Co nowego w tej wersji”.
    /// </summary>
    async void ShowWhatsNewOnStartup()
    {
        var label = Updates.CurrentLabel;
        if (Cfg.LastRunVersion == label) return;
        if (!Cfg.CheckUpdatesOnStartup || !WhatsNew.ShouldShow(Cfg, Updates.CurrentVersion, Updates.CurrentExperimental))
        {
            Cfg.LastRunVersion = label;
            ScheduleSave();
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(2)); // najpierw okno programu
        if (await WhatsNew.FetchAsync(label, L.IsEnglish, Cfg) is not { } notes) return;
        Cfg.LastRunVersion = label;
        ScheduleSave();
        ShowWhatsNew(label, notes);
    }

    static void ShowWhatsNew(string label, string notes) =>
        new ReportWindow(L.T($"Co nowego w Explorer3000 {label}"), notes, guide: true).Show();

    async Task ShowWhatsNewManualAsync()
    {
        var label = Updates.CurrentLabel;
        SetStatus(L.T("Pobieranie informacji o wersji…"));
        var notes = await WhatsNew.FetchAsync(label, L.IsEnglish, Cfg);
        SetStatus(L.T("Gotowe"));
        if (notes != null) ShowWhatsNew(label, notes);
        else ShowToast(L.T($"Nie udało się pobrać opisu wersji {label}."), L.T("Otwórz Releases"), () => Desktop.OpenUrl(UpdateAccess.ReleasesPage(Cfg)));
    }

    /// <summary>„Przy zamknięciu”: pobranie teraz (z kontrolą SHA-256), instalacja dopiero przy zamknięciu programu.</summary>
    async void PrepareInstallOnClose(UpdateInfo info)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        try
        {
            var progress = new Progress<double>(p => SetStatus(L.T($"Pobieranie aktualizacji {info.Label}… {p:P0}")));
            var file = await Updates.DownloadAsync(info, progress);
            _pendingUpdate = (info, file);
            SetStatus(L.T("Gotowe"));
            ShowToast(Cfg.RunInBackground
                    ? L.T($"Wersja {info.Label} zainstaluje się, gdy zakończysz program („Zakończ” w menu ikony w zasobniku).")
                    : L.T($"Wersja {info.Label} zainstaluje się po zamknięciu programu."),
                L.T("Zainstaluj teraz"), () => InstallUpdate(info));
        }
        catch (Exception ex)
        {
            SetStatus(L.T("Gotowe"));
            ShowToast(L.T($"Nie udało się pobrać aktualizacji: {ex.Message}"), L.T("Otwórz Releases"), () => Desktop.OpenUrl(info.PageUrl));
        }
        finally
        {
            _updateBusy = false;
        }
    }

    /// <summary>
    /// Zamknięcie z aktualizacją czekającą na instalację: okno znika, instalacja (okno hasła pkexec, jeśli potrzebne),
    /// potem właściwe zamknięcie - bez uruchamiania nowej wersji, bo użytkownik zamykał program. Przy wylogowaniu
    /// i wyłączaniu komputera nie instalujemy (okno hasła nie zdążyłoby się pokazać) - aktualizacja zostaje na później.
    /// </summary>
    bool TryInstallOnClose(WindowClosingEventArgs e)
    {
        if (_pendingUpdate is not { } pending || e.CloseReason == WindowCloseReason.OSShutdown) return false;
        _pendingUpdate = null;
        SaveWindowPlacement();
        Hide();
        _ = InstallOnCloseAsync(pending.Info, pending.File);
        return true;
    }

    async Task InstallOnCloseAsync(UpdateInfo info, string file)
    {
        string? error;
        try
        {
            error = await LinuxUpdates.InstallAsync(info, file);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        if (error == null)
        {
            try { File.Delete(file); } catch { }
            await Task.Run(() => DesktopNotify.Send("Explorer3000", L.T($"Zainstalowano wersję {info.Label}. Nowa wersja uruchomi się przy następnym otwarciu programu.")));
        }
        else
        {
            await Task.Run(() => DesktopNotify.Send("Explorer3000", L.T($"Aktualizacja do wersji {info.Label} nie powiodła się: {error}")));
        }
        _exiting = true;
        Close();
    }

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
        if (manual) SetStatus(L.T("Sprawdzanie aktualizacji…"));
        try
        {
            var info = await LinuxUpdates.CheckAsync(Cfg);
            Cfg.LastUpdateCheck = DateTime.UtcNow;
            ScheduleSave();

            if (info == null)
            {
                if (manual)
                {
                    SetStatus(L.T("Gotowe"));
                    if (Updates.NeedsAccess(Cfg))
                        ShowToast(L.T($"Nie ma nowszego wydania oficjalnego (masz {Updates.CurrentLabel}). Wersje testowe wymagają dostępu do ich repozytorium."),
                            L.T("Ustaw dostęp…"), SetUpdateAccess);
                    else ShowToast(L.T($"Masz najnowszą wersję ({Updates.CurrentLabel})."), null, null);
                }
                return;
            }

            if (!Updates.ShouldNotify(Cfg, info, manual)) return;
            if (manual) SetStatus(L.T("Gotowe"));
            ShowUpdatePrompt(info, manual);
        }
        catch (UpdateAccessException ex)
        {
            // Także przy starcie (raz na dobę): po wygaśnięciu tokenu wersje testowe po cichu przestałyby przychodzić.
            Cfg.LastUpdateCheck = DateTime.UtcNow;
            ScheduleSave();
            if (manual) SetStatus(L.T("Gotowe"));
            ShowToast(ex.Message, L.T("Ustaw dostęp…"), SetUpdateAccess);
        }
        catch (Exception ex)
        {
            if (manual)
            {
                SetStatus(L.T("Gotowe"));
                ShowToast(L.T($"Nie udało się sprawdzić aktualizacji: {ex.Message}"), L.T("Otwórz Releases"), () => Desktop.OpenUrl(UpdateAccess.ReleasesPage(Cfg)));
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
        if (!LinuxUpdates.CanInstall(info) && LinuxUpdates.ManualHint(info) is { } hint) text += " " + hint;
        var buttons = new List<(string, Action)>();

        if (LinuxUpdates.CanInstall(info))
        {
            buttons.Add((info.IsDowngrade ? L.T("Wróć") : L.T("Zainstaluj"), () => InstallUpdate(info)));
            if (!info.IsDowngrade && _pendingUpdate?.Info.Label != info.Label)
                buttons.Add((L.T("Przy zamknięciu"), () => PrepareInstallOnClose(info)));
        }
        else
            buttons.Add((L.T("Pobierz"), () => Desktop.OpenUrl(info.PageUrl)));

        buttons.Add((L.T("Co nowego"), () =>
        {
            if (info.IsPrivate && !string.IsNullOrWhiteSpace(info.Notes)) ShowWhatsNew(ver, WhatsNew.PickLanguage(info.Notes, L.IsEnglish));
            else Desktop.OpenUrl(info.PageUrl);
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
            if (info.IsDowngrade && !await ConfirmDowngradeAsync(info)) return;
            var progress = new Progress<double>(p => SetStatus(L.T($"Pobieranie aktualizacji {ver}… {p:P0}")));
            // Pobrana już „Przy zamknięciu” - bez ponownego pobierania.
            var file = _pendingUpdate is { } pending && pending.Info.Label == ver && File.Exists(pending.File)
                ? pending.File
                : await Updates.DownloadAsync(info, progress);
            _pendingUpdate = null;

            SetStatus(LinuxUpdates.AsksPassword ? L.T($"Instalowanie wersji {ver}… (podaj hasło w oknie systemowym)") : L.T($"Instalowanie wersji {ver}…"));
            var error = await LinuxUpdates.InstallAsync(info, file, new Progress<string>(SetStatus));
            if (error != null)
            {
                SetStatus(L.T("Gotowe"));
                ShowToast(L.T($"Aktualizacja nie powiodła się: {error}"), L.T("Otwórz Releases"), () => Desktop.OpenUrl(info.PageUrl));
                return;
            }
            try { File.Delete(file); } catch { }

            // Pakiet podmienił pliki programu - uruchamiamy nową wersję po zamknięciu tej (konfiguracja zapisze się w Closing).
            // Przy trwającej kopii albo synchronizacji bez ponownego uruchamiania - zamknięcie ucięłoby ją w połowie.
            if (App.Ops.IsBusy || !TryStartReplacement(LinuxUpdates.InstalledProgram))
            {
                SetStatus(L.T($"Zainstalowano wersję {ver}"));
                ShowToast(L.T($"Zainstalowano wersję {ver}. Uruchom program ponownie, aby jej używać."), null, null);
                return;
            }
            if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
            else
                Close();
        }
        catch (Exception ex)
        {
            SetStatus(L.T("Gotowe"));
            ShowToast(L.T($"Aktualizacja nie powiodła się: {ex.Message}"), L.T("Otwórz Releases"), () => Desktop.OpenUrl(info.PageUrl));
        }
        finally
        {
            _updateBusy = false;
        }
    }

    /// <summary>Powrót na starsze wydanie pełne: ostrzeżenie i kopia folderu konfiguracji. False = przerwij.</summary>
    async Task<bool> ConfirmDowngradeAsync(UpdateInfo info)
    {
        var title = L.T("Powrót na oficjalne wydanie");
        if (!await Dialogs.Confirm(this, title,
                L.T($"Wersja {info.Label} jest starsza niż ta, której używasz ({Updates.CurrentLabel}).\n\nNie zna funkcji dodanych w wersji testowej: przy zapisie ustawień pominie to, czego nie zna (np. grupy synchronizacji), a hostów nie pokaże (baza hostów zostaje w pliku).\n\nPrzed instalacją program skopiuje cały folder konfiguracji obok obecnego - po powrocie na wersję testową albo nowszą możesz go przywrócić.\n\nKontynuować?"), L.T("Kontynuuj"), L.T("Anuluj")))
            return false;
        try
        {
            ConfigService.Save(Cfg);
            var copy = Updates.BackupConfigBeforeDowngrade(ConfigService.Dir, info.Label, DateTime.Now);
            await Dialogs.Info(this, title, L.T($"Kopia konfiguracji:\n{copy}"));
            return true;
        }
        catch (Exception ex)
        {
            return await Dialogs.Confirm(this, title, L.T($"Nie udało się skopiować konfiguracji:\n{ex.Message}\n\nInstalować mimo to?"), L.T("Instaluj"), L.T("Anuluj"));
        }
    }

    /// <summary>Okno z repozytorium i tokenem wersji testowych. True = dostęp sprawdzony i zapisany.</summary>
    async Task<bool> AskUpdateAccessAsync()
    {
        var w = new UpdateAccessWindow(Cfg);
        await w.ShowOverAsync(this);
        if (w.Changed) ScheduleSave();
        return w.Saved;
    }

    /// <summary>Zmiana dostępu z menu albo z komunikatu; po zapisie od razu sprawdza wersje testowe.</summary>
    async void SetUpdateAccess()
    {
        if (await AskUpdateAccessAsync() && Updates.UseExperimental(Cfg)) await CheckForUpdatesAsync(manual: true);
    }

    MenuItem BuildUpdatesMenu()
    {
        var root = new MenuItem { Header = L.T("Aktualizacje") };
        root.Items.Add(new MenuItem { Header = L.T($"Wersja {Updates.CurrentLabel} ({LinuxUpdates.InstallKind})"), IsEnabled = false });

        var check = new MenuItem { Header = L.T("Sprawdź teraz…"), IsEnabled = !_updateBusy };
        check.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);
        root.Items.Add(check);

        var whatsNew = new MenuItem { Header = L.T("Co nowego w tej wersji…") };
        whatsNew.Click += async (_, _) => await ShowWhatsNewManualAsync();
        root.Items.Add(whatsNew);

        if (_pendingUpdate is { } pending)
        {
            var now = new MenuItem { Header = L.T($"Zainstaluj teraz {pending.Info.Label}"), IsEnabled = !_updateBusy };
            ToolTip.SetTip(now, L.T("Aktualizacja jest pobrana i czeka na zamknięcie programu"));
            now.Click += (_, _) => InstallUpdate(pending.Info);
            root.Items.Add(now);
        }

        var auto = new MenuItem { Header = L.T("Sprawdzaj przy uruchomieniu"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = Cfg.CheckUpdatesOnStartup };
        auto.Click += (_, _) =>
        {
            Cfg.CheckUpdatesOnStartup = !Cfg.CheckUpdatesOnStartup;
            ScheduleSave();
        };
        root.Items.Add(auto);

        root.Items.Add(new Separator());
        if (!Updates.UseExperimental(Cfg))
        {
            var exp = new MenuItem { Header = L.T("Pobierz wersję testową…"), IsEnabled = !_updateBusy };
            ToolTip.SetTip(exp, L.T("Wydania „experimental”: nowe funkcje przed wydaniem pełnym"));
            exp.Click += async (_, _) =>
            {
                if (!await Dialogs.Confirm(this, L.T("Wersja testowa"),
                        L.T("Wersje testowe (experimental) mają nowe funkcje przed wydaniem pełnym i mogą zawierać błędy.\n\nPo włączeniu program sprawdza też wydania testowe. Wrócić możesz w tym samym menu („Wróć na oficjalne wydanie”) - przed powrotem program zrobi kopię konfiguracji.\n\nWłączyć wersje testowe i sprawdzić teraz?"), L.T("Włącz"), L.T("Anuluj"))) return;
                if (UpdateAccess.ConfiguredRepo(Cfg) == null && !await AskUpdateAccessAsync()) return;
                Cfg.ExperimentalUpdates = true;
                Cfg.SkippedUpdateVersion = null;
                ScheduleSave();
                await CheckForUpdatesAsync(manual: true);
            };
            root.Items.Add(exp);
        }
        else
        {
            var back = new MenuItem { Header = L.T("Wróć na oficjalne wydanie…"), IsEnabled = !_updateBusy };
            ToolTip.SetTip(back, L.T("Wyłącza wersje testowe; w wersji testowej proponuje instalację wydania pełnego"));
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

        if (Updates.UseExperimental(Cfg) || UpdateAccess.ConfiguredRepo(Cfg) != null)
        {
            var access = new MenuItem { Header = L.T("Dostęp do wersji testowych…"), IsEnabled = !_updateBusy };
            access.Click += (_, _) => SetUpdateAccess();
            root.Items.Add(access);
        }

        var page = new MenuItem { Header = L.T("Strona wydań na GitHubie") };
        page.Click += (_, _) => Desktop.OpenUrl(UpdateAccess.ReleasesPage(Cfg));
        root.Items.Add(page);
        return root;
    }
}
