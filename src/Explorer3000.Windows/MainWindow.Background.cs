using System.IO;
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
        UpdateFileDialogBar();
        StartShellWindowRegistration(); // „Pokaż w folderze” z przeglądarki zaznacza plik u nas
        SharedNewsNotifications.Start(() => // nowe wspólne ustawienia z drugiego komputera
        {
            BringToFront();
            Dialogs.SharedSettingsDialog.OpenAndSync(this);
        });
    }

    FileDialogBar? _fileDialogBar;

    /// <summary>Pasek z folderami przy systemowych oknach otwierania i zapisu (włączany w ustawieniach).</summary>
    void UpdateFileDialogBar()
    {
        if (Cfg.FileDialogBar && _fileDialogBar == null)
        {
            try { _fileDialogBar = new FileDialogBar(FileDialogFolders); }
            catch { _fileDialogBar = null; }
        }
        else if (!Cfg.FileDialogBar && _fileDialogBar != null)
        {
            _fileDialogBar.Dispose();
            _fileDialogBar = null;
        }
    }

    /// <summary>
    /// Kolumny panelu: sekcje paska bocznego (Ten komputer, użytkownik, Chmura, Sieć, WSL i kontenery), przypięte
    /// i na końcu foldery otwarte teraz w panelach (bieżący obszar z aktywnym panelem pierwszym, potem inne obszary).
    /// </summary>
    IReadOnlyList<FolderGroup> FileDialogFolders()
    {
        var groups = _sidebar.PlaceGroups().Select(g => new FolderGroup(g.Title, g.Items)).ToList();
        var pinned = Cfg.Pinned.Where(p => FolderProbe.Exists(p.Path)).Select(p => (p.Name ?? PathUtil.DisplayName(p.Path), p.Path)).ToList();
        if (pinned.Count > 0) groups.Add(new FolderGroup(L.T("Przypięte"), pinned));

        var open = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(Controls.FilePane p)
        {
            var path = p.State.CurrentPath;
            if (p.IsThisPc || string.IsNullOrEmpty(path) || !seen.Add(path.TrimEnd('\\')) || !FolderProbe.Exists(path)) return;
            open.Add((PathUtil.DisplayName(path), path));
        }
        var view = CurrentView;
        if (view?.Active is { } active) Add(active);
        foreach (var p in view?.Panes ?? Enumerable.Empty<Controls.FilePane>()) Add(p);
        foreach (var p in EveryPane) Add(p);
        if (open.Count > 0) groups.Add(new FolderGroup(L.T("Otwarte w Explorer3000"), open, Accent: true));
        return groups;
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
            _tray?.ShowBalloon(L.T("Explorer3000 działa w tle. Win+E albo kliknięcie ikony otwiera okno, a „Zakończ” w jej menu zamyka program."));
        }
        return true;
    }

    bool _closeAnyway, _asking;

    /// <summary>Zamknięcie w trakcie operacji na plikach: najpierw pytanie, potem przerwanie i chwila na posprzątanie.</summary>
    bool AskBeforeInterrupting()
    {
        if (_closeAnyway || !App.Ops.IsBusy) return false;
        if (App.SessionEnded)
        {
            App.Ops.FinishLater(wait: true); // na pytanie nie ma czasu, resztę zaproponujemy po włączeniu
            return false;
        }
        if (!_asking) _ = Dispatcher.InvokeAsync(AskThenCloseAsync);
        return true;
    }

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
                int choice = Dialogs.ChoiceDialog.Ask(this, title, text + "\n\n" + L.T("Zamknąć mimo to?"),
                    L.T("Dokończ później"), L.T("Przerwij i zamknij"), L.T("Nie zamykaj"));
                later = choice == 0;
                close = choice is 0 or 1;
            }
            else
            {
                close = MessageBox.Show(this,
                    L.T("Kopiowanie, przenoszenie, usuwanie, pakowanie albo synchronizacja jeszcze trwa. Zamknięcie programu przerwie je w połowie.\n\nZamknąć mimo to?"),
                    title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            }
            if (!close)
            {
                App.IsExiting = false;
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

    void ExitApplication()
    {
        App.IsExiting = true;
        Close();
    }

    void StopBackgroundServices()
    {
        _winE?.Dispose();
        _winE = null;
        _fileDialogBar?.Dispose();
        _fileDialogBar = null;
        _tray?.Dispose();
        _tray = null;
        StopShellWindowRegistration();
        SharedNewsNotifications.Stop();
        App.Ops.SaveUndoHistory();
    }

    /// <summary>Praca w tle z autostartem. Wspólne dla „Ustawienia programu” i okna powitalnego; błąd pokazuje i zostawia stary stan.</summary>
    bool SetRunInBackground(bool enable)
    {
        try
        {
            Autostart.Set(enable);
            Cfg.RunInBackground = enable;
            ScheduleSave();
            ApplyBackgroundMode();
            SetStatus(enable
                ? L.T("Explorer3000 będzie działał w tle i startował z Windows")
                : L.T("Praca w tle wyłączona"));
            return true;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zmienić ustawienia:\n{ex.Message}"));
            return false;
        }
    }

    void SetFileDialogBar(bool enable)
    {
        Cfg.FileDialogBar = enable;
        ScheduleSave();
        UpdateFileDialogBar();
    }
}
