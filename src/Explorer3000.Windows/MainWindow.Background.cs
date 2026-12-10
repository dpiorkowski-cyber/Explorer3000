using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Explorer3000.Services;

namespace Explorer3000;

/// <summary>Praca w tle (ikona przy zegarze, start z Windows) i przechwytywanie Win+E.</summary>
public partial class MainWindow
{
    TrayIcon? _tray;
    WinEHook? _winE;
    bool _hiddenHintShown;

    /// <summary>Wywoływane raz po utworzeniu okna (także gdy startuje ukryte z --w-tle).</summary>
    public void StartBackgroundServices()
    {
        ApplyBackgroundMode();
        UpdateWinEHook();
    }

    void ApplyBackgroundMode()
    {
        if (Cfg.RunInBackground && _tray == null)
            _tray = new TrayIcon(() => OpenExternal(""), ExitApplication);
        else if (!Cfg.RunInBackground && _tray != null)
        {
            _tray.Dispose();
            _tray = null;
        }
    }

    /// <summary>Win+E przechwytujemy tylko wtedy, gdy Explorer3000 jest domyślnym eksploratorem.</summary>
    public void UpdateWinEHook()
    {
        bool want = DefaultExplorer.IsEnabled;
        if (want && _winE == null)
        {
            try { _winE = new WinEHook(() => Dispatcher.BeginInvoke(() => OpenExternal(""))); }
            catch { _winE = null; }
        }
        else if (!want && _winE != null)
        {
            _winE.Dispose();
            _winE = null;
        }
    }

    /// <summary>Zamknięcie okna w trybie pracy w tle: zapisz stan i schowaj okno.</summary>
    bool TryHideInsteadOfClose()
    {
        if (!Cfg.RunInBackground || App.IsExiting) return false;
        SaveWindowPlacement();
        _saveTimer.Stop();
        ConfigService.Save(Cfg);
        DeleteService.Instance.CommitNow();
        Hide();
        if (!_hiddenHintShown)
        {
            _hiddenHintShown = true;
            _tray?.ShowBalloon("Explorer3000 działa w tle. Win+E albo kliknięcie ikony otwiera okno, a „Zakończ” w jej menu zamyka program.");
        }
        return true;
    }

    void ExitApplication()
    {
        App.IsExiting = true;
        Close();
    }

    void StopBackgroundServices()
    {
        _winE?.Dispose();
        _winE = null;
        _tray?.Dispose();
        _tray = null;
    }

    MenuItem BuildBackgroundMenuItem()
    {
        var item = new MenuItem
        {
            Header = "Działaj w tle (start z Windows, Win+E)",
            IsCheckable = true,
            IsChecked = Cfg.RunInBackground,
            ToolTip = "Zamknięcie okna chowa je do ikony przy zegarze. Explorer3000 startuje z Windows, więc Win+E i foldery otwierają się od razu.",
        };
        item.Click += (_, _) =>
        {
            try
            {
                Autostart.Set(item.IsChecked);
                Cfg.RunInBackground = item.IsChecked;
                ScheduleSave();
                ApplyBackgroundMode();
                SetStatus(item.IsChecked
                    ? "Explorer3000 będzie działał w tle i startował z Windows"
                    : "Praca w tle wyłączona");
            }
            catch (Exception ex)
            {
                item.IsChecked = Cfg.RunInBackground;
                App.Ops.Warn("Nie udało się zmienić ustawienia:\n" + ex.Message);
            }
        };
        return item;
    }
}
