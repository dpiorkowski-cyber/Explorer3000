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
        var open = new NativeMenuItem("Otwórz Explorer3000");
        open.Click += (_, _) => OpenExternal("");
        var exit = new NativeMenuItem("Zakończ");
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
                ? "Explorer3000 działa w tle. Super+E albo kliknięcie ikony w zasobniku otwiera okno, a „Zakończ” w jej menu zamyka program."
                : "Explorer3000 działa w tle. Kliknięcie ikony w zasobniku otwiera okno, a „Zakończ” w jej menu zamyka program.");
        }
        return true;
    }

    /// <summary>Powiadomienie pulpitu (notify-send); bez niego nic się nie dzieje.</summary>
    static void Notify(string text)
    {
        if (Desktop.Which("notify-send") == null) return;
        var icon = File.Exists("/usr/share/icons/hicolor/512x512/apps/explorer3000.png")
            ? "explorer3000"
            : Path.Combine(AppContext.BaseDirectory, "explorer3000.png");
        Desktop.Run("notify-send", new[] { "-a", "Explorer3000", "-i", icon, "Explorer3000", text });
    }

    void ExitApplication()
    {
        _exiting = true;
        Close();
    }

    void StopBackgroundServices() => RemoveTray();

    MenuItem BuildBackgroundMenuItem()
    {
        var item = new MenuItem
        {
            Header = "Działaj w tle (start z systemem, ikona w zasobniku)",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = Cfg.RunInBackground,
        };
        ToolTip.SetTip(item, "Zamknięcie okna chowa je do ikony w zasobniku. Explorer3000 startuje razem z pulpitem, więc foldery i Super+E otwierają się od razu.\n" +
                             "W GNOME ikona wymaga rozszerzenia AppIndicator.");
        item.Click += (_, _) => SetRunInBackground(!Cfg.RunInBackground);
        return item;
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
                ? "Explorer3000 będzie działał w tle i startował razem z pulpitem"
                : "Praca w tle wyłączona");
            return true;
        }
        catch (Exception ex)
        {
            App.Ops.Warn("Nie udało się zmienić ustawienia:\n" + ex.Message);
            return false;
        }
    }

    MenuItem BuildHotkeyMenuItem()
    {
        bool supported = Hotkey.IsSupported;
        var item = new MenuItem
        {
            Header = "Super+E otwiera Explorer3000",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = supported && Hotkey.IsEnabled,
            IsEnabled = supported,
        };
        ToolTip.SetTip(item, supported
            ? "Skrót w ustawieniach pulpitu. Super+E przestaje otwierać folder domowy w poprzednim menedżerze; po wyłączeniu wraca."
            : "Skrót umiemy ustawić tylko w Cinnamonie i GNOME.");
        item.Click += (_, _) =>
        {
            bool enable = !Hotkey.IsEnabled;
            if (TrySetHotkey(enable))
                SetStatus(enable ? "Super+E otwiera teraz Explorer3000" : "Super+E wróciło do poprzedniej akcji");
        };
        return item;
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
            return true;
        }
        catch (Exception ex)
        {
            App.Ops.Warn("Nie udało się ustawić skrótu Super+E:\n" + ex.Message);
            return false;
        }
    }
}
