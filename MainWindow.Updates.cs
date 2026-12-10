using System.Windows;
using System.Windows.Controls;
using Explorer3000.Services;

namespace Explorer3000;

/// <summary>Aktualizacje z GitHub Releases: sprawdzanie przy starcie, ręczne sprawdzenie i instalacja.</summary>
public partial class MainWindow
{
    bool _updateBusy;

    /// <summary>Automatyczne sprawdzenie po starcie: najwyżej raz na dobę, bez komunikatów o błędach.</summary>
    async void CheckForUpdatesOnStartup()
    {
        if (!Cfg.CheckUpdatesOnStartup) return;
        if (Cfg.LastUpdateCheck is DateTime last && DateTime.UtcNow - last < TimeSpan.FromHours(24)) return;

        await Task.Delay(TimeSpan.FromSeconds(5)); // nie przeszkadzaj przy starcie (np. "Polecane programy")
        await CheckForUpdatesAsync(manual: false);
    }

    async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        if (manual) SetStatus("Sprawdzanie aktualizacji…");
        try
        {
            var info = await UpdateService.CheckAsync();
            Cfg.LastUpdateCheck = DateTime.UtcNow;
            ScheduleSave();

            if (info == null)
            {
                if (manual)
                {
                    SetStatus("Gotowe");
                    ShowToast($"Masz najnowszą wersję ({UpdateService.CurrentVersion.ToString(3)}).", null, null);
                }
                return;
            }

            var ver = info.Version.ToString(3);
            if (!manual && Cfg.SkippedUpdateVersion == ver) return;
            if (manual) SetStatus("Gotowe");
            ShowUpdatePrompt(info, manual);
        }
        catch (Exception ex)
        {
            if (manual)
            {
                SetStatus("Gotowe");
                ShowToast("Nie udało się sprawdzić aktualizacji: " + ex.Message, "Otwórz Releases", () => UpdateService.OpenReleasePage());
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
        var text = $"Dostępna jest nowa wersja Explorer3000: {ver} (masz {UpdateService.CurrentVersion.ToString(3)}).";
        var buttons = new List<(string, Action)>();

        if (UpdateService.IsInstalled && info.InstallerUrl != null)
            buttons.Add(("Zainstaluj", () => InstallUpdate(info)));
        else
            buttons.Add(("Pobierz", () => UpdateService.OpenReleasePage(info.PageUrl)));

        buttons.Add(("Co nowego", () =>
        {
            UpdateService.OpenReleasePage(info.PageUrl);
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
            var installer = await UpdateService.DownloadAsync(info, progress);

            SetStatus($"Instalowanie wersji {ver}…");
            UpdateService.RunInstaller(installer);

            // Instalator podmienia pliki programu - zamykamy się (konfiguracja zapisze się w Closing).
            App.IsExiting = true;
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            SetStatus("Gotowe");
            ShowToast("Aktualizacja nie powiodła się: " + ex.Message, "Otwórz Releases", () => UpdateService.OpenReleasePage(info.PageUrl));
        }
        finally
        {
            _updateBusy = false;
        }
    }

    MenuItem BuildUpdatesMenu()
    {
        var root = new MenuItem { Header = "Aktualizacje" };
        root.Items.Add(new MenuItem { Header = $"Wersja {UpdateService.CurrentVersion.ToString(3)}" + (UpdateService.IsInstalled ? "" : " (przenośna)"), IsEnabled = false });

        var check = new MenuItem { Header = "Sprawdź teraz…", IsEnabled = !_updateBusy };
        check.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);
        root.Items.Add(check);

        var auto = new MenuItem { Header = "Sprawdzaj przy uruchomieniu", IsCheckable = true, IsChecked = Cfg.CheckUpdatesOnStartup };
        auto.Click += (_, _) =>
        {
            Cfg.CheckUpdatesOnStartup = auto.IsChecked;
            ScheduleSave();
        };
        root.Items.Add(auto);

        var page = new MenuItem { Header = "Strona wydań na GitHubie" };
        page.Click += (_, _) => UpdateService.OpenReleasePage();
        root.Items.Add(page);
        return root;
    }
}
