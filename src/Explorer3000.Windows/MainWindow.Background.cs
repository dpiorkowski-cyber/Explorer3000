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
        var pinned = Cfg.Pinned.Where(p => Directory.Exists(p.Path)).Select(p => (p.Name ?? PathUtil.DisplayName(p.Path), p.Path)).ToList();
        if (pinned.Count > 0) groups.Add(new FolderGroup(L.T("Przypięte"), pinned));

        var open = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(Controls.FilePane p)
        {
            var path = p.State.CurrentPath;
            if (p.IsThisPc || string.IsNullOrEmpty(path) || !seen.Add(path.TrimEnd('\\')) || !Directory.Exists(path)) return;
            open.Add((PathUtil.DisplayName(path), path));
        }
        var view = CurrentView;
        if (view?.Active is { } active) Add(active);
        foreach (var p in view?.Panes ?? Enumerable.Empty<Controls.FilePane>()) Add(p);
        foreach (var p in EveryPane) Add(p);
        if (open.Count > 0) groups.Add(new FolderGroup(L.T("Otwarte w Explorer3000"), open, Accent: true));
        return groups;
    }

    MenuItem BuildFileDialogBarMenuItem()
    {
        var item = new MenuItem
        {
            Header = L.T("Pasek folderów przy oknach otwierania i zapisu"),
            IsCheckable = true,
            IsChecked = Cfg.FileDialogBar,
            ToolTip = L.T("Gdy inny program (np. „Prześlij plik” w przeglądarce) otworzy okno wyboru pliku, obok pojawia się pasek z folderami otwartymi w Explorer3000 i przypiętymi. Działa, gdy Explorer3000 jest uruchomiony (także w tle)."),
        };
        item.Click += (_, _) => SetFileDialogBar(item.IsChecked);
        return item;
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
    }

    MenuItem BuildBackgroundMenuItem()
    {
        var item = new MenuItem
        {
            Header = L.T("Działaj w tle (start z Windows, Win+E)"),
            IsCheckable = true,
            IsChecked = Cfg.RunInBackground,
            ToolTip = L.T("Zamknięcie okna chowa je do ikony przy zegarze. Explorer3000 startuje z Windows, więc Win+E i foldery otwierają się od razu."),
        };
        item.Click += (_, _) =>
        {
            SetRunInBackground(item.IsChecked);
            item.IsChecked = Cfg.RunInBackground;
        };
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
