using Avalonia.Controls;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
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
        SyncMountWatcher.Start(() => Cfg.SyncJobs, job => _favorites.RunJobById(job.Id)); // „Uruchom, gdy podłączę dysk celu” (także w tle)
        ApplyDriveNotifications();
        SharedNewsNotifications.Start(() => // nowe wspólne ustawienia z drugiego komputera
        {
            BringToFront();
            SharedSettingsWindow.OpenAndSync(this);
        });
    }

    void ApplyDriveNotifications()
    {
        if (Cfg.NotifyNewDrives) DriveNotifications.Start(device => _ = OpenDriveAsync(device));
        else DriveNotifications.Stop();
    }

    /// <summary>Kliknięcie w powiadomieniu o podłączonym dysku: montuje go i otwiera. Null: „Ten komputer”.</summary>
    async Task OpenDriveAsync(string? device)
    {
        BringToFront(); // najpierw okno: montowanie potrafi trwać, a pytania i błędy pokazują się nad nim
        if (device == null)
        {
            NavigateActivePane(KnownPaths.ThisPc);
            return;
        }
        if (await Task.Run(() => Drives.Find(device)) is not { } drive)
        {
            ShowToast(L.T($"Dysku {Path.GetFileName(device)} już nie ma: został odłączony. Podłącz go jeszcze raz."), null, null);
            return;
        }
        var root = drive.IsMounted ? drive.MountPoints[0] : await Drives.MountAsync(this, drive);
        if (root != null) OpenExternal(root);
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
        _tray.IsVisible = false; // układ: ikona w zasobniku systemu, poza oknem
        if (Avalonia.Application.Current is { } app)
            TrayIcon.SetIcons(app, new TrayIcons());
        _tray.Dispose();
        _tray = null;
    }

    /// <summary>Zamknięcie okna w trybie pracy w tle: zapisz stan i schowaj okno. Wylogowanie i "Zakończ" zamykają naprawdę.</summary>
    bool TryHideInsteadOfClose(WindowClosingEventArgs e)
    {
        if (!Cfg.RunInBackground || _exiting || e.CloseReason != WindowCloseReason.WindowClosing) return false;
        HideToBackground();
        return true;
    }

    void HideToBackground()
    {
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
    }

    bool _closeAnyway, _asking;

    /// <summary>Zamknięcie w trakcie operacji na plikach: najpierw pytanie, potem przerwanie i chwila na posprzątanie.</summary>
    bool AskBeforeInterrupting(WindowClosingEventArgs e)
    {
        if (_closeAnyway || !App.Ops.IsBusy) return false;
        if (e.CloseReason == WindowCloseReason.OSShutdown)
        {
            App.Ops.FinishLater(wait: true); // na pytanie nie ma czasu, resztę zaproponujemy po włączeniu
            return false;
        }
        _ = AskThenCloseAsync();
        return true;
    }

    /// <summary>Okno postępu zatrzymało zamykanie okna głównego: w tle samo schowanie, inaczej pytanie.</summary>
    public void OnCloseBlockedByProgress()
    {
        if (Cfg.RunInBackground && !_exiting) HideToBackground();
        else _ = AskThenCloseAsync();
    }

    /// <summary>Już po pytaniu: okno operacji nie zatrzymuje zamykania drugi raz.</summary>
    public bool ClosesAnyway => _closeAnyway;

    /// <summary>Otwarte pytanie o przerwanie operacji - okno postępu nie może go wtedy przykryć.</summary>
    public bool IsAskingToClose => _asking;

    async Task AskThenCloseAsync()
    {
        if (_asking) return;
        _asking = true;
        try
        {
            if (!IsVisible) Show(); // „Zakończ” z zasobnika przy schowanym oknie
            var title = L.T("Trwa operacja na plikach");
            bool later = false, close;
            if (App.Ops.CanFinishLater is var resumable and not Resumable.None)
            {
                var text = L.T("Kopiowanie albo przenoszenie jeszcze trwa. Program może je dokończyć po ponownym uruchomieniu, od miejsca, w którym przerwie.");
                if (resumable == Resumable.Some) text += "\n\n" + L.T("Pozostałe operacje (np. usuwanie, pakowanie, synchronizacja) zostaną przerwane w połowie.");
                int choice = await Dialogs.Choose(this, title, text + "\n\n" + L.T("Zamknąć mimo to?"),
                    L.T("Dokończ później"), L.T("Przerwij i zamknij"), L.T("Nie zamykaj"));
                later = choice == 0;
                close = choice is 0 or 1;
            }
            else
            {
                close = await Dialogs.Confirm(this, title,
                    L.T("Kopiowanie, przenoszenie, usuwanie, pakowanie albo synchronizacja jeszcze trwa. Zamknięcie programu przerwie je w połowie.\n\nZamknąć mimo to?"),
                    L.T("Przerwij i zamknij"), L.T("Nie zamykaj"));
            }
            if (!close)
            {
                _exiting = false;
                CancelPendingRestart();
                return;
            }
            // Przerwana kopia usuwa swój niedokończony plik - dajemy jej na to chwilę.
            if (later) App.Ops.FinishLater(wait: false);
            else App.Ops.CancelRunning();
            for (int i = 0; i < 100 && App.Ops.IsBusy; i++) await Task.Delay(100);
        }
        finally { _asking = false; }
        _closeAnyway = true;
        Close();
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
        DriveNotifications.Stop();
        SharedNewsNotifications.Stop();
        App.Ops.SaveUndoHistory();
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
            App.Ops.Warn(enable
                ? L.T($"Nie udało się włączyć startu razem z pulpitem:\n{ex.Message}")
                : L.T($"Nie udało się wyłączyć startu razem z pulpitem:\n{ex.Message}"));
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
            if (enable && Hotkey.Kde.NeedsLogin)
                App.Ops.Status(L.T("Super+E: zapisane w skrótach KDE - zacznie otwierać Explorer3000 po ponownym zalogowaniu."));
            return true;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się ustawić skrótu Super+E:\n{ex.Message}"));
            return false;
        }
    }
}
