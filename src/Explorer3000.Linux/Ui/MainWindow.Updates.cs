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
            var info = await LinuxUpdates.CheckAsync();
            Cfg.LastUpdateCheck = DateTime.UtcNow;
            ScheduleSave();

            if (info == null)
            {
                if (manual)
                {
                    SetStatus("Gotowe");
                    ShowToast($"Masz najnowszą wersję ({Updates.CurrentVersion.ToString(3)}).", null, null);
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
        var ver = info.Version.ToString(3);
        var text = $"Dostępna jest nowa wersja Explorer3000: {ver} (masz {Updates.CurrentVersion.ToString(3)}).";
        if (!LinuxUpdates.CanInstall(info) && LinuxUpdates.ManualHint is { } hint) text += " " + hint;
        var buttons = new List<(string, Action)>();

        if (LinuxUpdates.CanInstall(info))
            buttons.Add(("Zainstaluj", () => InstallUpdate(info)));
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
            var ver = info.Version.ToString(3);
            var progress = new Progress<double>(p => SetStatus($"Pobieranie aktualizacji {ver}… {p:P0}"));
            var deb = await Updates.DownloadAsync(info, progress);

            SetStatus(LinuxUpdates.IsDebInstall ? $"Instalowanie wersji {ver}… (podaj hasło w oknie systemowym)" : $"Instalowanie wersji {ver}…");
            var error = await LinuxUpdates.InstallAsync(deb);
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

    MenuItem BuildUpdatesMenu()
    {
        var root = new MenuItem { Header = "Aktualizacje" };
        root.Items.Add(new MenuItem { Header = $"Wersja {Updates.CurrentVersion.ToString(3)} ({LinuxUpdates.InstallKind})", IsEnabled = false });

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

        var page = new MenuItem { Header = "Strona wydań na GitHubie" };
        page.Click += (_, _) => Desktop.OpenUrl(Updates.ReleasesUrl);
        root.Items.Add(page);
        return root;
    }
}
