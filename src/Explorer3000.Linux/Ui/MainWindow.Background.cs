using Avalonia.Controls;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Praca w tle (ikona w zasobniku, start z sesją pulpitu) i skrót Super+E.</summary>
public sealed partial class MainWindow
{
    TrayIcon? _tray;
    bool _exiting;
    bool _shown;
    bool _firstOpen = true;
    bool _hiddenHintShown;

    /// <summary>Wywoływane raz po utworzeniu okna (także gdy startuje ukryte z --w-tle).</summary>
    public void StartBackgroundServices()
    {
        ApplyBackgroundMode();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyFolderBar());
        StartFileManagerBus(); // „Pokaż w folderze” z przeglądarek zaznacza plik u nas
        SyncMountWatcher.Start(() => Cfg.SyncJobs); // „Uruchom, gdy podłączę dysk celu” (także w tle)
    }

    void ApplyBackgroundMode()
    {
        if (Cfg.RunInBackground && _tray == null)
            _tray = CreateTray();
        else if (!Cfg.RunInBackground && _tray != null)
            RemoveTray();
    }

    TrayIcon CreateTray()
    {
        var open = new NativeMenuItem(L.T("Otwórz Explorer3000"));
        open.Click += (_, _) => OpenExternal("");
        var exit = new NativeMenuItem(L.T("Zakończ"));
        exit.Click += (_, _) => ExitApplication();

        var tray = new TrayIcon
        {
            ToolTipText = "Explorer3000",
            Menu = new NativeMenu { Items = { open, new NativeMenuItemSeparator(), exit } },
            IsVisible = true,
        };
        if (Icon != null) tray.Icon = Icon;
        tray.Clicked += (_, _) => OpenExternal("");
        if (Avalonia.Application.Current is { } app)
            TrayIcon.SetIcons(app, new TrayIcons { tray });
        return tray;
    }

    void RemoveTray()
    {
        if (_tray == null) return;
        _tray.IsVisible = false;
        if (Avalonia.Application.Current is { } app)
            TrayIcon.SetIcons(app, new TrayIcons());
        _tray.Dispose();
        _tray = null;
    }

    /// <summary>Zamknięcie okna w trybie pracy w tle: zapisz stan i schowaj okno. Wylogowanie i "Zakończ" zamykają naprawdę.</summary>
    bool TryHideInsteadOfClose(WindowClosingEventArgs e)
    {
        if (!Cfg.RunInBackground || _exiting || e.CloseReason != WindowCloseReason.WindowClosing) return false;
        SaveWindowPlacement();
        _saveTimer.Stop();
        ConfigService.Save(Cfg);
        HideToast();
        Hide();
        if (!_hiddenHintShown)
        {
            _hiddenHintShown = true;
            Notify(Hotkey.IsEnabled
                ? L.T("Explorer3000 działa w tle. Super+E albo kliknięcie ikony w zasobniku otwiera okno, a „Zakończ” w jej menu zamyka program.")
                : L.T("Explorer3000 działa w tle. Kliknięcie ikony w zasobniku otwiera okno, a „Zakończ” w jej menu zamyka program."));
        }
        return true;
    }

    /// <summary>Powiadomienie pulpitu (w tle - czeka na notify-send / gdbus, nie na wątku okna).</summary>
    static void Notify(string text) => _ = Task.Run(() => DesktopNotify.Send("Explorer3000", text));

    void ExitApplication()
    {
        _exiting = true;
        Close();
    }

    void StopBackgroundServices()
    {
        RemoveTray();
        StopFileManagerBus();
        SyncMountWatcher.Stop();
    }

    /// <summary>Praca w tle z autostartem. Wspólne dla menu i okna powitalnego; błąd pokazuje i zostawia stary stan.</summary>
    bool SetRunInBackground(bool enable)
    {
        try
        {
            Autostart.Set(enable);
            Cfg.RunInBackground = enable;
            ScheduleSave();
            ApplyBackgroundMode();
            SetStatus(enable
                ? L.T("Explorer3000 będzie działał w tle i startował razem z pulpitem")
                : L.T("Praca w tle wyłączona"));
            return true;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zmienić ustawienia:\n{ex.Message}"));
            return false;
        }
    }

    /// <summary>Włącza / wyłącza Super+E. Błąd nie blokuje reszty ustawienia (np. domyślnego menedżera).</summary>
    bool TrySetHotkey(bool enable)
    {
        if (!Hotkey.IsSupported) return false;
        try
        {
            if (enable) Hotkey.Enable(Cfg);
            else Hotkey.Disable(Cfg);
            ScheduleSave();
            if (Hotkey.Kde.Active)
                App.Ops.Status(enable
                    ? L.T("Super+E: zapisane w skrótach KDE - zacznie otwierać Explorer3000 po ponownym zalogowaniu.")
                    : L.T("Super+E: oddane Dolphinowi - po ponownym zalogowaniu."));
            return true;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się ustawić skrótu Super+E:\n{ex.Message}"));
            return false;
        }
    }
}
