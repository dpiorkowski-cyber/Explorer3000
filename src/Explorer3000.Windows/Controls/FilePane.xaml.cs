using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace Explorer3000.Controls;

public partial class FilePane : UserControl
{
    /// <summary>Wywoływane po zakończeniu przeciągania, żeby schować etykiety we wszystkich panelach.</summary>
    public static event Action? AnyDragFinished;

    public PaneState State { get; }

    public event Action<FilePane>? Activated;
    public event Action? StateChanged;
    public event Action<FilePane>? InfoChanged;

    readonly Stack<string> _back = new();
    readonly Stack<string> _forward = new();
    readonly DispatcherTimer _refreshTimer;
    /// <summary>Źródło listy: zawartość folderu albo wyniki wyszukiwania.</summary>
    List<FileItem> _items = new();
    /// <summary>Zawartość bieżącego folderu (zachowana na czas wyszukiwania).</summary>
    List<FileItem> _folderItems = new();
    /// <summary>To, co faktycznie widać (po filtrze i sortowaniu).</summary>
    List<FileItem> _shown = new();
    HashSet<FileItem> _shownSet = new();
    bool _resultsMode;
    string _filter = "";
    CancellationTokenSource? _analysisCts;
    CancellationTokenSource? _deepCts;
    CancellationTokenSource? _searchCts;
    readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(NameSearchDelayMs) };
    readonly DispatcherTimer _resortTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
    CancellationTokenSource? _loadCts;
    FileSystemWatcher? _watcher;
    bool _isActive;

    // przeciąganie
    Point _dragStart;
    bool _dragCandidate;
    object? _pendingSelectOnly;
    object? _pendingDeselect;

    public FilePane(PaneState state)
    {
        InitializeComponent();
        State = state;

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _refreshTimer.Tick += (_, _) =>
        {
            _refreshTimer.Stop();
            if (_inlineItem != null)
            {
                // Trwa wpisywanie nazwy: odświeżenie przebudowałoby listę pod polem edycji - poczekaj.
                _refreshTimer.Start();
                return;
            }
            if (!IsShown)
            {
                _dirty = true;
                return;
            }
            _ = LoadAsync();
        };

        Files.Sorting += Files_Sorting;
        var headerTemplate = (DataTemplate)FindResource("SortHeaderTemplate"); // App.xaml
        foreach (var col in Files.Columns) col.HeaderTemplate = headerTemplate;
        Files.SelectionChanged += (_, _) => InfoChanged?.Invoke(this);
        Files.PreviewKeyDown += Files_PreviewKeyDown;
        InitInlineRename();
        // Na obramowaniu wokół listy (tunel przechodzi przez nie do listy): odstęp zachowuje się jak puste miejsce.
        FilesHost.PreviewMouseLeftButtonDown += Files_PreviewMouseLeftButtonDown;
        FilesHost.PreviewMouseLeftButtonUp += Files_PreviewMouseLeftButtonUp;
        FilesHost.PreviewMouseMove += Files_PreviewMouseMove;
        Files.LostMouseCapture += (_, _) =>
        {
            if (_marquee && Mouse.Captured != Files) EndMarquee();
        };
        FilesHost.PreviewMouseRightButtonDown += Files_PreviewMouseRightButtonDown;
        FilesHost.PreviewMouseRightButtonUp += Files_PreviewMouseRightButtonUp;

        PreviewMouseDown += (_, e) =>
        {
            Activate();
            if (e.ChangedButton is MouseButton.XButton1 or MouseButton.XButton2)
            {
                if (e.ChangedButton == MouseButton.XButton1) GoBack(); else GoForward();
                e.Handled = true;
            }
        };
        IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is true) Activate();
        };

        DragEnter += Pane_DragOver;
        DragOver += Pane_DragOver;
        DragLeave += (_, _) => HideDragLabel();
        Drop += Pane_Drop;
        AnyDragFinished += HideDragLabel;

        SizeChanged += (_, _) => UpdateColumns();
        // Wąski panel (np. 3x3 z otwartymi ulubionymi): skracaj i chowaj przyciski, żeby pole ścieżki nie spadło do zera.
        HeaderBar.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) Dispatcher.InvokeAsync(FitHeader, DispatcherPriority.Loaded);
        };

        Files.PreviewTextInput += Files_PreviewTextInput;
        InitThumbs();
        SizeChangedElsewhere += OnThumbSizeChangedElsewhere;
        Unloaded += (_, _) => SizeChangedElsewhere -= OnThumbSizeChangedElsewhere;
        Loaded += (_, _) =>
        {
            SizeChangedElsewhere -= OnThumbSizeChangedElsewhere;
            SizeChangedElsewhere += OnThumbSizeChangedElsewhere;
        };
        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) UpdateViewButton();
        };
        Files.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
        {
            if (!NeedsAnalysis) return;
            _scrollTimer.Stop();
            _scrollTimer.Start();
        }));
        _scrollTimer.Tick += (_, _) =>
        {
            _scrollTimer.Stop();
            RequestVisibleAnalysis();
        };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            RunSearch();
        };
        _resortTimer.Tick += (_, _) =>
        {
            _resortTimer.Stop();
            ResortKeepingView();
        };
        AnalysisWorker.Instance.Updated += OnAnalysisUpdated;
        SearchScope.SelectedIndex = 0;

        var start = new[] { State.CurrentPath, State.HomePath, KnownPaths.Profile }
            // Ścieżki sieciowej nie sprawdzamy przy starcie (wyłączony serwer zatrzymałby okno) - panel pokaże błąd.
            .FirstOrDefault(p => KnownPaths.IsThisPc(p) || (!string.IsNullOrWhiteSpace(p) && (IsUnc(p) || RemotePath.IsRemote(p) || Directory.Exists(p) || Archives.IsInside(p))))
            ?? KnownPaths.Profile;
        NavigateTo(start, addHistory: false);
    }

    // =====================================================================
    // Stan i aktywność panelu
    // =====================================================================

    public bool IsActivePane
    {
        get => _isActive;
        set
        {
            _isActive = value;
            Frame.SetResourceReference(Border.BorderBrushProperty,
                value ? "E3AccentBrush" : "ControlStrokeColorDefaultBrush");
        }
    }

    void Activate()
    {
        if (!_isActive) Activated?.Invoke(this);
    }

    public void FocusList()
    {
        if (_thumbMode) Thumbs.Focus();
        else Files.Focus();
    }

    public bool IsThisPc => KnownPaths.IsThisPc(State.CurrentPath);

    /// <summary>Panel pokazuje folder na serwerze (sftp://…): bez obserwatora, analizy, rozmiarów folderów i menu powłoki.</summary>
    public bool IsRemote => RemotePath.IsRemote(State.CurrentPath);

    /// <summary>Panel pokazuje wnętrze archiwum (tylko do odczytu).</summary>
    public bool IsArchive => !IsRemote && !IsThisPc && Archives.IsInside(State.CurrentPath);
    /// <summary>Panel na serwerze albo w archiwum: plików nie ma na dysku (bez analizy, podglądu, skrótów powłoki).</summary>
    public bool IsVirtual => IsRemote || IsArchive;

    void Post(Action action) => Dispatcher.InvokeAsync(action);

    /// <summary>Zmiana dysków (podłączony/odłączony pendrive) - odśwież widok "Ten komputer".</summary>
    public void RefreshIfThisPc()
    {
        if (IsThisPc) Refresh();
    }

    /// <summary>
    /// Folder serwera nie zgłasza zmian: odświeżenie w tle (co 30 s, po powrocie do okna, po synchronizacji).
    /// Tylko przy otwartej sesji (bez pytania o hasło), przez ten sam licznik co obserwator folderu lokalnego,
    /// więc czeka na koniec wpisywania nazwy, zachowuje zaznaczenie i nie przebudowuje listy bez zmian.
    /// </summary>
    public void RefreshIfRemote()
    {
        if (IsShown && !_resultsMode && RemoteAutoRefresh.CanRefresh(State.CurrentPath)) ScheduleRefresh();
    }

    /// <summary>Dla okienka podglądu: jedyny zaznaczony element (albo null) i liczba zaznaczonych.</summary>
    public FileItem? SingleSelected => Files.SelectedItems.Count == 1 ? Files.SelectedItem as FileItem : null;
    public int SelectedCount => Files.SelectedItems.Count;

    public IReadOnlyList<string> SelectedPaths =>
        Files.SelectedItems.Cast<FileItem>().Select(i => i.FullPath).ToList();

    public string InfoText
    {
        get
        {
            var text = Fmt.Count(_shown.Count);
            if (_resultsMode) text = L.T($"Wyniki: {text}");
            else if (_filter.Length > 0) text = L.T($"{text} (z {_folderItems.Count})");
            int sel = Files.SelectedItems.Count;
            if (sel > 0)
            {
                long size = Files.SelectedItems.Cast<FileItem>().Sum(i => i.Size ?? 0);
                text = size > 0 ? L.T($"{text} · zaznaczono {sel} ({Fmt.Size(size)})") : L.T($"{text} · zaznaczono {sel}");
            }
            return RemotePath.LoginInfo(State.CurrentPath) is { } login ? $"{login} · {text}" : text;
        }
    }

    public void Shutdown()
    {
        AnyDragFinished -= HideDragLabel;
        AnalysisWorker.Instance.Updated -= OnAnalysisUpdated;
        _analysisCts?.Cancel();
        _deepCts?.Cancel();
        _searchCts?.Cancel();
        _scrollTimer.Stop();
        _searchTimer.Stop();
        _resortTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;
        _loadCts?.Cancel();
        _refreshTimer.Stop();
    }

    public void Refresh()
    {
        if (!IsShown)
        {
            _dirty = true;
            return;
        }
        _ = LoadAsync();
    }

    /// <summary>F5 / przycisk odśwież: także rozmiary folderów liczone od nowa.</summary>
    void HardRefresh()
    {
        _awaitingConnect = false; // F5 łączy, także z pytaniem o hasło
        if (App.Config.ShowFolderSizes && !IsThisPc)
        {
            FolderSizes.Invalidate(State.CurrentPath);
            foreach (var i in _folderItems) i.FolderSize = null;
        }
        Refresh();
        StartFolderSizes();
    }

    CancellationTokenSource? _sizesCts;

    /// <summary>Widok → Rozmiary folderów: liczy w tle rozmiary folderów bieżącej listy (po kolei, przerywane przy zmianie folderu).</summary>
    public void StartFolderSizes()
    {
        _sizesCts?.Cancel();
        _sizesCts = null;
        if (!App.Config.ShowFolderSizes)
        {
            foreach (var i in _folderItems) { i.FolderSize = null; i.SizePending = false; }
            if (State.SortBy == "Size") ResortKeepingView();
            return;
        }
        if (!IsShown || IsThisPc || IsRemote || IsArchive || _resultsMode || Network.IsServerRoot(State.CurrentPath)) return;
        var items = _folderItems;
        if (!items.Any(FolderSizes.Measurable)) return;
        var cts = new CancellationTokenSource();
        _sizesCts = cts;
        _ = Task.Run(async () =>
        {
            await FolderSizes.FillAsync(items, a => Dispatcher.InvokeAsync(a), cts.Token);
            if (cts.IsCancellationRequested) return;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!cts.IsCancellationRequested && State.SortBy == "Size" && ReferenceEquals(items, _folderItems)) ResortKeepingView();
            });
        });
    }

    // =====================================================================
    // Nawigacja
    // =====================================================================

    public bool NavigateTo(string path, bool addHistory = true, string? selectName = null)
    {
        string full;
        var trimmed = path.Trim().Trim('"');
        // Wpisana w pasek adresu nazwa widoku: polska (i18n: bez tłumaczenia) albo w bieżącym języku.
        if (KnownPaths.IsThisPc(trimmed) || trimmed.Equals("Ten komputer", StringComparison.CurrentCultureIgnoreCase)
            || trimmed.Equals(L.T("Ten komputer"), StringComparison.CurrentCultureIgnoreCase))
        {
            full = KnownPaths.ThisPc;
        }
        else if (RemotePath.IsRemote(trimmed))
        {
            // Serwer: sprawdzi LoadAsync (w tle, z pytaniem o hasło albo klucz hosta).
            if (RemotePath.Canonical(trimmed) is not { } canonical) return false;
            full = canonical;
        }
        else
        {
            try
            {
                full = PathUtil.Normalize(Environment.ExpandEnvironmentVariables(trimmed));
            }
            catch
            {
                return false;
            }
            // Sieć: bez sprawdzania na wątku okna (niedostępny serwer odpowiada po kilkunastu sekundach).
            // LoadAsync sprawdzi w tle, poprosi o zalogowanie albo pokaże błąd w panelu.
            if (!IsUnc(full) && !Directory.Exists(full) && !Archives.IsInside(full))
            {
                // Dysk zablokowany BitLockerem: systemowe okno odblokowania, a po odblokowaniu lista dysków
                // odświeży się sama (MainWindow pilnuje gotowości dysków).
                if (DriveList.IsLocked(full))
                {
                    App.Ops.Status(DriveList.Unlock(full) ? L.T($"Odblokuj dysk {full.TrimEnd('\\')} w oknie BitLockera") : L.T($"Dysk {full.TrimEnd('\\')} jest zablokowany"));
                    return true;
                }
                return false;
            }
        }

        if (addHistory && !string.IsNullOrEmpty(State.CurrentPath) && !PathUtil.SamePath(State.CurrentPath, full))
        {
            _back.Push(State.CurrentPath);
            _forward.Clear();
        }

        CloseSearch(reload: false);
        _deepCts?.Cancel();
        _loginTried = null; // każde wejście może raz zapytać o login
        State.CurrentPath = full;
        (State.SortBy, State.SortDescending) = SortPrefs.For(App.Config, full);
        PathBox.Text = DisplayPath;
        ApplyViewMode();
        if (IsThisPc || IsUnc(full) || IsRemote || IsArchive)
        {
            // Sieć (i wnętrze archiwum): obserwator powstaje dopiero po udanym wczytaniu (jego konstruktor sprawdza folder).
            _watcher?.Dispose();
            _watcher = null;
        }
        else
        {
            SetupWatcher(full);
        }
        UpdateColumns();
        _ = LoadAsync(navigation: true, selectName: selectName);
        StateChanged?.Invoke();
        return true;
    }

    public void GoBack() => Step(_back, _forward);

    public void GoForward() => Step(_forward, _back);

    // Wstecz / Dalej: bieżący folder trafia na drugi stos dopiero, gdy przejście się udało (usunięte foldery pomijane).
    void Step(Stack<string> from, Stack<string> to)
    {
        var current = State.CurrentPath;
        while (from.Count > 0)
            if (NavigateTo(from.Pop(), addHistory: false))
            {
                if (!string.IsNullOrEmpty(current)) to.Push(current);
                return;
            }
    }

    string DisplayPath => IsThisPc ? L.T("Ten komputer") : State.CurrentPath;

    /// <summary>Ścieżka sieciowa <c>\\serwer\…</c> (także <c>\\wsl.localhost\…</c>), bez <c>\\?\</c>.</summary>
    static bool IsUnc(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal);

    public void GoUp()
    {
        if (IsThisPc) return;
        if (IsRemote)
        {
            if (RemotePath.Parent(State.CurrentPath) is { } up)
                NavigateTo(up, selectName: RemotePath.Name(State.CurrentPath));
            return;
        }
        // \\serwer\udział → \\serwer (lista udziałów), \\serwer → Ten komputer.
        if (Network.IsServerRoot(State.CurrentPath))
        {
            NavigateTo(KnownPaths.ThisPc, selectName: State.CurrentPath);
            return;
        }
        if (Network.ShareRoot(State.CurrentPath) is { } share && PathUtil.SamePath(share, State.CurrentPath) && Network.ServerOf(share) is { } server)
        {
            NavigateTo(server, selectName: Path.GetFileName(share));
            return;
        }
        var parent = Directory.GetParent(State.CurrentPath)?.FullName;
        if (parent != null)
            NavigateTo(parent, selectName: Path.GetFileName(State.CurrentPath));
        else
            NavigateTo(KnownPaths.ThisPc, selectName: State.CurrentPath); // z C:\ w górę = Ten komputer
    }

    public void GoHome()
    {
        if (!NavigateTo(State.HomePath))
            App.Ops.Warn(L.T($"Folder domowy panelu nie istnieje:\n{State.HomePath}"));
    }

    void Back_Click(object sender, RoutedEventArgs e) => GoBack();
    void Forward_Click(object sender, RoutedEventArgs e) => GoForward();
    void Up_Click(object sender, RoutedEventArgs e) => GoUp();
    void Home_Click(object sender, RoutedEventArgs e) => GoHome();
    void Refresh_Click(object sender, RoutedEventArgs e) => HardRefresh();

    void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            // smb://serwer/udział (adres z Linuksa) → \\serwer\udział; file:// → ścieżka; ftps://host:port bez
            // użytkownika → zapisany host (np. adres skopiowany z udostępnienia na innym komputerze).
            // Serwer plików bez zapisanego hosta: okno nowego hosta z polami z adresu, po zapisie - ten adres.
            if (TypedAddress.UnsavedServer(PathBox.Text, Remote.Connections?.Invoke() ?? Array.Empty<RemoteConnection>()) is { } found)
            {
                e.Handled = true;
                _ = SaveServerAndOpenAsync(found, PathBox.Text);
                return;
            }
            string? unknown = null;
            var text = TypedAddress.SmbToUnc(PathBox.Text) ?? TypedAddress.Resolve(PathBox.Text, out unknown);
            if (unknown != null)
            {
                App.Ops.Warn(unknown);
                e.Handled = true;
                return;
            }
            if (NavigateTo(text)) Files.Focus();
            else App.Ops.Warn(L.T($"Folder nie istnieje:\n{PathBox.Text}"));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            PathBox.Text = DisplayPath;
            Files.Focus();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Adres serwera bez zapisanego hosta: okno hosta z wypełnionymi polami, po zapisie otwiera wpisany adres
    /// (a gdy w oknie zmieniono użytkownika albo port - folder startowy zapisanego połączenia).
    /// </summary>
    async Task SaveServerAndOpenAsync(HostEntry found, string typed)
    {
        var saved = await HostActions.SaveFoundAsync(Window.GetWindow(this), found);
        PathBox.Text = DisplayPath;
        if (saved == null) return;
        var path = TypedAddress.Resolve(typed, out var unknown);
        if (unknown == null && Remote.ConnectionFor(path) != null)
        {
            NavigateTo(path);
            return;
        }
        if (HostEdit.FileMethods(saved).Select(x => x.Connection).LastOrDefault() is not { } c) return;
        try
        {
            NavigateTo(await Remote.StartUriAsync(c));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie można połączyć z {c.Host}.\n{ex.Message}"));
        }
    }

    /// <summary>
    /// Bieżący folder to udział SMB (<c>\\serwer\udział\…</c>) bez hosta w „Hosty”: host do zapisania; inaczej null.
    /// </summary>
    HostEntry? UnsavedShare()
    {
        var path = State.CurrentPath;
        if (!IsUnc(path)) return null;
        if (Network.IsServerRoot(path))
        {
            // Sam serwer (lista udziałów): sposób bez udziału otwiera tę listę. Zapisany, gdy host pod tym
            // adresem ma jakikolwiek sposób SMB.
            if (HostEdit.FromAddress(path.TrimEnd('\\')) is not { } server) return null;
            return App.Hosts.IsLocked || !App.Hosts.Database.Hosts.Any(x =>
                string.Equals(x.Address.Trim(), server.Address, StringComparison.OrdinalIgnoreCase)
                && x.Methods.Any(y => y.Kind == HostMethodKind.Smb)) ? server : null;
        }
        if (HostEdit.FromAddress(path) is not { } h || h.Methods.FirstOrDefault() is not { Share: { } share } m) return null;
        m.Share = share.Split('/')[0]; // sam udział, bez podfolderu, w którym akurat jest panel
        // Zablokowana baza: nie wiadomo, czy jest zapisany - pozycja zostaje, zapis najpierw poprosi o hasło główne.
        return App.Hosts.IsLocked || HostEdit.FindSmb(App.Hosts.Database, h.Address, m.Share) == null ? h : null;
    }

    /// <summary>Banery zamknięte krzyżykiem (klucz: udział albo serwer FTP) - do ponownego uruchomienia programu.</summary>
    static readonly HashSet<string> SaveHostDismissed = new(StringComparer.OrdinalIgnoreCase);

    string? _barKey;
    Action? _barAction;

    /// <summary>
    /// Baner nad listą (jeden naraz): FTP bez szyfrowania, choć serwer umie FTPS → „Przełącz na FTPS”;
    /// udział SMB, którego nie ma w „Hosty” → „Zapisz połączenie w Hostach…”. Zamknięty krzyżykiem nie wraca.
    /// </summary>
    void UpdateSaveHostBar()
    {
        var path = State.CurrentPath;
        (string Key, string Text, string Button, SymbolRegular Icon, Action Act)? bar = null;
        if (RemotePath.IsRemote(path) && Remote.ConnectionFor(path) is { } c && RemoteProbe.OffersTls(c))
            bar = ($"ftp:{c.Host}:{c.Port}",
                L.T($"Połączenie z {c.Host} idzie zwykłym FTP - hasło i pliki są przesyłane jawnym tekstem. Ten serwer obsługuje szyfrowanie (FTPS)."),
                L.T("Przełącz na FTPS"), SymbolRegular.ShieldError24,
                () => NavigateTo(RemoteProbe.Apply(c, RemoteProbe.FtpsSuggestion, State.CurrentPath)));
        else if (IsUnc(path) && (Network.ShareRoot(path) ?? Network.ServerOf(path)) is { } root && UnsavedShare() is { } unsaved)
            bar = App.Hosts.IsLocked || HostEdit.SaveTarget(App.Hosts.Database, unsaved) is not { } host
                ? (root, L.T($"{root} nie jest zapisany w Hostach - po zapisie otworzysz go jednym kliknięciem z paska bocznego."),
                    L.T("Zapisz połączenie w Hostach…"), SymbolRegular.Server24, SaveShareToHosts)
                : (root, L.T($"{root} nie jest zapisany w hoście {host.DisplayName} - po dodaniu otworzysz go jednym kliknięciem z paska bocznego."),
                    L.T($"Dodaj do hosta {host.DisplayName}…"), SymbolRegular.Server24, SaveShareToHosts);
        if (bar is not { } b || SaveHostDismissed.Contains(b.Key))
        {
            SaveHostBar.Visibility = Visibility.Collapsed;
            _barKey = null;
            _barAction = null;
            return;
        }
        _barKey = b.Key;
        _barAction = b.Act;
        SaveHostText.Text = b.Text;
        SaveHostButton.Content = b.Button;
        SaveHostIcon.Symbol = b.Icon;
        SaveHostBar.Visibility = Visibility.Visible;
    }

    void SaveHost_Click(object sender, RoutedEventArgs e) => _barAction?.Invoke();

    /// <summary>
    /// Wąski panel (np. podzielony na trzy): przycisk banera pod tekstem, wyrównany do tekstu - inaczej tekst dostaje
    /// kilka pikseli i łamie się po jednej literze.
    /// </summary>
    void SaveHostBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 560;
        Grid.SetRow(SaveHostButton, narrow ? 1 : 0);
        Grid.SetColumn(SaveHostButton, narrow ? 1 : 2);
        Grid.SetColumnSpan(SaveHostButton, narrow ? 3 : 1); // pod tekstem także pod krzyżykiem - tekst przycisku cały
        SaveHostButton.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        SaveHostButton.Margin = narrow ? new Thickness(0, 6, 0, 0) : new Thickness(0);
    }

    void SaveHostClose_Click(object sender, RoutedEventArgs e)
    {
        if (_barKey != null) SaveHostDismissed.Add(_barKey);
        UpdateSaveHostBar();
    }

    /// <summary>Konto z hosta w „Hosty”, który ma ten udział (do okna logowania Windows); null = brak.</summary>
    static string? SavedShareUser(string path)
    {
        if (App.Hosts.IsLocked || HostEdit.FromAddress(path) is not { } found || found.Methods.FirstOrDefault()?.Share is not { } share) return null;
        if (HostEdit.FindSmb(App.Hosts.Database, found.Address, share) is not { } h) return null;
        var first = share.Split('/')[0];
        var m = h.Methods.FirstOrDefault(x => x.Kind == HostMethodKind.Smb
            && string.Equals((x.Share ?? "").Split('/')[0], first, StringComparison.OrdinalIgnoreCase));
        var user = m == null ? h.User : h.UserFor(m);
        return user.Length > 0 ? user : null;
    }

    /// <summary>Panel jest w udziale SMB, którego nie ma w „Hosty” (menu folderu: „Zapisz połączenie w Hostach…”).</summary>
    public bool CanSaveShare => UnsavedShare() != null;

    /// <summary>„Zapisz połączenie w Hostach…” dla udziału SMB (menu folderu, po zalogowaniu kontem).</summary>
    public async void SaveShareToHosts()
    {
        if (UnsavedShare() is not { } h) return;
        // Konto, którym Windows połączył się z udziałem (np. po „Połącz jako użytkownik…”), od razu w oknie.
        // Do pola sposobu (to pokazuje okno); przy zapisie nowego hosta staje się użytkownikiem hosta.
        // Na liście udziałów serwera: konto pierwszego udziału z tej listy, z którym Windows jest już połączony.
        var path = State.CurrentPath;
        var probe = Network.IsServerRoot(path)
            ? _items.Where(i => i.IsDirectory).Select(i => Path.Combine(path.TrimEnd('\\'), i.Name))
            : new[] { path };
        if (h.User.Length == 0 && h.Methods[0].User is null or ""
            && probe.Select(Network.ConnectedUser).FirstOrDefault(u => u != null) is { } user)
            h.Methods[0].User = user;
        await HostActions.SaveFoundAsync(Window.GetWindow(this), h);
        UpdateSaveHostBar();
    }

    void PathBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        PathBox.Text = DisplayPath;

    static string DrivesFull => L.T("Dyski ▾");
    const string DrivesShort = "▾";
    readonly Dictionary<FrameworkElement, double> _buttonWidths = new();

    /// <summary>
    /// Ścieżka ma własny wiersz, więc przyciski pod nią zwykle się mieszczą. W bardzo wąskim panelu: „Dyski ▾”
    /// skraca się do „▾”, potem znikają przyciski, które mają też inną drogę: odśwież (F5), dom (menu dysków)
    /// i szukaj (wystarczy zacząć pisać). Wstecz, w górę i tarcza zostają.
    /// </summary>
    void FitHeader()
    {
        double FullWidth(FrameworkElement b)
        {
            bool full = !ReferenceEquals(b, DrivesButton) || Equals(DrivesButton.Content, DrivesFull);
            if (b.IsVisible && full && b.ActualWidth > 0) _buttonWidths[b] = b.ActualWidth + b.Margin.Left + b.Margin.Right;
            return _buttonWidths.TryGetValue(b, out var w) ? w : 40;
        }
        double free = HeaderBar.ActualWidth - HeaderBar.Children.OfType<FrameworkElement>().Sum(FullWidth);

        const double drivesShortWidth = 34;
        bool shortDrives = free < 0;
        if (shortDrives) free += FullWidth(DrivesButton) - drivesShortWidth;
        DrivesButton.Content = shortDrives ? DrivesShort : DrivesFull;

        foreach (var b in new FrameworkElement[] { RefreshButton, HomeButton, SearchButton })
        {
            bool hide = free < 0;
            if (hide) free += FullWidth(b);
            b.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    void Drives_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu { PlacementTarget = DrivesButton, Placement = PlacementMode.Bottom };

        void AddPlace(string header, string path)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => NavigateTo(path);
            cm.Items.Add(mi);
        }

        AddPlace(L.T("Pulpit"), KnownPaths.Desktop);
        AddPlace(L.T("Pobrane"), KnownPaths.Downloads);
        AddPlace(L.T("Dokumenty"), KnownPaths.Documents);
        AddPlace(L.T("Folder użytkownika"), KnownPaths.Profile);
        AddPlace(L.T("Ten komputer"), KnownPaths.ThisPc);
        cm.Items.Add(new Separator());

        foreach (var d in DriveList.Get())
        {
            var free = d.Locked ? "  " + L.T("(zablokowany)") : d.Type == DriveType.Network ? "" : "  " + L.T($"({Fmt.Size(d.Free)} wolne)");
            AddPlace($"{d.Letter}  {d.Label}{free}", d.Root);
        }
        cm.IsOpen = true;
    }

    // =====================================================================
    // Wczytywanie i sortowanie
    // =====================================================================

    /// <summary>Ścieżka, dla której już pokazano okno logowania (drugi raz nie pytamy w kółko).</summary>
    string? _loginTried;

    /// <summary>
    /// Pierwsze wczytanie panelu (przywrócony stan przy starcie, nowy obszar): serwer bez zapamiętanego hasła nie
    /// wyskakuje z oknem hasła, tylko czeka na „Połącz” (<see cref="_awaitingConnect"/>; odświeżenia w tle go nie łamią).
    /// </summary>
    bool _firstLoad = true, _awaitingConnect;

    async Task LoadAsync(bool navigation = false, string? selectName = null)
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var path = State.CurrentPath;
        bool first = _firstLoad;
        _firstLoad = false;
        if (RemotePath.IsRemote(path) && (first || _awaitingConnect && !navigation)
            && Remote.ConnectionFor(path) is { } waiting && Remote.WouldAskSecret(waiting))
        {
            _awaitingConnect = true;
            ShowError(L.T($"Połączenie z {waiting.User}@{waiting.Host} wymaga hasła.\n{path}"), L.T("Połącz"), () =>
            {
                _awaitingConnect = false;
                _ = LoadAsync(navigation: true);
            });
            return;
        }
        _awaitingConnect = false;
        if (navigation) _sizesCts?.Cancel();

        var keep = navigation
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : Files.SelectedItems.Cast<FileItem>().Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selectName != null) keep.Add(selectName);
        double offset = navigation ? 0 : (Visuals.FindChild<ScrollViewer>(Files)?.VerticalOffset ?? 0);

        List<FileItem> items;
        try
        {
            items = RemotePath.IsRemote(path)
                ? await EnumerateRemote(path, cts.Token)
                : await Task.Run(() =>
                    KnownPaths.IsThisPc(path) ? EnumerateDrives(cts.Token)
                    : Archives.IsInside(path) ? Archives.ListItems(path, App.Config?.ShowHidden == true)
                    : Network.IsServerRoot(path) ? EnumerateServer(path)
                    : Enumerate(path, cts.Token), cts.Token);
        }
        catch (RemoteCancelledException)
        {
            if (!cts.IsCancellationRequested && PathUtil.SamePath(path, State.CurrentPath))
                ShowError(L.T($"Nie połączono z serwerem.\n{path}\n\nOdśwież (F5), żeby spróbować jeszcze raz."));
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (RemoteProtocolMismatchException m)
        {
            if (!cts.IsCancellationRequested && PathUtil.SamePath(path, State.CurrentPath)) ShowProtocolMismatch(m, path);
            return;
        }
        catch (ArchivePasswordException)
        {
            // Zaszyfrowana lista (7z z szyfrowanymi nagłówkami): okno hasła, potem wczytanie jeszcze raz.
            if (cts.IsCancellationRequested || !PathUtil.SamePath(path, State.CurrentPath)) return;
            if (await ArchiveUi.WithPasswordAsync(() => Task.Run(() => Archives.ListItems(path, true))))
                await LoadAsync(navigation, selectName);
            else ShowError(L.T($"Archiwum jest zaszyfrowane.\n{path}"), L.T("Podaj hasło"), () => _ = LoadAsync(navigation: true));
            return;
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested || !PathUtil.SamePath(path, State.CurrentPath)) return;
            // Serwer wpuszcza tylko gościa, a Windows blokuje gości SMB: wyjaśnienie i logowanie kontem z serwera.
            if (IsUnc(path) && Network.GuestBlocked(ex))
            {
                ShowError(L.T($"Serwer {Network.ServerOf(path) ?? path} wpuszcza tylko gości, a Windows blokuje dostęp gościa do udziałów sieciowych.\nZaloguj się kontem z tego serwera (na Linuksie: konto Samby, które ustawia się poleceniem smbpasswd albo w Explorer3000 przy udostępnieniu)."),
                    L.T("Połącz jako użytkownik…"), () => ConnectAsUser(path));
                return;
            }
            // Udział albo serwer wymaga logowania: systemowe okno poświadczeń (raz na wejście), potem jeszcze raz.
            if (IsUnc(path) && Network.NeedsLogin(ex) && !PathUtil.SamePath(_loginTried, path))
            {
                _loginTried = path;
                var owner = Window.GetWindow(this) is { } w ? new System.Windows.Interop.WindowInteropHelper(w).Handle : IntPtr.Zero;
                var err = Network.Connect(owner, path, prompt: false, SavedShareUser(path));
                if (err == null)
                {
                    await LoadAsync(navigation, selectName);
                    return;
                }
                ShowError(err.Length == 0
                    ? L.T($"Brak dostępu do {path}.\nOtwórz jeszcze raz, żeby się zalogować.")
                    : L.T($"Nie można połączyć z {path}.\n{err}"));
                return;
            }
            // Zła nazwa udziału (serwer odpowiada): lista jego udziałów i przycisk do tego, o który pewnie chodziło.
            if (IsUnc(path) && (ex.HResult & 0xFFFF) == ERROR_BAD_NET_NAME
                && Network.ServerOf(path) is { } server && Network.ShareRoot(path) is { } root)
            {
                List<string>? shares = null;
                try { shares = await Task.Run(() => Network.Shares(server)); }
                catch { }
                if (shares != null && PathUtil.SamePath(path, State.CurrentPath))
                {
                    var (message, suggestion) = TypedAddress.MissingShare(server.TrimStart('\\'), root[(server.Length + 1)..], shares);
                    if (suggestion != null)
                        ShowError(message, L.T($"Otwórz „{suggestion}”"), () => NavigateTo(server + @"\" + suggestion));
                    else
                        ShowError(message, L.T("Pokaż udziały serwera"), () => NavigateTo(server));
                    return;
                }
            }
            ShowError(ex is UnauthorizedAccessException
                ? L.T($"Brak uprawnień do tego folderu.\n{path}")
                : L.T($"Nie można otworzyć folderu.\n{ex.Message}"));
            return;
        }
        if (cts.IsCancellationRequested || !PathUtil.SamePath(path, State.CurrentPath)) return;
        if (navigation) _loginTried = null;
        UpdateSaveHostBar();
        // Sieć: obserwator zmian dopiero teraz, gdy wiadomo, że folder odpowiada.
        if (navigation && IsUnc(path) && !Network.IsServerRoot(path)) SetupWatcher(path);

        // Odświeżenie, po którym na dysku nic się nie zmieniło (częste przy pobieraniu,
        // indeksowaniu, antywirusie): nie przebudowuj listy.
        if (!navigation && selectName == null && Files.Visibility == Visibility.Visible && SameListing(_folderItems, items))
            return;

        foreach (var item in items)
        {
            if (item.IsDrive)
            {
                item.Icon = ShellPathIcons.Get(item.FullPath);
                continue;
            }
            var (icon, type) = ShellInfo.Get(item.Name, item.IsDirectory);
            item.Icon = icon;
            item.TypeName = type;
        }

        if (!RemotePath.IsRemote(path)) ApplyCachedAnalysis(items);
        if (App.Ops.HasCut)
            foreach (var item in items) item.IsCut = App.Ops.IsCut(item.FullPath);
        ErrorBox.Visibility = Visibility.Collapsed;
        Files.Visibility = Visibility.Visible;
        UpdateViewHosts();
        _folderItems = items;
        if (_resultsMode) return; // wyniki wyszukiwania zostają na ekranie
        _items = items;
        ApplySort(keep, offset, scrollToSelection: selectName != null);
        StartFolderSizes();
    }

    static List<FileItem> Enumerate(string path, CancellationToken ct)
    {
        var list = new List<FileItem>();
        bool showHidden = App.Config?.ShowHidden == true;
        var opts = new EnumerationOptions
        {
            // false: bez rekurencji dotyczy tylko samego folderu, a przy true folder bez uprawnień
            // wyglądał jak pusty (zamiast komunikatu o braku dostępu).
            IgnoreInaccessible = false,
            AttributesToSkip = showHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
        };
        foreach (var fsi in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (fsi.Name.Equals(DeleteService.StagingName, StringComparison.OrdinalIgnoreCase)) continue;
            if (showHidden && !FileItem.Visible(fsi.Attributes, fsi.Name, true)) continue;
            try
            {
                bool dir = fsi is DirectoryInfo;
                list.Add(new FileItem
                {
                    Name = fsi.Name,
                    FullPath = fsi.FullName,
                    IsDirectory = dir,
                    Modified = fsi.LastWriteTime,
                    Created = fsi.CreationTime,
                    Attributes = fsi.Attributes,
                    Size = dir ? null : ((FileInfo)fsi).Length,
                });
            }
            catch
            {
                // plik zniknął w trakcie listowania
            }
        }
        return list;
    }

    /// <summary>Folder na serwerze SFTP. Pliki z kropką na początku są ukryte, jak na Linuksie.</summary>
    static async Task<List<FileItem>> EnumerateRemote(string uri, CancellationToken ct)
    {
        var entries = await Remote.ListAsync(uri, ct);
        bool showHidden = App.Config?.ShowHidden == true;
        var list = new List<FileItem>(entries.Count);
        foreach (var e in entries)
        {
            bool hidden = e.Name.StartsWith('.');
            if (hidden && !showHidden) continue;
            var attrs = e.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal;
            if (hidden) attrs |= FileAttributes.Hidden;
            list.Add(new FileItem
            {
                Name = e.Name,
                FullPath = RemotePath.Combine(uri, e.Name),
                IsDirectory = e.IsDirectory,
                Modified = e.Modified,
                Attributes = attrs,
                Size = e.IsDirectory ? null : e.Length,
            });
        }
        return list;
    }

    /// <summary>
    /// <c>\\serwer</c>: udziały jako foldery (jak w Eksploratorze). <c>\\wsl.localhost</c> i <c>\\wsl$</c>:
    /// zarejestrowane dystrybucje WSL.
    /// </summary>
    static List<FileItem> EnumerateServer(string server)
    {
        var name = server.TrimStart('\\').TrimEnd('\\');
        IEnumerable<string> shares = name.Equals("wsl.localhost", StringComparison.OrdinalIgnoreCase) || name.Equals("wsl$", StringComparison.OrdinalIgnoreCase)
            ? Places.Wsl().Select(p => p.Name)
            : Network.Shares(server);
        return shares.Select(s => new FileItem
        {
            Name = s,
            FullPath = $@"\\{name}\{s}",
            IsDirectory = true,
            Attributes = FileAttributes.Directory,
        }).ToList();
    }

    static List<FileItem> EnumerateDrives(CancellationToken ct)
    {
        var list = new List<FileItem>();
        foreach (var d in DriveList.Get())
        {
            ct.ThrowIfCancellationRequested();
            list.Add(new FileItem
            {
                Name = d.DisplayName,
                FullPath = d.Root,
                IsDirectory = true,
                IsDrive = true,
                TypeName = d.TypeName,
                DriveUsage = d.Total > 0 ? 1.0 - (double)d.Free / d.Total : 0,
                DriveSpaceText = d.Locked ? L.T("Kliknij, aby odblokować") : L.T($"{Fmt.Size(d.Free)} wolne z {Fmt.Size(d.Total)}"),
            });
        }
        return list;
    }

    /// <summary>
    /// Widoczność kolumn: wybrane dla bieżącego widoku (zwykły / analityka). W zwykłym widoku wąski panel
    /// chowa mniej ważne kolumny. "Ten komputer" pokazuje tylko nazwę, typ i wolne miejsce.
    /// </summary>
    double _columnsWidth;
    bool _refitPending;

    void UpdateColumns()
    {
        if (Files.Columns.Count < 4) return;
        double w = ActualWidth;
        bool pc = IsThisPc;
        bool analyst = State.AnalystView;
        var visible = State.GetActiveColumns();
        bool changed = w != _columnsWidth;
        _columnsWidth = w;

        foreach (var col in Files.Columns)
        {
            var key = col.SortMemberPath;
            bool show = key switch
            {
                "Name" => true,
                "Folder" => _resultsMode,
                "Match" => _resultsMode && Scope == ContentScope,
                _ => visible.Contains(key),
            };
            if (pc)
            {
                show = key is "Name" or "Type" or "Size";
            }
            else if (!analyst && w > 0)
            {
                if (key == "Modified" && w < 430) show = false;
                if (key == "Type" && w < 560) show = false;
                if (key == "Size" && w < 300) show = false;
            }
            var visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (col.Visibility != visibility) changed = true;
            col.Visibility = visibility;
            if (key == "Name")
            {
                var wanted = (DataTemplate)Resources[pc ? "DriveNameTemplate" : "NameTemplate"];
                if (col is DataGridTemplateColumn tc && !ReferenceEquals(tc.CellTemplate, wanted)) tc.CellTemplate = wanted;
            }
            if (key == "Size")
            {
                col.Width = new DataGridLength(pc ? 175 : 82);
                col.Header = pc ? L.T("Wolne miejsce") : L.T("Rozmiar");
            }
        }

        // DataGrid przy zwężaniu ściska kolumny o stałej szerokości (Rozmiar zostaje jako "..") i potem już ich
        // nie przywraca, a ustawienie tej samej szerokości nic nie zmienia. Przestawienie przez 0 wymusza przeliczenie.
        // Po ułożeniu: w SizeChanged panelu DataGrid ma jeszcze starą szerokość i liczyłby z niej.
        if (changed && !_refitPending)
        {
            _refitPending = true;
            Dispatcher.InvokeAsync(() =>
            {
                _refitPending = false;
                foreach (var col in Files.Columns)
                {
                    if (col.Visibility != Visibility.Visible) continue;
                    var width = col.Width;
                    col.Width = new DataGridLength(0);
                    col.Width = new DataGridLength(width.Value, width.UnitType);
                }
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        AnalystButton.BorderThickness = new Thickness(analyst ? 2 : 1);
        if (analyst) AnalystButton.SetResourceReference(Control.BorderBrushProperty, "E3AccentBrush");
        else AnalystButton.ClearValue(Control.BorderBrushProperty);
    }

    void ApplySort(HashSet<string>? select = null, double offset = 0, bool scrollToSelection = false)
    {
        string key = State.SortBy;
        bool desc = State.SortDescending;

        var source = _items;
        if (!_resultsMode && _filter.Length > 0)
        {
            var match = SearchMatcher(_filter);
            source = source.Where(i => match(i.Name)).ToList();
        }
        var shown = source.ToList();
        if (IsThisPc)
            shown.Sort((a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase));
        else
            shown.Sort((a, b) => FileItem.Compare(a, b, key, desc));

        _shown = shown;
        _shownSet = shown.ToHashSet();
        Files.ItemsSource = null;
        Files.ItemsSource = _shown;
        if (_thumbMode) Thumbs.ItemsSource = _shown;

        foreach (var col in Files.Columns)
            col.SortDirection = !IsThisPc && col.SortMemberPath == key
                ? (desc ? ListSortDirection.Descending : ListSortDirection.Ascending)
                : null;

        FileItem? first = null;
        if (select is { Count: > 0 })
        {
            var toSelect = _shown.Where(i => select.Contains(i.Name) || select.Contains(i.FullPath)).ToList();
            first = toSelect.FirstOrDefault();
            if (toSelect.Count > 0) Files.SelectItems(toSelect); // jedno zdarzenie zamiast jednego na element
        }

        var current = first ?? _shown.FirstOrDefault();
        if (current != null && Files.Columns.Count > 0)
            Files.CurrentCell = new DataGridCellInfo(current, Files.Columns[0]);

        if (scrollToSelection && first != null)
        {
            Files.ScrollIntoView(first);
            if (_thumbMode) Thumbs.ScrollIntoView(first);
        }
        else
        {
            var sv = Visuals.FindChild<ScrollViewer>(Files);
            if (sv != null)
                Dispatcher.InvokeAsync(() => sv.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
        }

        InfoChanged?.Invoke(this);
        Dispatcher.InvokeAsync(RequestVisibleAnalysis, DispatcherPriority.ContextIdle);
    }

    void ResortKeepingView()
    {
        var keep = Files.SelectedItems.Cast<FileItem>().Select(i => i.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        double offset = Visuals.FindChild<ScrollViewer>(Files)?.VerticalOffset ?? 0;
        ApplySort(keep, offset);
    }

    void Files_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (IsThisPc) return;
        var key = e.Column.SortMemberPath;
        if (State.SortBy == key)
        {
            State.SortDescending = !State.SortDescending;
        }
        else
        {
            State.SortBy = key;
            State.SortDescending = SortPrefs.NaturalDescending(key); // daty i rozmiary od największych
        }
        if (FileItem.AnalystKeys.Contains(key)) RequestFullAnalysis();
        var keep = Files.SelectedItems.Cast<FileItem>().Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ApplySort(keep);
        // Ręczny wybór zapamiętujemy dla tego folderu - także w innych panelach i obszarach roboczych.
        if (!_resultsMode)
        {
            SortPrefs.Remember(App.Config, State.CurrentPath, State.SortBy, State.SortDescending);
            SortPrefsChanged?.Invoke(this);
        }
        StateChanged?.Invoke();
    }

    /// <summary>Zmieniło się sortowanie zapamiętane dla folderu albo domyślne - pozostałe panele mają się dostosować.</summary>
    public static event Action<FilePane>? SortPrefsChanged;

    /// <summary>Ponownie odczytuje obowiązujące sortowanie bieżącego folderu i przesortowuje, gdy się zmieniło.</summary>
    public void ReapplySortPrefs()
    {
        if (_resultsMode || IsThisPc) return;
        var (by, desc) = SortPrefs.For(App.Config, State.CurrentPath);
        if (by == State.SortBy && desc == State.SortDescending) return;
        State.SortBy = by;
        State.SortDescending = desc;
        if (FileItem.AnalystKeys.Contains(by)) RequestFullAnalysis();
        ResortKeepingView();
        StateChanged?.Invoke();
    }

    public void UpdateCutMarks()
    {
        foreach (var item in _folderItems) item.IsCut = App.Ops.IsCut(item.FullPath);
        if (!ReferenceEquals(_items, _folderItems))
            foreach (var item in _items) item.IsCut = App.Ops.IsCut(item.FullPath);
    }

    /// <summary>Czy bieżący folder ma własne (ręcznie wybrane) sortowanie.</summary>
    public bool HasOwnSort => !IsThisPc && SortPrefs.HasOwn(App.Config, State.CurrentPath);

    /// <summary>Wraca do domyślnego sortowania w tym folderze (zapomina ręczny wybór).</summary>
    public void ResetSortToDefault()
    {
        SortPrefs.Forget(App.Config, State.CurrentPath);
        SortPrefsChanged?.Invoke(this);
        ReapplySortPrefs();
    }

    /// <summary>Akcja przycisku pod komunikatem (null = bez przycisku).</summary>
    Action? _errorAction;

    /// <summary>Win32: „Nie można odnaleźć nazwy sieciowej” - serwer odpowiada, udziału nie ma.</summary>
    const int ERROR_BAD_NET_NAME = 67;

    void ShowError(string text, string? actionLabel = null, Action? action = null)
    {
        _items = new List<FileItem>();
        _folderItems = _items;
        _shown = _items;
        _shownSet = new HashSet<FileItem>();
        Files.ItemsSource = null;
        Files.Visibility = Visibility.Hidden;
        Thumbs.ItemsSource = null;
        UpdateViewHosts();
        ErrorText.Text = text;
        SaveHostBar.Visibility = Visibility.Collapsed;
        _errorAction = action;
        ErrorAction.Content = actionLabel;
        ErrorAction.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        ErrorBox.Visibility = Visibility.Visible;
        InfoChanged?.Invoke(this);
    }

    void ErrorAction_Click(object sender, RoutedEventArgs e) => _errorAction?.Invoke();

    /// <summary>
    /// Systemowe okno loginu i hasła (zawsze, także gdy Windows ma zapamiętane inne poświadczenia),
    /// z „Zapamiętaj moje poświadczenia”; po połączeniu folder wczytany od nowa.
    /// </summary>
    void ConnectAsUser(string path)
    {
        if (!PathUtil.SamePath(path, State.CurrentPath)) return;
        var owner = Window.GetWindow(this) is { } w ? new System.Windows.Interop.WindowInteropHelper(w).Handle : IntPtr.Zero;
        var err = Network.Connect(owner, path, prompt: true, SavedShareUser(path));
        if (err == null)
        {
            _ = LoadAsync(navigation: true);
            return;
        }
        if (err.Length == 0) return; // anulowane - komunikat z przyciskiem zostaje
        ShowError(L.T($"Nie można połączyć z {path}.\n{err}"), L.T("Połącz jako użytkownik…"), () => ConnectAsUser(path));
    }

    /// <summary>
    /// Na porcie działa inny protokół niż w połączeniu: komunikat i przycisk, który ustawia właściwy protokół
    /// (zapis w bazie hostów) i otwiera ten sam folder pod nowym adresem.
    /// </summary>
    void ShowProtocolMismatch(RemoteProtocolMismatchException m, string path)
    {
        if (m.Suggestion is not { } s)
        {
            ShowError(m.Message);
            return;
        }
        ShowError(m.Message, L.T($"Zmień na {s.Name} i połącz"), () => NavigateTo(RemoteProbe.Apply(m.Connection, s, path)));
    }

    // =====================================================================
    // Odświeżanie na żywo
    // =====================================================================

    void SetupWatcher(string path)
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            var w = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                               NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
            };
            w.Created += (_, _) => ScheduleRefresh();
            w.Deleted += (_, _) => ScheduleRefresh();
            w.Changed += (_, _) => ScheduleRefresh();
            w.Renamed += (_, _) => ScheduleRefresh();
            w.Error += (_, _) => ScheduleRefresh();
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch
        {
            // np. niektóre udziały sieciowe - wtedy tylko ręczne F5
        }
    }

    void ScheduleRefresh() => Dispatcher.InvokeAsync(() =>
    {
        if (!IsShown)
        {
            _dirty = true; // ukryty obszar: odśwież dopiero, gdy wrócisz
            return;
        }
        if (!_refreshTimer.IsEnabled) _refreshTimer.Start();
    });

    bool _dirty;

    /// <summary>Czy panel jest w aktualnie widocznym obszarze. Ukryte panele nie odświeżają się i nie liczą analizy.</summary>
    public bool IsShown { get; private set; } = true;

    public void SetShown(bool shown)
    {
        if (IsShown == shown) return;
        IsShown = shown;
        if (shown)
        {
            if (_dirty)
            {
                _dirty = false;
                Refresh();
            }
            else
            {
                Dispatcher.InvokeAsync(RequestVisibleAnalysis, DispatcherPriority.ContextIdle);
            }
        }
        else
        {
            _refreshTimer.Stop();
            _scrollTimer.Stop();
            _analysisCts?.Cancel();
            _deepCts?.Cancel();
        }
    }

    static bool SameListing(List<FileItem> a, List<FileItem> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.Modified != y.Modified || x.Size != y.Size || x.Attributes != y.Attributes ||
                !string.Equals(x.FullPath, y.FullPath, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    // =====================================================================
    // Klawiatura
    // =====================================================================

    void Files_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // W "Ten komputer" nie ma operacji na plikach.
        if (IsThisPc && (key is Key.Delete or Key.F2 || (ctrl && key is Key.X or Key.V or Key.N)))
        {
            e.Handled = true;
            return;
        }
        if (App.Config?.TotalCommanderKeys == true && HandleCommanderKey(key, mods))
        {
            e.Handled = true;
            return;
        }

        switch (key)
        {
            case Key.F when ctrl && !shift:
                ShowSearch("");
                break;
            case Key.A when ctrl && shift:
                ToggleAnalystView();
                break;
            case Key.F9:
                AnalyzeSelectedNow();
                break;
            case Key.Apps:
            case Key.F10 when shift:
                ShowContextMenu();
                break;
            case Key.Escape when _filter.Length > 0 || _resultsMode:
                CloseSearch(reload: true);
                break;
            case Key.Enter:
                OpenSelected();
                break;
            case Key.Back:
                GoUp();
                break;
            case Key.Left when mods == ModifierKeys.Alt:
                GoBack();
                break;
            case Key.Right when mods == ModifierKeys.Alt:
                GoForward();
                break;
            case Key.Up when mods == ModifierKeys.Alt:
                GoUp();
                break;
            case Key.Delete:
                _ = App.Ops.DeleteAsync(SelectedPaths, permanent: shift);
                break;
            case Key.F2:
                RenameSelected();
                break;
            case Key.F5:
                HardRefresh();
                break;
            case Key.C when ctrl && !shift:
                App.Ops.CopyToClipboard(SelectedPaths, cut: false);
                break;
            case Key.X when ctrl:
                App.Ops.CopyToClipboard(SelectedPaths, cut: true);
                break;
            case Key.V when ctrl:
                _ = App.Ops.PasteAsync(State.CurrentPath);
                break;
            case Key.N when ctrl && shift:
                NewFolder();
                break;
            case Key.C when ctrl && shift:
                CopyPathsAsText();
                break;
            case Key.D when ctrl && !shift && !IsThisPc && !IsRemote && !IsArchive:
                var favPaths = Files.SelectedItems.Cast<FileItem>().Where(i => !i.IsDirectory && !i.IsDrive).Select(i => i.FullPath).ToList();
                if (favPaths.Count > 0) App.Ops.AddFavorites(favPaths);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// Skróty w stylu Total Commandera (opcja w „Ustawieniach programu”, D9). F5 kopiuje zamiast odświeżać - odświeżanie Ctrl+R.
    /// Kopiowanie i przenoszenie bez pytania, jak przeciąganie: konflikty, postęp i Cofnij jak zwykle.
    /// </summary>
    bool HandleCommanderKey(Key key, ModifierKeys mods)
    {
        bool none = mods == ModifierKeys.None;
        switch (key)
        {
            case Key.R when mods == ModifierKeys.Control:
                HardRefresh();
                return true;
            case Key.F3 when none:
                (Window.GetWindow(this) as MainWindow)?.TogglePreview();
                return true;
            case Key.F4 when none:
                EditSelected();
                return true;
            case Key.F5 when none:
            case Key.F6 when none:
                if (IsThisPc) return true;
                var paths = SelectedPaths;
                if (paths.Count == 0)
                {
                    App.Ops.Status(L.T("Zaznacz pliki do skopiowania albo przeniesienia"));
                    return true;
                }
                if (MainWindow.OtherPaneFolder(this) is not { } target)
                {
                    App.Ops.Status(L.T("Nie ma drugiego panelu - otwórz układ z co najmniej dwoma panelami"));
                    return true;
                }
                _ = App.Ops.TransferAsync(paths, target, isMove: key == Key.F6);
                return true;
            case Key.F6 when mods == ModifierKeys.Shift:
                RenameSelected();
                return true;
            case Key.F7 when none:
                NewFolder();
                return true;
            case Key.F8 when none || mods == ModifierKeys.Shift:
                if (!IsThisPc) _ = App.Ops.DeleteAsync(SelectedPaths, permanent: mods == ModifierKeys.Shift);
                return true;
        }
        return false;
    }

    /// <summary>F4: plik do edycji - czasownik „Edytuj” z Windows, bez niego Notatnik; z serwera i z archiwum jak otwieranie.</summary>
    void EditSelected()
    {
        if (SingleSelected is not { IsDirectory: false, IsDrive: false } item) return;
        if (RemotePath.IsRemote(item.FullPath) || Archives.IsInside(item.FullPath))
        {
            OpenItem(item);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true, Verb = "edit", WorkingDirectory = State.CurrentPath });
        }
        catch
        {
            try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{item.FullPath}\"") { UseShellExecute = true }); }
            catch (Exception ex) { App.Ops.Warn(L.T($"Nie można otworzyć pliku:\n{ex.Message}")); }
        }
    }

    // =====================================================================
    // Mysz: zaznaczanie, dwuklik, przeciąganie
    // =====================================================================

    void Files_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        var src = e.OriginalSource as DependencyObject;
        _pendingSelectOnly = null;
        _pendingDeselect = null;
        _dragCandidate = false;
        EndMarquee();

        if (Visuals.FindAncestor<ScrollBar>(src) != null || Visuals.FindAncestor<DataGridColumnHeader>(src) != null)
            return;

        var row = Visuals.FindAncestor<DataGridRow>(src);
        if (row == null)
        {
            // klik w puste miejsce: odznacz wszystko, jak w Explorerze (z Ctrl zostaw - prostokąt dołoży);
            // przytrzymanie i przeciągnięcie zaznacza prostokątem
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Files.UnselectAll();
            Files.Focus();
            _dragStart = e.GetPosition(Files);
            _marqueeCandidate = true;
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            if (row.Item is FileItem item) OpenItem(item);
            e.Handled = true;
            return;
        }

        _dragStart = e.GetPosition(Files);
        if (MarqueeStartsOn(row, src))
        {
            // zwykły klik zaznaczy wiersz (obsługa DataGrid), przeciągnięcie zaznaczy prostokątem
            _marqueeCandidate = true;
            return;
        }
        _dragCandidate = true;

        // Klik w już zaznaczony element nie może od razu zmieniać zaznaczenia,
        // bo wtedy nie dałoby się przeciągnąć kilku plików naraz.
        if (row.IsSelected)
        {
            if (Keyboard.Modifiers == ModifierKeys.None && Files.SelectedItems.Count > 1)
            {
                _pendingSelectOnly = row.Item;
                Files.Focus();
                e.Handled = true;
            }
            else if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                _pendingDeselect = row.Item;
                Files.Focus();
                e.Handled = true;
            }
        }
    }

    void Files_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndMarquee();
        if (_pendingSelectOnly != null)
            Files.SelectedItem = _pendingSelectOnly;
        else if (_pendingDeselect != null)
            Files.SelectedItems.Remove(_pendingDeselect);

        _pendingSelectOnly = null;
        _pendingDeselect = null;
        _dragCandidate = false;
    }

    void Files_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_marquee || _marqueeCandidate)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndMarquee();
                return;
            }
            var p = e.GetPosition(Files);
            if (!_marquee)
            {
                if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                    return;
                BeginMarquee(_dragStart);
            }
            UpdateMarquee(p);
            e.Handled = true; // bez tego DataGrid rozszerzałby zaznaczenie po swojemu
            return;
        }

        if (!_dragCandidate) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragCandidate = false;
            return;
        }

        var pos = e.GetPosition(Files);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _dragCandidate = false;
        _pendingSelectOnly = null;
        _pendingDeselect = null;

        StartDrag(Files);
    }

    /// <summary>Przeciąganie zaznaczonych (z listy albo z siatki miniatur).</summary>
    void StartDrag(DependencyObject source)
    {
        var paths = SelectedPaths;
        if (paths.Count == 0 || IsThisPc) return;

        // Pliki z serwera: własny format (Eksplorator nie zna sftp://) - działa między panelami aplikacji.
        var data = IsRemote || IsArchive ? new DataObject(RemoteDragFormat, paths.ToArray()) : new DataObject(DataFormats.FileDrop, paths.ToArray());
        try
        {
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            AnyDragFinished?.Invoke();
        }
    }

    // =====================================================================
    // Upuszczanie
    // =====================================================================

    const string RemoteDragFormat = "Explorer3000.RemotePaths";

    static string[]? DraggedPaths(DragEventArgs e) =>
        e.Data.GetDataPresent(RemoteDragFormat) ? e.Data.GetData(RemoteDragFormat) as string[]
        : e.Data.GetData(DataFormats.FileDrop) as string[];

    (string Target, string Name) ResolveDropTarget(DragEventArgs e, string[] paths)
    {
        // Upuszczenie na folder z listy = do tego folderu.
        var src = e.OriginalSource as DependencyObject;
        var under = Visuals.FindAncestor<DataGridRow>(src)?.Item ?? Visuals.FindAncestor<ListBoxItem>(src)?.DataContext;
        if (under is FileItem { IsDirectory: true } dir &&
            !paths.Any(p => PathUtil.SamePath(p, dir.FullPath)))
            return (dir.FullPath, dir.Name);

        if (IsThisPc) return ("", ""); // w "Ten komputer" można upuszczać tylko na konkretny dysk

        return (State.CurrentPath, PathUtil.DisplayName(State.CurrentPath));
    }

    DragDropEffects ComputeEffect(DragEventArgs e, string[] paths, string target)
    {
        if (string.IsNullOrEmpty(target) || Archives.IsInside(target)) return DragDropEffects.None; // archiwum tylko do odczytu
        bool copy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        // Między serwerem a dyskiem, między serwerami albo na inny dysk / udział domyślnie kopia (przeniesienie z Shift), jak w Eksploratorze.
        if (PathUtil.DragCopiesByDefault(paths, target))
            copy = (e.KeyStates & DragDropKeyStates.ShiftKey) == 0;
        var effect = copy ? DragDropEffects.Copy : DragDropEffects.Move;

        if ((e.AllowedEffects & effect) == 0)
        {
            effect = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
                : (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move
                : DragDropEffects.None;
        }

        // Przeniesienie do folderu, w którym pliki już są, nic nie robi.
        static string? ParentOf(string p) => RemotePath.IsRemote(p) ? RemotePath.Parent(p) : Path.GetDirectoryName(p.TrimEnd('\\'));
        if (effect == DragDropEffects.Move &&
            paths.All(p => PathUtil.SamePath(ParentOf(p), target)))
            effect = DragDropEffects.None;

        return effect;
    }

    void Pane_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DraggedPaths(e) is not { Length: > 0 } paths)
        {
            e.Effects = DragDropEffects.None;
            HideDragLabel();
            return;
        }

        var (target, name) = ResolveDropTarget(e, paths);
        var effect = ComputeEffect(e, paths, target);
        e.Effects = effect;

        if (effect == DragDropEffects.None)
        {
            HideDragLabel();
            return;
        }

        // Podświetl folder z listy, do którego trafią pliki (przy upuszczaniu w puste miejsce - żaden).
        SetDropTarget(_shown.FirstOrDefault(i => i.IsDirectory && PathUtil.SamePath(i.FullPath, target)));

        DragLabelText.Text = (effect == DragDropEffects.Copy ? L.T($"Kopiuj do: {name}") : L.T($"Przenieś do: {name}"));
        var p = e.GetPosition(RootGrid);
        DragLabelPopup.HorizontalOffset = p.X + 16;
        DragLabelPopup.VerticalOffset = p.Y + 22;
        if (!DragLabelPopup.IsOpen) DragLabelPopup.IsOpen = true;
    }

    void Pane_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        HideDragLabel();
        if (DraggedPaths(e) is not { Length: > 0 } paths) return;

        var (target, _) = ResolveDropTarget(e, paths);
        var effect = ComputeEffect(e, paths, target);
        if (effect == DragDropEffects.None)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        bool move = effect == DragDropEffects.Move;

        // Operację wykonujemy sami. Źródłu (np. Explorerowi) zgłaszamy "kopia",
        // żeby przy przenoszeniu nie próbowało samo usuwać oryginałów.
        e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;

        var list = paths.ToList();
        Activate();
        Dispatcher.InvokeAsync(() => App.Ops.TransferAsync(list, target, move));
    }

    void HideDragLabel()
    {
        if (DragLabelPopup.IsOpen) DragLabelPopup.IsOpen = false;
        SetDropTarget(null);
    }

    FileItem? _dropItem;

    void SetDropTarget(FileItem? item)
    {
        if (ReferenceEquals(_dropItem, item)) return;
        if (_dropItem != null) _dropItem.IsDropTarget = false;
        _dropItem = item;
        if (item != null) item.IsDropTarget = true;
    }

    // =====================================================================
    // Menu kontekstowe i akcje
    // =====================================================================

    void Files_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        var src = e.OriginalSource as DependencyObject;
        if (Visuals.FindAncestor<ScrollBar>(src) != null) return;
        if (Visuals.FindAncestor<DataGridColumnHeader>(src) != null)
        {
            e.Handled = true;
            return;
        }

        var row = Visuals.FindAncestor<DataGridRow>(src);
        if (row == null) Files.UnselectAll();
        else if (!row.IsSelected) Files.SelectedItem = row.Item;
        Files.Focus();
        e.Handled = true;
    }

    void Files_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        if (Visuals.FindAncestor<ScrollBar>(src) != null) return;
        e.Handled = true;
        if (Visuals.FindAncestor<DataGridColumnHeader>(src) != null)
        {
            ShowColumnMenu();
            return;
        }
        ShowContextMenu();
    }

    void ShowContextMenu()
    {
        var window = Window.GetWindow(this);
        if (window == null) return;
        if (IsRemote)
        {
            ShowRemoteContextMenu();
            return;
        }
        if (IsArchive)
        {
            ShowArchiveContextMenu();
            return;
        }
        var target = new MenuTarget
        {
            Pane = this,
            Items = Files.SelectedItems.Cast<FileItem>().ToList(),
            Folder = State.CurrentPath,
            IsThisPc = IsThisPc,
        };
        ShellContextMenu.Show(window, target);
    }

    public void OpenSelected()
    {
        var selected = Files.SelectedItems.Cast<FileItem>().ToList();
        if (selected.Count == 0) return;

        var dir = selected.FirstOrDefault(i => i.IsDirectory);
        if (selected.Count == 1 || dir != null && selected.All(i => i.IsDirectory))
        {
            OpenItem(dir ?? selected[0]);
            return;
        }
        if (selected.Count > 15 &&
            MessageBox.Show(Window.GetWindow(this), L.T($"Otworzyć {selected.Count} plików naraz?"), L.T("Otwieranie"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        foreach (var file in selected.Where(i => !i.IsDirectory))
            OpenItem(file);
    }

    void OpenItem(FileItem item)
    {
        if (item.IsDirectory)
        {
            if (!NavigateTo(item.FullPath)) Refresh();
            return;
        }
        if (RemotePath.IsRemote(item.FullPath))
        {
            if (Archives.CanBrowse(item.Name)) _ = OpenRemoteArchiveAsync(item.FullPath);
            else _ = RemoteFiles.OpenAsync(item.FullPath);
            return;
        }
        // Archiwum jak folder (także archiwum w archiwum - po wypakowaniu do folderu tymczasowego).
        if (Archives.IsInside(item.FullPath))
        {
            _ = OpenFromArchiveAsync(item.FullPath);
            return;
        }
        if (Archives.CanBrowse(item.Name))
        {
            if (!NavigateTo(item.FullPath)) Refresh();
            return;
        }
        StartFile(item.FullPath);
    }

    /// <summary>Archiwum na serwerze: kopia w folderze tymczasowym (pytanie przy dużym pliku), potem wejście do niej.</summary>
    async Task OpenRemoteArchiveAsync(string uri)
    {
        if (await RemoteFiles.DownloadAsync(uri) is { } local) NavigateTo(local);
    }

    async Task OpenFromArchiveAsync(string path)
    {
        if (await ArchiveUi.ExtractForOpenAsync(path) is not { } local) return;
        if (Archives.CanBrowse(local)) NavigateTo(local);
        else StartFile(local);
    }

    /// <summary>Plik programem przypisanym w systemie (bez wchodzenia do archiwum).</summary>
    void StartFile(string file)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file)
            {
                UseShellExecute = true,
                WorkingDirectory = IsArchive || IsRemote ? Path.GetDirectoryName(file) : State.CurrentPath,
            });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // użytkownik anulował okno "Otwórz za pomocą" - nic nie robimy
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie można otworzyć pliku:\n{ex.Message}"));
        }
    }

    public void RenameSelected()
    {
        if (IsThisPc) return;
        if (IsArchive)
        {
            App.Ops.Status(Operations.ArchiveReadOnlyText);
            return;
        }
        var selected = Files.SelectedItems.OfType<FileItem>().Where(i => !i.IsDrive).ToList();
        if (selected.Count > 1 && IsRemote)
        {
            App.Ops.Warn(L.T("Zmiana nazwy wielu plików naraz działa tylko na dysku lokalnym."));
            return;
        }
        if (selected.Count > 1)
        {
            // Kolejność numeracji = kolejność na liście.
            selected.Sort((a, b) => _shown.IndexOf(a).CompareTo(_shown.IndexOf(b)));
            var batch = new BatchRenameDialog(selected) { Owner = Window.GetWindow(this) };
            if (batch.ShowDialog() == true) App.Ops.Rename(batch.Steps);
            return;
        }
        if (selected.Count != 1) return;
        BeginInlineRename(selected[0].Name);
    }

    /// <summary>Jak w Eksploratorze: folder „Nowy folder” powstaje od razu, a jego nazwa czeka na wpisanie.</summary>
    public async void NewFolder()
    {
        if (IsThisPc) return;
        if (IsArchive)
        {
            App.Ops.Status(Operations.ArchiveReadOnlyText);
            return;
        }
        if (IsRemote)
        {
            var folder = State.CurrentPath;
            var taken = _folderItems.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
            var newName = L.T("Nowy folder");
            for (int n = 2; taken.Contains(newName); n++) newName = L.T($"Nowy folder ({n})");
            try
            {
                await Remote.CreateDirectoryAsync(RemotePath.Combine(folder, newName));
            }
            catch (Exception ex)
            {
                App.Ops.Warn(L.T($"Nie udało się utworzyć folderu:\n{ex.Message}"));
                return;
            }
            if (!PathUtil.SamePath(folder, State.CurrentPath)) return;
            await LoadAsync(selectName: newName);
            BeginInlineRename(newName);
            return;
        }
        var path = Path.Combine(State.CurrentPath, L.T("Nowy folder"));
        if (PathUtil.Exists(path)) path = PathUtil.UniqueName(path, isDirectory: true);
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się utworzyć folderu:\n{ex.Message}"));
            return;
        }
        var name = Path.GetFileName(path);
        await LoadAsync(selectName: name);
        BeginInlineRename(name);
    }

    // =====================================================================
    // Zmiana nazwy w miejscu
    // =====================================================================

    FileItem? _inlineItem;

    /// <summary>Nazwy w folderze przed poleceniem z menu „Nowy” Windows - do znalezienia, co powstało.</summary>
    public static HashSet<string> Snapshot(string folder)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(folder).Select(p => Path.GetFileName(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Po „Nowy → Dokument tekstowy” itp.: gdy w folderze pojawi się jeden nowy element, od razu wpisywanie nazwy.</summary>
    public async void RenameNewItem(HashSet<string> before)
    {
        var folder = State.CurrentPath;
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(150);
            if (!PathUtil.SamePath(folder, State.CurrentPath)) return;
            var added = Snapshot(folder).Where(n => !before.Contains(n)).ToList();
            if (added.Count > 1) return; // np. rozpakowanie - to nie nowy pojedynczy element
            if (added.Count == 1)
            {
                await LoadAsync(selectName: added[0]);
                BeginInlineRename(added[0]);
                return;
            }
        }
    }

    /// <summary>Pole edycji nad nazwą elementu. Enter zatwierdza, Esc zostawia starą nazwę, kliknięcie obok zatwierdza.</summary>
    void BeginInlineRename(string name)
    {
        if (_thumbMode)
        {
            RenameWithDialog(name);
            return;
        }
        if (_inlineItem != null) EndInlineRename(commit: true, refocus: false);
        var item = _shown.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
        if (item == null) return;
        Files.SelectedItem = item;
        Files.ScrollIntoView(item);
        Files.UpdateLayout();
        if (Files.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row) return;
        var nameColumn = Files.Columns[0];
        var origin = row.TranslatePoint(new Point(0, 0), RenameCanvas);
        double left = origin.X + 4 + 25 - 4; // padding komórki + ikona z marginesami, minus ramka pola
        RenameBox.FontSize = Files.FontSize;
        RenameBox.Height = row.ActualHeight;
        RenameBox.Width = Math.Max(120, nameColumn.ActualWidth - 25);
        Canvas.SetLeft(RenameBox, left);
        Canvas.SetTop(RenameBox, origin.Y);
        RenameBox.Text = item.Name;
        _inlineItem = item;
        item.IsRenaming = true;
        RenameBox.Visibility = Visibility.Visible;
        RenameBox.Focus();
        int len = item.IsDirectory ? item.Name.Length : Path.GetFileNameWithoutExtension(item.Name).Length;
        RenameBox.Select(0, len > 0 ? len : item.Name.Length);
    }

    void EndInlineRename(bool commit, bool refocus)
    {
        if (_inlineItem is not { } item) return;
        _inlineItem = null;
        item.IsRenaming = false;
        RenameBox.Visibility = Visibility.Collapsed;
        var newName = RenameBox.Text.Trim();
        if (refocus) FocusSelection();
        if (!commit || newName.Length == 0 || newName == item.Name) return;
        if (Renamer.Validate(newName) is string error)
        {
            App.Ops.Warn(L.T($"Nie można użyć tej nazwy: {error}."));
            return;
        }
        if (RemotePath.IsRemote(item.FullPath))
        {
            _ = RenameRemote(item, newName);
            return;
        }
        var dir = Path.GetDirectoryName(item.FullPath)!;
        var dest = Path.Combine(dir, newName);
        if (!string.Equals(item.Name, newName, StringComparison.OrdinalIgnoreCase) && PathUtil.Exists(dest))
        {
            App.Ops.Warn(L.T("Element o tej nazwie już istnieje."));
            return;
        }
        if (App.Ops.Rename(new[] { new RenameStep(item.FullPath, dest) }) > 0)
            _ = LoadAsync(selectName: newName);
    }

    /// <summary>Fokus na zaznaczonym wierszu (strzałki działają dalej od niego), a bez zaznaczenia na liście.</summary>
    void FocusSelection()
    {
        if (_thumbMode)
        {
            Thumbs.Focus();
            return;
        }
        if (Files.SelectedItem != null && Files.ItemContainerGenerator.ContainerFromItem(Files.SelectedItem) is DataGridRow row)
            row.Focus();
        else
            Files.Focus();
    }

    void InitInlineRename()
    {
        RenameBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { EndInlineRename(commit: true, refocus: true); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndInlineRename(commit: false, refocus: true); e.Handled = true; }
        };
        RenameBox.LostKeyboardFocus += (_, _) => EndInlineRename(commit: true, refocus: false);
        // Przewinięcie listy rozjechałoby pole z wierszem - zatwierdź, jak Eksplorator.
        Files.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (_inlineItem != null && (e.VerticalChange != 0 || e.HorizontalChange != 0))
                EndInlineRename(commit: true, refocus: false);
        }));
    }

    async Task RenameRemote(FileItem item, string newName)
    {
        var dest = RemotePath.Combine(RemotePath.Parent(item.FullPath) ?? State.CurrentPath, newName);
        if (_folderItems.Any(i => i.Name == newName))
        {
            App.Ops.Warn(L.T("Element o tej nazwie już istnieje."));
            return;
        }
        try
        {
            await Remote.RenameAsync(item.FullPath, dest);
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zmienić nazwy:\n{ex.Message}"));
            return;
        }
        await LoadAsync(selectName: newName);
    }

    /// <summary>Menu dla plików na serwerze (menu powłoki Windows nie zna adresów sftp://).</summary>
    void ShowRemoteContextMenu()
    {
        var selected = Files.SelectedItems.Cast<FileItem>().ToList();
        var cm = new ContextMenu { PlacementTarget = Files, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, bool enabled = true, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        bool any = selected.Count > 0;
        if (any)
        {
            Add(L.T("Otwórz"), OpenSelected, gesture: "Enter");
            cm.Items.Add(new Separator());
            Add(L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), gesture: "Ctrl+C");
            Add(L.T("Wytnij"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: true), gesture: "Ctrl+X");
        }
        Add(L.T("Wklej"), () => _ = App.Ops.PasteAsync(State.CurrentPath), App.Ops.CanPaste, "Ctrl+V");
        cm.Items.Add(new Separator());
        if (any)
        {
            Add(L.T("Zmień nazwę"), RenameSelected, selected.Count == 1, "F2");
            Add(L.T("Usuń z serwera…"), () => _ = App.Ops.DeleteAsync(SelectedPaths, permanent: true), gesture: "Del");
            cm.Items.Add(new Separator());
        }
        Add(L.T("Nowy folder"), NewFolder, gesture: "Ctrl+Shift+N");
        Add(L.T("Kopiuj ścieżkę"), CopyPathsAsText, gesture: "Ctrl+Shift+C");
        // Tylko SFTP: ssh w Windows Terminal (albo konsoli) od razu w tym folderze serwera.
        if (Remote.ConnectionFor(State.CurrentPath) is { Protocol: RemoteProtocol.Sftp } conn)
        {
            var here = RemotePath.ServerPath(State.CurrentPath);
            Add(L.T("Terminal SSH tutaj"), () => HostActions.OpenSshHere(conn, here));
        }
        // Synchronizacja z folderem serwera: zaznaczony folder albo bieżący.
        var syncFolder = selected.Count == 1 && selected[0].IsDirectory ? selected[0].FullPath : State.CurrentPath;
        if (Services.Sync.SyncRunner.CanShowFolder(syncFolder))
            Add(L.T("Dodaj do synchronizacji…"), () => App.Ops.AddToSync(syncFolder));
        if (_thumbMode)
        {
            var thumbsItem = new MenuItem
            {
                Header = L.T("Pobieraj miniatury obrazów w tym folderze"),
                IsCheckable = true,
                IsChecked = RemoteThumbsOn,
                ToolTip = L.T($"Każdy obraz do {Fmt.Size(ViewPrefs.MaxRemoteImageBytes)} jest pobierany na miniaturę - przy wolnym łączu i dużych zdjęciach to trwa."),
            };
            thumbsItem.Click += (_, _) => ToggleRemoteThumbs();
            cm.Items.Add(thumbsItem);
        }
        Add(L.T("Odśwież"), HardRefresh, gesture: "F5");
        cm.IsOpen = true;
    }

    /// <summary>Menu wewnątrz archiwum (tylko odczyt): otwieranie, kopiowanie (= wypakowanie), wypakowanie do drugiego panelu.</summary>
    void ShowArchiveContextMenu()
    {
        var selected = Files.SelectedItems.Cast<FileItem>().ToList();
        var cm = new ContextMenu { PlacementTarget = Files, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, bool enabled = true, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        if (selected.Count > 0)
        {
            Add(L.T("Otwórz"), OpenSelected, gesture: "Enter");
            Add(L.T("Kopiuj"), () => App.Ops.CopyToClipboard(SelectedPaths, cut: false), gesture: "Ctrl+C");
            if (MainWindow.OtherPaneFolder(this) is { } other && !Archives.IsInside(other) && !KnownPaths.IsThisPc(other))
                Add(L.T($"Wypakuj do „{PathUtil.DisplayName(other)}” (drugi panel)"), () => _ = App.Ops.TransferAsync(SelectedPaths, other, isMove: false));
            cm.Items.Add(new Separator());
        }
        if (Archives.TrySplit(State.CurrentPath, out var archive, out _))
        {
            var folder = Path.GetDirectoryName(archive)!;
            Add(L.T("Wypakuj całe archiwum tutaj (obok archiwum)"), () => _ = ArchiveUi.ExtractAllAsync(archive, folder, intoFolder: true));
            Add(L.T("Zamknij archiwum"), () => NavigateTo(folder, selectName: Path.GetFileName(archive)));
        }
        Add(L.T("Kopiuj ścieżkę"), CopyPathsAsText, gesture: "Ctrl+Shift+C");
        Add(L.T("Odśwież"), HardRefresh, gesture: "F5");
        cm.IsOpen = true;
    }

    public void CopyPathsAsText()
    {
        var paths = SelectedPaths;
        if (paths.Count == 0) paths = new[] { State.CurrentPath };
        if (App.Ops.SetClipboardText(string.Join(Environment.NewLine, paths)))
            App.Ops.Status(paths.Count == 1 ? L.T("Skopiowano ścieżkę") : L.T($"Skopiowano {paths.Count} ścieżek"));
        else
            App.Ops.Status(L.T("Schowek jest zajęty przez inny program - spróbuj jeszcze raz"));
    }

    public void SetCurrentAsHome()
    {
        State.HomePath = State.CurrentPath;
        StateChanged?.Invoke();
        App.Ops.Status(L.T($"Folder domowy panelu: {State.CurrentPath}"));
    }

    public void ShowInWindowsExplorer()
    {
        try
        {
            var paths = SelectedPaths;
            var args = paths.Count == 1 ? $"/select,\"{paths[0]}\""
                : IsThisPc ? "shell:MyComputerFolder"
                : $"\"{State.CurrentPath}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Ops.Warn(ex.Message);
        }
    }

    // =====================================================================
    // Widok analityka
    // =====================================================================

    bool NeedsAnalysis => !IsThisPc && !IsRemote && !IsArchive && !_thumbMode && Files.Visibility == Visibility.Visible &&
                          State.GetActiveColumns().Any(FileItem.AnalystKeys.Contains);

    static void ApplyCachedAnalysis(IEnumerable<FileItem> items)
    {
        foreach (var i in items)
            if (!i.IsDirectory && AnalysisWorker.Instance.TryGetCached(i, out var r))
                i.A = r;
    }

    /// <summary>Liczy w tle tylko to, co widać na ekranie. Przewinięcie porzuca stare zadania.</summary>
    void RequestVisibleAnalysis()
    {
        if (!IsShown || !NeedsAnalysis || _shown.Count == 0) return;
        _analysisCts?.Cancel();
        var cts = new CancellationTokenSource();
        _analysisCts = cts;

        var sv = Visuals.FindChild<ScrollViewer>(Files);
        int first = sv == null ? 0 : Math.Max(0, (int)sv.VerticalOffset);
        if (first >= _shown.Count) first = 0;
        int count = sv == null || sv.ViewportHeight <= 0 ? 40 : (int)Math.Ceiling(sv.ViewportHeight) + 2;
        if (count > 200) count = 60;
        for (int i = first; i < Math.Min(_shown.Count, first + count); i++)
            AnalysisWorker.Instance.Enqueue(_shown[i], false, cts.Token, Post);
    }

    /// <summary>Sortowanie po kolumnie analizy: dolicz brakujące wartości dla całego folderu.</summary>
    void RequestFullAnalysis()
    {
        if (IsThisPc || IsRemote || IsArchive) return;
        _deepCts?.Cancel();
        var cts = new CancellationTokenSource();
        _deepCts = cts;
        foreach (var item in _shown)
            AnalysisWorker.Instance.Enqueue(item, false, cts.Token, Post);
    }

    void AnalyzeSelectedNow()
    {
        var files = Files.SelectedItems.Cast<FileItem>().Where(i => !i.IsDirectory && !i.IsDrive).ToList();
        if (files.Count == 0 || IsRemote || IsArchive) return;
        foreach (var f in files)
            AnalysisWorker.Instance.Enqueue(f, true, CancellationToken.None, Post);
        App.Ops.Status(L.T($"Liczę: {Fmt.Count(files.Count)}"));
    }

    void OnAnalysisUpdated(FileItem item)
    {
        if (_shownSet.Contains(item) && FileItem.AnalystKeys.Contains(State.SortBy))
        {
            _resortTimer.Stop();
            _resortTimer.Start();
        }
    }

    void ToggleAnalystView()
    {
        if (IsThisPc) return;
        State.AnalystView = !State.AnalystView;
        UpdateColumns();
        StateChanged?.Invoke();
        App.Ops.Status(State.AnalystView ? L.T("Widok analityka (Ctrl+Shift+A wraca do zwykłego)") : L.T("Zwykły widok"));
        if (State.AnalystView) Dispatcher.InvokeAsync(RequestVisibleAnalysis, DispatcherPriority.ContextIdle);
    }

    void Analyst_Click(object sender, RoutedEventArgs e) => ToggleAnalystView();

    void Columns_Click(object sender, RoutedEventArgs e) => ShowColumnMenu(ColumnsButton);

    void ShowColumnMenu(UIElement? anchor = null)
    {
        if (IsThisPc) return;
        var cols = State.GetActiveColumns();
        var cm = new ContextMenu { PlacementTarget = anchor ?? Files, Placement = anchor != null ? PlacementMode.Bottom : PlacementMode.MousePoint };
        cm.Items.Add(new MenuItem { Header = State.AnalystView ? L.T("Kolumny widoku analityka") : L.T("Kolumny zwykłego widoku"), IsEnabled = false });

        foreach (var col in Files.Columns)
        {
            var key = col.SortMemberPath;
            if (key is "Name" or "Folder" or "Match") continue;
            // Zaznaczona, ale schowana, bo panel jest za wąski (Data modyfikacji, Typ, Rozmiar w zwykłym widoku).
            var title = col.Header?.ToString();
            string Label() => cols.Contains(key) && col.Visibility != Visibility.Visible && !_resultsMode ? title + " " + L.T("(ukryta - panel za wąski)") : title ?? "";
            var mi = new MenuItem
            {
                Header = Label(),
                IsCheckable = true,
                IsChecked = cols.Contains(key),
                StaysOpenOnClick = true,
            };
            mi.Click += (_, _) =>
            {
                if (mi.IsChecked)
                {
                    if (!cols.Contains(key)) cols.Add(key);
                }
                else
                {
                    cols.Remove(key);
                }
                UpdateColumns();
                mi.Header = Label();
                StateChanged?.Invoke();
                if (mi.IsChecked && FileItem.AnalystKeys.Contains(key))
                    Dispatcher.InvokeAsync(RequestVisibleAnalysis, DispatcherPriority.ContextIdle);
            };
            cm.Items.Add(mi);
        }

        cm.Items.Add(new Separator());
        var reset = new MenuItem { Header = L.T("Przywróć domyślne kolumny") };
        reset.Click += (_, _) =>
        {
            if (State.AnalystView) State.AnalystColumns = null;
            else State.NormalColumns = null;
            UpdateColumns();
            StateChanged?.Invoke();
            Dispatcher.InvokeAsync(RequestVisibleAnalysis, DispatcherPriority.ContextIdle);
        };
        cm.Items.Add(reset);
        var resetSort = new MenuItem
        {
            Header = L.T("Domyślne sortowanie w tym folderze"),
            IsEnabled = HasOwnSort && !_resultsMode,
            ToolTip = L.T("Zapomina sortowanie wybrane kliknięciem w nagłówek; folder znów sortuje się jak na górnym pasku"),
        };
        resetSort.Click += (_, _) => ResetSortToDefault();
        cm.Items.Add(resetSort);
        var toggle = new MenuItem
        {
            Header = State.AnalystView ? L.T("Wróć do zwykłego widoku") : L.T("Włącz widok analityka"),
            InputGestureText = "Ctrl+Shift+A",
        };
        toggle.Click += (_, _) => ToggleAnalystView();
        cm.Items.Add(toggle);
        cm.IsOpen = true;
    }

    // =====================================================================
    // Wyszukiwanie
    // =====================================================================

    const int MaxResults = 5000;
    bool _suppressSearch;

    static Func<string, bool> SearchMatcher(string text)
    {
        if (text.Contains('*') || text.Contains('?'))
        {
            var rx = new Regex("^" + Regex.Escape(text).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return name => rx.IsMatch(name);
        }
        return name => name.Contains(text, StringComparison.CurrentCultureIgnoreCase);
    }

    void Search_Click(object sender, RoutedEventArgs e)
    {
        if (SearchBar.Visibility == Visibility.Visible) CloseSearch(reload: true);
        else ShowSearch("");
    }

    void SearchClose_Click(object sender, RoutedEventArgs e) => CloseSearch(reload: true);

    void ShowSearch(string initial)
    {
        if (IsThisPc) return;
        SearchBar.Visibility = Visibility.Visible;
        SearchBox.Focus();
        if (initial.Length > 0)
        {
            SearchBox.Text = initial;
            SearchBox.CaretIndex = initial.Length;
        }
        else
        {
            SearchBox.SelectAll();
        }
    }

    void CloseSearch(bool reload)
    {
        _searchCts?.Cancel();
        _searchTimer.Stop();
        bool active = _resultsMode || _filter.Length > 0;
        _filter = "";
        _resultsMode = false;
        if (SearchBox.Text.Length > 0)
        {
            _suppressSearch = true;
            SearchBox.Text = "";
            _suppressSearch = false;
        }
        SearchStatus.Text = "";
        SearchBar.Visibility = Visibility.Collapsed;
        if (!reload) return;
        if (active)
        {
            _items = _folderItems;
            UpdateColumns();
            ApplySort();
        }
        Files.Focus();
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearch) return;
        _searchTimer.Stop();
        // D19: szukanie w treści czyta pliki z dysku - dłuższa pauza niż przy filtrze nazw.
        _searchTimer.Interval = TimeSpan.FromMilliseconds(Scope == ContentScope ? ContentSearchDelayMs : NameSearchDelayMs);
        _searchTimer.Start();
    }

    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSearch(reload: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _searchTimer.Stop();
            RunSearch(immediate: true);
            Files.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            Files.Focus();
            e.Handled = true;
        }
    }

    void SearchScope_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SearchBox == null || SearchStatus == null || !IsLoaded) return;
        RunSearch();
    }

    void Files_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (IsThisPc || string.IsNullOrEmpty(e.Text)) return;
        char c = e.Text[0];
        if (char.IsControl(c) || char.IsWhiteSpace(c)) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        ShowSearch(SearchBar.Visibility == Visibility.Visible ? SearchBox.Text + e.Text : e.Text);
        e.Handled = true;
    }

    int Scope => Math.Max(0, SearchScope.SelectedIndex);

    /// <param name="immediate">Enter w polu szukania: „W treści plików” startuje także przy krótszym tekście niż 3 znaki (D19).</param>
    async void RunSearch(bool immediate = false)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var text = SearchBox.Text.Trim();
        SearchStatus.ToolTip = null;

        if (text.Length == 0)
        {
            if (_resultsMode || _filter.Length > 0)
            {
                _filter = "";
                _resultsMode = false;
                _items = _folderItems;
                UpdateColumns();
                ApplySort();
            }
            SearchStatus.Text = "";
            return;
        }

        if (Scope == 0)
        {
            _resultsMode = false;
            _filter = text;
            _items = _folderItems;
            UpdateColumns();
            ApplySort();
            SearchStatus.Text = L.T($"pasuje: {_shown.Count}");
            return;
        }

        if (IsArchive)
        {
            SearchStatus.Text = L.T("w archiwum: tylko filtr bieżącego folderu (zasięg „Ten folder”)");
            return;
        }

        if (Scope == ContentScope)
        {
            if (!immediate && text.Length < ContentSearchMinChars)
            {
                // D19: na żywo dopiero od 3 znaków; wcześniejsze wyniki nie pasują już do tekstu.
                _filter = "";
                _resultsMode = true;
                _items = new List<FileItem>();
                UpdateColumns();
                ApplySort();
                SearchStatus.Text = L.T("Wpisz co najmniej 3 znaki albo naciśnij Enter");
                return;
            }
            await RunContentSearch(text, cts);
            return;
        }

        bool everything = EverythingClient.IsAvailable;
        if (Scope == 2 && !everything)
        {
            SearchStatus.Text = L.T("Everything nie jest uruchomione");
            return;
        }

        _filter = "";
        _resultsMode = true;
        _items = new List<FileItem>();
        UpdateColumns();
        ApplySort();

        try
        {
            List<FileItem> results;
            if (everything)
            {
                SearchStatus.Text = "szukam (Everything)…";
                var query = Scope == 1 ? $"\"{State.CurrentPath.TrimEnd('\\')}\\\" {text}" : text;
                var window = Window.GetWindow(this);
                if (window == null) return;
                var raw = await EverythingClient.QueryAsync(query, new WindowInteropHelper(window).Handle, MaxResults);
                if (cts.IsCancellationRequested) return;
                results = await Task.Run(() => raw.Select(r => MakeItem(r.Path, r.IsFolder)).OfType<FileItem>().ToList(), cts.Token);
            }
            else
            {
                SearchStatus.Text = "szukam…";
                var bag = new List<FileItem>();
                var root = State.CurrentPath;
                var task = Task.Run(() => SearchRecursive(root, text, bag, cts.Token), cts.Token);
                while (!task.IsCompleted)
                {
                    await Task.WhenAny(task, Task.Delay(400));
                    if (cts.IsCancellationRequested) return;
                    List<FileItem> snapshot;
                    lock (bag) snapshot = bag.ToList();
                    if (snapshot.Count != _items.Count)
                    {
                        SetResults(snapshot);
                        SearchStatus.Text = L.T($"szukam… {snapshot.Count}");
                    }
                }
                await task;
                lock (bag) results = bag.ToList();
            }

            if (cts.IsCancellationRequested) return;
            SetResults(results);
            SearchStatus.Text = (results.Count >= MaxResults ? L.T($"wyniki: {results.Count} (pierwsze {MaxResults})") : L.T($"wyniki: {results.Count}")) + (everything ? " · Everything" : "");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) SearchStatus.Text = L.T($"błąd: {ex.Message}");
        }
    }

    /// <summary>Pozycja „W treści plików” na liście zasięgu szukania.</summary>
    const int ContentScope = 3;
    /// <summary>D19: „W treści plików” na żywo od tylu znaków, po dłuższej pauzie; Enter startuje od razu.</summary>
    const int ContentSearchMinChars = 3;
    const int ContentSearchDelayMs = 800, NameSearchDelayMs = 220;

    /// <summary>Szukanie tekstu w zawartości plików folderu i podfolderów (Core ContentSearch); wyniki dochodzą w trakcie.</summary>
    async Task RunContentSearch(string text, CancellationTokenSource cts)
    {
        var root = State.CurrentPath;
        if (!ContentSearch.Supported(root) || IsRemote)
        {
            SearchStatus.Text = ContentSearch.UnsupportedReason;
            return;
        }
        _filter = "";
        _resultsMode = true;
        _items = new List<FileItem>();
        UpdateColumns();
        ApplySort();

        var bag = new List<FileItem>();
        var search = new ContentSearch(root, text, new ContentSearchOptions { SkipHidden = App.Config?.ShowHidden != true, MaxHits = MaxResults });
        try
        {
            SearchStatus.Text = L.T("szukam w treści…");
            var task = search.RunAsync(hit =>
            {
                if (MakeItem(hit.Path, false) is not { } item) return;
                item.Match = hit.Text;
                lock (bag) bag.Add(item);
            }, cts.Token);
            while (!task.IsCompleted)
            {
                await Task.WhenAny(task, Task.Delay(400));
                if (cts.IsCancellationRequested) return;
                List<FileItem> snapshot;
                lock (bag) snapshot = bag.ToList();
                if (snapshot.Count != _items.Count) SetResults(snapshot);
                SearchStatus.Text = L.T($"szukam w treści… {snapshot.Count} · przejrzano {search.Progress.Searched:N0}");
            }
            await task;
            if (cts.IsCancellationRequested) return;
            List<FileItem> results;
            lock (bag) results = bag.ToList();
            SetResults(results);
            var p = search.Progress;
            SearchStatus.Text = (results.Count >= MaxResults ? L.T($"wyniki: {results.Count} (pierwsze {MaxResults})") : L.T($"wyniki: {results.Count}"))
                                + L.T($" · przejrzano {p.Searched:N0}") + (p.Binary + p.TooLarge > 0 ? L.T($" · pominięte binarne i duże: {p.Binary + p.TooLarge:N0}") : "");
            SearchStatus.ToolTip = L.T($"Przejrzane pliki tekstowe: {p.Searched:N0}\nPominięte binarne: {p.Binary:N0}\nPominięte większe niż 20 MB: {p.TooLarge:N0}\nBłędy odczytu: {p.Errors:N0}");
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) SearchStatus.Text = L.T($"błąd: {ex.Message}");
        }
    }

    void SetResults(List<FileItem> results)
    {
        foreach (var item in results)
        {
            if (item.Icon != null) continue;
            var (icon, type) = ShellInfo.Get(item.Name, item.IsDirectory);
            item.Icon = icon;
            item.TypeName = type;
        }
        ApplyCachedAnalysis(results);
        _items = results;
        ResortKeepingView();
    }

    static void SearchRecursive(string root, string text, List<FileItem> bag, CancellationToken ct)
    {
        var pattern = text.Contains('*') || text.Contains('?') ? text : $"*{text}*";
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = App.Config?.ShowHidden == true ? FileAttributes.System : FileAttributes.Hidden | FileAttributes.System,
            MatchType = MatchType.Win32,
            MatchCasing = MatchCasing.CaseInsensitive,
        };
        foreach (var fsi in new DirectoryInfo(root).EnumerateFileSystemInfos(pattern, opts))
        {
            ct.ThrowIfCancellationRequested();
            if (fsi.FullName.Contains(DeleteService.StagingName, StringComparison.OrdinalIgnoreCase)) continue;
            var item = ToItem(fsi);
            if (item == null) continue;
            lock (bag)
            {
                bag.Add(item);
                if (bag.Count >= MaxResults) return;
            }
        }
    }

    static FileItem? MakeItem(string path, bool isFolder)
    {
        try
        {
            FileSystemInfo fsi = isFolder ? new DirectoryInfo(path) : new FileInfo(path);
            return fsi.Exists ? ToItem(fsi) : null;
        }
        catch
        {
            return null;
        }
    }

    static FileItem? ToItem(FileSystemInfo fsi)
    {
        try
        {
            bool dir = fsi is DirectoryInfo;
            return new FileItem
            {
                Name = fsi.Name,
                FullPath = fsi.FullName,
                IsDirectory = dir,
                Modified = fsi.LastWriteTime,
                Created = fsi.CreationTime,
                Attributes = fsi.Attributes,
                Size = dir ? null : ((FileInfo)fsi).Length,
            };
        }
        catch
        {
            return null;
        }
    }
}
