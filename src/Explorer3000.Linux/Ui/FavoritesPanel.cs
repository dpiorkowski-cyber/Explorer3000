using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Zwijany panel po prawej: przypięte pliki i skrypty otwierane jednym kliknięciem. Domyślnie link do oryginału;
/// z „Zachowaj kopię” plik ma kopię w ~/.config/Explorer3000/Ulubione, pokazywaną, gdy oryginał zniknie.
/// </summary>
public sealed partial class FavoritesPanel : UserControl
{
    /// <summary>Pokaż plik w aktywnym panelu (folder + zaznaczenie).</summary>
    public event Action<string>? ShowInFolderRequested;
    public event Action? ConfigChanged;

    readonly AppConfig _cfg;
    readonly StackPanel _rows = new() { Margin = new Thickness(4, 0, 4, 8) };
    readonly StackPanel _syncRows = new() { Margin = new Thickness(4, 0, 4, 8) };
    readonly Grid _grid = new();
    readonly RowDefinition _favRow = new();
    readonly RowDefinition _syncRow = new();
    readonly GridSplitter _splitter;
    readonly ScrollViewer _syncScroll;
    readonly TextBlock _syncChevron = new() { FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Muted };
    bool _syncing;

    public FavoritesPanel(AppConfig cfg)
    {
        _cfg = cfg;

        // Dwa okienka jedno nad drugim: Ulubione (nagłówek zawsze widoczny) | zielona belka | Synchronizacja (zwijana).
        _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        _grid.RowDefinitions.Add(_favRow);
        _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        _grid.RowDefinitions.Add(_syncRow);

        // Zielona belka nad „Ulubione” jak nad „Synchronizacja” (tu tylko ozdobna, nic nie przesuwa).
        // Nagłówek: po prawej „nowa grupa”, „zwiń wszystkie”, „rozwiń wszystkie” (jak w „Miejscach”).
        var favLine = new DockPanel();
        foreach (var icon in new[]
                 {
                     Sidebar.HeaderIcon(Look.Sym.ExpandAll, L.T("Rozwiń wszystkie grupy"), () => SetAllGroups(false)),
                     Sidebar.HeaderIcon(Look.Sym.CollapseAll, L.T("Zwiń wszystkie grupy"), () => SetAllGroups(true)),
                     Sidebar.HeaderIcon(Look.Sym.FolderAdd, L.T("Nowa grupa…"), () => _ = NewFavGroup("")),
                 })
        {
            DockPanel.SetDock(icon, Dock.Right);
            favLine.Children.Add(icon);
        }
        favLine.Children.Add(Look.Text(L.T("Ulubione"), 13, bold: true, muted: true));
        var favHeader = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(12, 6, 8, 4),
            Child = favLine,
        };
        favHeader.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(favHeader).Properties.IsRightButtonPressed) return;
            e.Handled = true;
            var cm = new ContextMenu();
            var mi = new MenuItem { Header = L.T("Nowa grupa…") };
            mi.Click += (_, _) => _ = NewFavGroup("");
            cm.Items.Add(mi);
            cm.Open(favHeader);
        };
        AttachDrop(favHeader, "", HeaderDrop);
        var favTop = new StackPanel();
        favTop.Children.Add(new Border { Height = 5, Margin = new Thickness(6, 6, 6, 0), CornerRadius = new CornerRadius(2), Background = Look.Accent });
        favTop.Children.Add(favHeader);
        _grid.Children.Add(favTop);

        // Całe pole listy przyjmuje upuszczenie, nie tylko napis pod nią (wiersze obsługują swoje same).
        var scroll = new Border { Background = Brushes.Transparent, Child = new ScrollViewer { Content = _rows } };
        AttachDrop(scroll, "", EndDrop);
        Grid.SetRow(scroll, 1);
        _grid.Children.Add(scroll);

        _splitter = new GridSplitter
        {
            Height = 5,
            MinHeight = 5,
            ResizeDirection = GridResizeDirection.Rows,
            Background = Look.Accent,
            Margin = new Thickness(6, 2),
            CornerRadius = new CornerRadius(2),
        };
        ToolTip.SetTip(_splitter, L.T("Przeciągnij, żeby zmienić podział"));
        _splitter.DragCompleted += (_, _) =>
        {
            double total = _favRow.ActualHeight + _syncRow.ActualHeight;
            if (total <= 0) return;
            _cfg.SyncPaneRatio = Math.Clamp(_syncRow.ActualHeight / total, 0.15, 0.85);
            ApplySyncLayout();
            ConfigChanged?.Invoke();
        };
        Grid.SetRow(_splitter, 2);
        _grid.Children.Add(_splitter);

        _syncScroll = new ScrollViewer { Content = _syncRows };
        var syncBlock = new DockPanel();
        var syncHeader = BuildSyncHeader();
        DockPanel.SetDock(syncHeader, Dock.Top);
        syncBlock.Children.Add(syncHeader);
        syncBlock.Children.Add(_syncScroll);
        Grid.SetRow(syncBlock, 3);
        _grid.Children.Add(syncBlock);

        Content = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Look.Stroke,
            Background = Look.Card,
            Margin = new Thickness(3),
            Child = _grid,
        };
        ApplySyncLayout();
        // Przebudowa odłożona na czas kliknięcia (patrz Refresh) - wykonaj ją, gdy kliknięcie zostało obsłużone.
        AddHandler(PointerPressedEvent, (_, e) => _pointerDown = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed,
            Avalonia.Interactivity.RoutingStrategies.Tunnel); // też przyciski (▶), nie tylko wiersze
        AddHandler(PointerReleasedEvent, (_, _) =>
        {
            _pointerDown = false;
            if (!_rebuildAfterClick) return;
            _rebuildAfterClick = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        // Skrypt uruchomiony bez terminala ruszył albo się skończył: znacznik „działa” i „Zatrzymaj” w menu.
        AttachedToVisualTree += (_, _) => SharedSettingsUi.Applied += Rebuild; // ulubione z drugiego komputera
        DetachedFromVisualTree += (_, _) => SharedSettingsUi.Applied -= Rebuild;
        AttachedToVisualTree += (_, _) => ScriptRunner.Changed += OnRunningChanged;
        DetachedFromVisualTree += (_, _) => ScriptRunner.Changed -= OnRunningChanged;
        // Spóźniona albo zmieniona odpowiedź dysku (plik na wolnym udziale).
        AttachedToVisualTree += (_, _) =>
        {
            FavoriteProbe.Shared.Changed += OnDiskChanged;
            Kinds.Changed += OnDiskChanged;
            OnRunningChanged();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            FavoriteProbe.Shared.Changed -= OnDiskChanged;
            Kinds.Changed -= OnDiskChanged;
        };
        Rebuild();
    }

    /// <summary>Czy plik da się uruchomić (czyta nagłówek) - w tle, jak reszta pytań o dysk przy rysowaniu.</summary>
    static readonly DiskProbe<RunKind> Kinds = new(RunKind.None, RunKind.None);

    static RunKind DrawnKind(string? path) => path == null ? RunKind.None : Kinds.Get(path, () => KindOf(path));

    void OnDiskChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_pointerDown) _rebuildAfterClick = true;
        else Rebuild();
    });

    void OnRunningChanged() => RefreshStatus();

    /// <summary>Stan wierszy (np. wynik synchronizacji) mógł się zmienić: przebudowa, ale nie pod trwającym kliknięciem.</summary>
    public void RefreshStatus()
    {
        if (Signature() == _signature) return;
        if (_pointerDown) _rebuildAfterClick = true;
        else Rebuild();
    }

    /// <summary>Rozwinięta: podział według belki. Zwinięta: tylko nagłówek „Synchronizacja” na dole panelu.</summary>
    void ApplySyncLayout()
    {
        bool open = !_cfg.SyncCollapsed;
        _favRow.Height = new GridLength(open ? 1 - _cfg.SyncPaneRatio : 1, GridUnitType.Star);
        _syncRow.Height = open ? new GridLength(_cfg.SyncPaneRatio, GridUnitType.Star) : GridLength.Auto;
        _splitter.IsVisible = open;
        _syncScroll.IsVisible = open;
        _syncChevron.Text = open ? "▾" : "▸";
    }

    bool _rebuildAfterClick;
    bool _pointerDown;

    // ---------------------------------------------------------- przypinanie

    public bool IsFavorite(string path) => FavoritesStore.IsFavorite(_cfg, path);

    /// <summary>Przypina pliki (foldery pomija). Zwraca dodane.</summary>
    public List<string> Add(IEnumerable<string> paths)
    {
        var added = paths.Where(p => FavoritesStore.Add(_cfg, p)).ToList();
        if (added.Count > 0)
        {
            Rebuild();
            ConfigChanged?.Invoke();
        }
        return added;
    }

    public Task<bool> Remove(string path) => FavoritesStore.Find(_cfg, path) is { } fav ? Remove(fav) : Task.FromResult(false);

    async Task<bool> Remove(FavoriteFile fav)
    {
        // Oryginału już nie ma: kopia to jedyne, co zostało z pliku - jak przy odznaczeniu „Zachowaj kopię”, najpierw pytanie.
        if (FavoritesStore.SourceOf(fav) == FavoriteSource.Backup && TopLevel.GetTopLevel(this) is Window w &&
            !await Dialogs.Confirm(w, L.T("Kopia zapasowa"), L.T($"Oryginał już nie istnieje:\n{PathUtil.Printable(fav.Path)}\n\nUsunąć jedyną kopię?"), L.T("Usuń kopię"), L.T("Anuluj")))
            return false;
        FavoritesStore.Remove(_cfg, fav);
        Rebuild();
        ConfigChanged?.Invoke();
        return true;
    }

    /// <summary>Kliknięcie, które aktywuje okno, przychodzi tuż po aktywacji: przebudowa w tej chwili podmieniała wiersze
    /// pod kursorem i pierwsze ▶ po powrocie do programu nic nie robiło. Tyle czekamy, aż kliknięcie się zacznie.</summary>
    internal const int ActivationClickMs = 250;

    /// <summary>Odświeża kopie zapasowe zmienionych plików (w tle) i stan wierszy (np. oryginał zniknął).</summary>
    public async void Refresh(bool windowActivated = false)
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            if (windowActivated) await Task.Delay(ActivationClickMs);
            int copied = _cfg.Favorites.Any(f => f.KeepCopy) ? await Task.Run(() => FavoritesStore.SyncAll(_cfg)) : 0;
            // Przebudowa tylko przy zmianie: Refresh przychodzi przy aktywacji okna, czyli często w trakcie
            // kliknięcia w wiersz - podmiana wierszy między wciśnięciem a puszczeniem gubiła to kliknięcie.
            RefreshStatus();
            if (copied > 0) ConfigChanged?.Invoke();
        }
        finally
        {
            _syncing = false;
        }
    }

    FavoriteFile? _shown;
    readonly Dictionary<FavoriteFile, Border> _favoriteRows = [];

    /// <summary>Pokazuje wpis na liście: rozwija jego grupę, przewija do niego i na chwilę go podświetla.</summary>
    public void Show(FavoriteFile fav)
    {
        FavoritesTree.Expand(_cfg, fav.Group);
        _shown = fav; // podświetla go każda przebudowa, także spóźniona odpowiedź dysku
        Changed();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _favoriteRows.GetValueOrDefault(fav)?.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (_shown != fav) return;
            _shown = null;
            if (_favoriteRows.GetValueOrDefault(fav) is { } row) row.Background = Brushes.Transparent;
        }, TimeSpan.FromSeconds(4));
    }

    // ---------------------------------------------------------- budowanie

    string _signature = "";

    /// <summary>Wszystko, co widać w wierszach - porównywane, żeby nie przebudowywać panelu bez potrzeby.</summary>
    string Signature() => string.Join("\n", _cfg.Favorites.Select(f =>
        $"{f.Path}|{f.Name}|{f.Group}|{f.KeepCopy}|{f.RunInTerminal}|{f.Arguments}|{ScriptRunner.IsRunning(f.Path)}|{FavoriteProbe.Source(f)}|{f.CopiedFromUtc?.Ticks}"))
        + "\n#groups\n" + string.Join("|", _cfg.FavoriteGroups) + "\n#collapsed\n" + string.Join("|", _cfg.FavoriteGroupsCollapsed)
        + "\n#sync\n" + SyncSignature();

    const double Indent = 16;

    public void Rebuild()
    {
        FavoritesTree.Normalize(_cfg);
        SyncTree.Normalize(); // przed podpisem, żeby porządkowanie grup nie wywołało zbędnej przebudowy
        _signature = Signature();
        _rows.Children.Clear();
        _favoriteRows.Clear();

        // Najpierw grupy (z podgrupami i plikami), potem pliki bez grupy - jak foldery przed plikami.
        void AddNode(GroupNode<FavoriteFile> node, int depth)
        {
            foreach (var g in node.Groups)
            {
                bool collapsed = FavoritesTree.IsCollapsed(_cfg, g.Path);
                _rows.Children.Add(MakeGroupRow(g, depth, collapsed));
                if (!collapsed) AddNode(g, depth + 1);
            }
            for (int i = 0; i < node.Items.Count; i++)
                _rows.Children.Add(MakeRow(node.Items[i], node.Path, i + 1 < node.Items.Count ? node.Items[i + 1] : null, depth));
        }
        AddNode(FavoritesTree.Build(_cfg), 0);

        var hint = new Border
        {
            Background = Brushes.Transparent,
            MinHeight = 80,
            Padding = new Thickness(8, 6),
            Child = new TextBlock
            {
                Text = _cfg.Favorites.Count == 0
                    ? L.T("Przeciągnij tu plik albo użyj prawego kliku na pliku → Dodaj do ulubionych. Kliknięcie otwiera plik, a skrypt uruchamia.")
                    : L.T("Przeciągnij tu plik, aby go dodać"),
                FontSize = 11,
                Foreground = Look.Muted,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        AttachDrop(hint, "", EndDrop);
        _rows.Children.Add(hint);

        RebuildSync();
    }

    /// <summary>Wiersz grupy: kliknięcie zwija / rozwija, prawy klik - menu, można go przeciągać i upuszczać na nim.</summary>
    Border MakeGroupRow(GroupNode<FavoriteFile> g, int depth, bool collapsed)
    {
        var dock = new DockPanel();
        var chevron = new TextBlock { Text = collapsed ? "▸" : "▾", FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Muted };
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        var icon = Look.Icon(Look.FolderGeo, Look.Accent);
        icon.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        var count = new TextBlock { Text = g.Total.ToString(), FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Muted };
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(count);
        dock.Children.Add(new TextBlock { Text = g.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + depth * Indent, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(row, L.T($"{g.Path.Replace("/", " › ")}\n{Fmt.Count(g.Total)}\nPrzeciągnij plik albo grupę tutaj, żeby włożyć do grupy"));
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        AttachDrag(row, "g:" + g.Path, () => ToggleGroup(g.Path), () => ShowGroupMenu(row, g, collapsed));
        AttachDrop(row, g.Path, (d, y, h) => GroupDrop(g.Path, d, y, h));
        return row;
    }

    /// <summary>Wciśnięcie + ruch = przeciąganie (własny format), wciśnięcie + puszczenie = kliknięcie, prawy = menu.</summary>
    void AttachDrag(Border row, string payload, Action click, Action menu)
    {
        bool pressed = false;
        Point start = default;
        PointerPressedEventArgs? pressEvent = null;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                menu();
                return;
            }
            pressed = props.IsLeftButtonPressed;
            _pointerDown = pressed;
            start = e.GetPosition(row);
            pressEvent = e;
        };
        row.PointerMoved += async (_, e) =>
        {
            if (!pressed || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || _cfg.Favorites.Count + _cfg.FavoriteGroups.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            pressed = false; // to przeciąganie, nie kliknięcie
            _pointerDown = false;
            // Tylko własny format: upuszczenie ulubionego na panel z folderem nie może przenieść oryginału.
            if (pressEvent == null) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(ReorderFormat, payload));
            try { await DragDrop.DoDragDropAsync(pressEvent, data, DragDropEffects.Move); }
            catch { }
            finally { pressEvent = null; }
        };
        row.PointerReleased += (_, e) =>
        {
            _pointerDown = false;
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            click();
        };
    }

    Border MakeRow(FavoriteFile fav, string group, FavoriteFile? next, int depth)
    {
        var resolved = FavoriteProbe.Resolve(fav, out var source);
        var name = FavoritesStore.DisplayName(fav);
        var item = new FileItem { Name = Path.GetFileName(fav.Path), FullPath = fav.Path };
        var kind = DrawnKind(resolved);
        bool runnable = kind != RunKind.None;

        var dock = new DockPanel();
        var icon = Look.Icon(Look.GeometryFor(item), source == FavoriteSource.Missing ? Look.Muted : Look.BrushFor(item));
        icon.Margin = new Thickness(4, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);

        // Znaczniki od prawej: ▶ (skrypt/program), „kopia” (obrys: kopia zapasowa jest; wypełnienie: oryginał
        // zniknął i otworzy się kopia), „brak”.
        Border Badge(string text, IBrush? fill, IBrush? outline)
        {
            var t = new TextBlock { Text = text, FontSize = 11 };
            var b = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 0),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = fill ?? Brushes.Transparent,
                Child = t,
            };
            if (fill != null) t.Foreground = Look.OnAlert;
            else if (outline != null)
            {
                b.BorderBrush = outline;
                b.BorderThickness = new Thickness(1);
                t.Foreground = outline;
            }
            else t.Foreground = Look.Accent;
            DockPanel.SetDock(b, Dock.Right);
            dock.Children.Add(b);
            return b;
        }

        // Miejsce na ▶ zawsze zajęte (najwyżej niewidoczne), żeby „kopia” i „brak pliku” stały w jednej kolumnie.
        var play = Badge("▶", null, null);
        ((TextBlock)play.Child!).FontSize = 14; // tej samej wielkości co ▶ przy zadaniach synchronizacji
        if (!(runnable && source == FavoriteSource.Original)) play.Opacity = 0;
        bool running = ScriptRunner.IsRunning(fav.Path);
        if (running) ToolTip.SetTip(Badge(L.T("działa"), Look.Accent, null), L.T("Działa w tle. Prawy przycisk → „Zatrzymaj”."));

        switch (source)
        {
            case FavoriteSource.Backup:
                ToolTip.SetTip(Badge(L.T("kopia"), Look.Alert, null), L.T("Oryginał zniknął - otworzy się kopia zapasowa"));
                break;
            case FavoriteSource.Missing:
                Badge(L.T("brak pliku"), Look.Muted, null);
                break;
            default:
                if (fav.KeepCopy) ToolTip.SetTip(Badge(L.T("kopia"), null, Look.Alert), L.T("Zachowana kopia zapasowa (odświeżana po zmianie pliku)"));
                break;
        }
        dock.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + depth * Indent, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (source == FavoriteSource.Missing) row.Opacity = 0.55;
        ToolTip.SetTip(row, source switch
        {
            FavoriteSource.Backup => L.T($"{fav.Path}\nOryginał zniknął - otworzy się kopia zapasowa z {fav.CopiedFromUtc?.ToLocalTime():g}"),
            FavoriteSource.Missing => fav.KeepCopy ? L.T($"{fav.Path}\nPlik niedostępny, brak też kopii") : L.T($"{fav.Path}\nPlik niedostępny"),
            _ => fav.Path + (runnable ? (UseTerminal(fav, kind) ? L.T("\nKliknięcie uruchamia w terminalu") : L.T("\nKliknięcie uruchamia")) : "")
                 + (runnable && !string.IsNullOrWhiteSpace(fav.Arguments) ? L.T($"\nArgumenty: {fav.Arguments}") : "")
                 + (fav.KeepCopy ? L.T("\nMa kopię zapasową") : ""),
        });
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;

        AttachDrag(row, "f:" + _cfg.Favorites.IndexOf(fav), () => Open(fav), () => ShowMenu(row, fav));
        AttachDrop(row, group, (d, y, h) => ItemDrop(fav, group, next, d, y, h));
        if (fav == _shown) row.Background = Look.AccentSoft;
        _favoriteRows[fav] = row;
        return row;
    }

    /// <summary>
    /// Tylko wewnątrz aplikacji - inne programy nie widzą przeciąganego ulubionego jako pliku.
    /// "f:indeks" (plik w _cfg.Favorites) albo "g:ścieżka grupy".
    /// </summary>
    static readonly DataFormat<string> ReorderFormat = DataFormat.CreateInProcessFormat<string>("explorer3000-favorite-drag");

    // ---------------------------------------------------------- otwieranie

    /// <summary>Ulubiony plik wybrany w palecie poleceń: to samo co kliknięcie go w panelu.</summary>
    public void OpenFavorite(string path)
    {
        if (App.Config.Favorites.FirstOrDefault(f => f.Path == path) is { } fav) Open(fav);
    }

    async void Open(FavoriteFile fav, bool? terminal = null)
    {
        var path = FavoritesStore.Resolve(fav, out var source);
        if (path == null)
        {
            App.Ops.Warn(L.T($"Plik jest niedostępny:\n{fav.Path}") + (fav.KeepCopy ? L.T("\n\nKopii zapasowej też nie ma.") : ""));
            return;
        }
        var dir = source == FavoriteSource.Original ? Path.GetDirectoryName(path) : Path.GetDirectoryName(fav.Path);
        if (dir == null || !Directory.Exists(dir)) dir = KnownPaths.Profile;

        var name = FavoritesStore.DisplayName(fav);
        if (NeedsPermission(path) && !_opensAsText.Contains(path) && !await AskForPermission(path, name)) return;
        var kind = KindOf(path);
        bool run = kind != RunKind.None;
        bool ok = true;
        if (!run && _opensAsText.Contains(path))
            _ = Editors.EditAsync(path);
        else if (!run)
            _ = OpenWith.OpenAsync(path); // brak programu dla typu - „Otwórz za pomocą” zamiast ciszy
        else
        {
            // Argumenty jako lista (bez powłoki); program, terminal i skrypt działają niezależnie od Explorer3000.
            if (!ScriptLaunch.TrySplitArgs(fav.Arguments, out var args, out var argError))
            {
                App.Ops.Warn(L.T($"Nieprawidłowe argumenty „{name}”:\n{argError}"));
                return;
            }
            if (!await AdminMode.ConfirmRun(DialogOwner, name, [CustomCommand.Preview(path, fav.Arguments ?? "")])) return;
            var command = new List<string> { path };
            command.AddRange(args);
            if (terminal ?? UseTerminal(fav, kind))
            {
                if (Desktop.RunInTerminal(command, dir, name) is { } problem)
                {
                    App.Ops.Warn(L.T($"Nie udało się uruchomić:\n{path}\n\n{problem}"));
                    return;
                }
            }
            else
            {
                try
                {
                    // Skrypt: powiadomienie po każdym zakończeniu; program z oknem: tylko przy błędzie.
                    ScriptRunner.Start(fav.Path, name, command, dir, notifySuccess: kind == RunKind.Script);
                }
                catch (Exception ex)
                {
                    App.Ops.Warn(L.T($"Nie udało się uruchomić:\n{path}\n\n{ex.Message}"));
                    return;
                }
            }
        }

        if (!ok) App.Ops.Warn(L.T($"Nie udało się otworzyć:\n{path}"));
        else if (source == FavoriteSource.Backup)
            App.Ops.Status(run ? L.T($"Uruchomiono kopię zapasową: {name} (oryginał zniknął)") : L.T($"Otwarto kopię zapasową: {name} (oryginał zniknął)"));
        else App.Ops.Status(run ? L.T($"Uruchomiono: {name}") : L.T($"Otwarto: {name}"));
    }

    /// <summary>Skrypty, przy których wybrano „Otwórz w edytorze”: do końca działania programu bez ponownego pytania.</summary>
    readonly HashSet<string> _opensAsText = [];

    /// <summary>Skrypt albo program, któremu brakuje tylko prawa wykonywania.</summary>
    static bool NeedsPermission(string path) => Executables.Detect(path) != ExecKind.None && !Executables.IsExecutable(path);

    /// <summary>Kliknięcie skryptu bez prawa wykonywania wyglądało jak brak reakcji albo pytało o program do otwarcia.</summary>
    /// <returns>Czy otwierać dalej; false = rezygnacja albo prawa nie dało się nadać.</returns>
    async Task<bool> AskForPermission(string path, string name)
    {
        if (DialogOwner is not { } owner) return true;
        bool script = Executables.Detect(path) == ExecKind.Script; // programu nie ma po co otwierać w edytorze
        string[] buttons = script ? [L.T("Nadaj prawo i uruchom"), L.T("Otwórz w edytorze"), L.T("Anuluj")] : [L.T("Nadaj prawo i uruchom"), L.T("Anuluj")];
        int choice = await Dialogs.Choose(owner, L.T("Brak prawa wykonywania"),
            L.T($"„{name}” to skrypt albo program, ale system nie pozwala go uruchomić, bo plik nie ma prawa wykonywania.\n\nNadać to prawo i uruchomić? Rób to tylko z plikami z zaufanego źródła."),
            buttons);
        if (choice != 0)
        {
            if (!script || choice != 1) return false;
            _opensAsText.Add(path);
            return true;
        }
        try { Executables.MakeExecutable(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Ops.Warn(L.T($"Nie udało się nadać prawa wykonywania:\n{ex.Message}"));
            return false;
        }
        Rebuild(); // przy wpisie pojawia się ▶
        if (Executables.IsExecutable(path)) return true;
        App.Ops.Warn(L.T($"Ten dysk nie zapisuje prawa wykonywania, więc pliku nie da się stąd uruchomić:\n{path}")); // np. NTFS z fmask
        return false;
    }

    enum RunKind { None, Script, Program }

    /// <summary>Skrypt domyślnie w terminalu (widać wynik, np. serwer dev), program bez. Można to zmienić dla pliku.</summary>
    static bool UseTerminal(FavoriteFile fav, RunKind kind) => fav.RunInTerminal ?? kind == RunKind.Script;


    /// <summary>
    /// Uruchamiamy tylko prawdziwe programy: prawo wykonywania + nagłówek #! albo ELF. Na dyskach FAT/NTFS
    /// wszystkie pliki mają bit x, a PDF ma się otworzyć, nie uruchomić.
    /// </summary>
    static RunKind KindOf(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows() || !File.Exists(path)) return RunKind.None;
            if ((File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0) return RunKind.None;
            Span<byte> head = stackalloc byte[4];
            using var fs = File.OpenRead(path);
            int n = fs.Read(head);
            if (n >= 2 && head[0] == '#' && head[1] == '!') return RunKind.Script;
            if (n >= 4 && head[0] == 0x7F && head[1] == 'E' && head[2] == 'L' && head[3] == 'F') return RunKind.Program;
            return RunKind.None;
        }
        catch
        {
            return RunKind.None;
        }
    }

    // ---------------------------------------------------------- menu

    void ShowMenu(Control anchor, FavoriteFile fav)
    {
        var cm = new ContextMenu();
        MenuItem Add(string header, Action action, bool enabled = true, bool? isChecked = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (isChecked is bool c)
            {
                mi.ToggleType = MenuItemToggleType.CheckBox;
                mi.IsChecked = c;
            }
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
            return mi;
        }
        var resolved = FavoriteProbe.Resolve(fav, out var source);
        var kind = DrawnKind(resolved);
        bool runnable = kind != RunKind.None;
        bool terminal = UseTerminal(fav, kind);

        Add(runnable ? (terminal ? L.T("Uruchom w terminalu") : L.T("Uruchom")) : L.T("Otwórz"), () => Open(fav), source != FavoriteSource.Missing);
        if (runnable)
            Add(terminal ? L.T("Uruchom bez terminala") : L.T("Uruchom w terminalu"), () => Open(fav, terminal: !terminal));
        else if (resolved != null && _opensAsText.Contains(resolved))
            Add(L.T("Nadaj prawo i uruchom…"), () =>
            {
                _opensAsText.Remove(resolved);
                Open(fav);
            });
        if (ScriptRunner.IsRunning(fav.Path))
            Add(L.T("Zatrzymaj"), () =>
            {
                var key = fav.Path;
                _ = Task.Run(() => ScriptRunner.Stop(key));
            });
        Add(L.T("Pokaż w folderze"), () => ShowInFolderRequested?.Invoke(fav.Path), FolderProbe.Exists(Path.GetDirectoryName(fav.Path)));
        if (source == FavoriteSource.Backup && resolved != null)
            Add(L.T("Pokaż kopię zapasową"), () => ShowInFolderRequested?.Invoke(resolved));

        cm.Items.Add(new Separator());
        Add(L.T("Zachowaj kopię"), () => ToggleCopy(fav), fav.KeepCopy || source == FavoriteSource.Original, fav.KeepCopy);
        if (runnable)
            Add(L.T("Uruchamiaj w terminalu"), () =>
            {
                // Zapamiętujemy tylko odstępstwo od zachowania domyślnego dla tego rodzaju pliku.
                bool want = !terminal;
                fav.RunInTerminal = want == (kind == RunKind.Script) ? null : want;
                Rebuild();
                ConfigChanged?.Invoke();
            }, isChecked: terminal);
        if (runnable) Add(L.T("Argumenty…"), () => EditArguments(fav));
        Add(L.T("Zmień nazwę wyświetlaną…"), () => Rename(fav));
        Add(L.T("Przesuń wyżej"), () => MoveWithin(fav, -1), FavoritesTree.CanMoveWithinGroup(_cfg, fav, -1));
        Add(L.T("Przesuń niżej"), () => MoveWithin(fav, +1), FavoritesTree.CanMoveWithinGroup(_cfg, fav, +1));
        cm.Items.Add(MoveToGroupMenu(fav));
        cm.Items.Add(new Separator());
        Add(fav.KeepCopy ? L.T("Usuń z ulubionych (i kopię)") : L.T("Usuń z ulubionych"), () => _ = Remove(fav));
        cm.Open(anchor);
    }

    async void ToggleCopy(FavoriteFile fav)
    {
        bool keep = !fav.KeepCopy;
        if (!keep && FavoritesStore.SourceOf(fav) == FavoriteSource.Backup && TopLevel.GetTopLevel(this) is Window w &&
            !await Dialogs.Confirm(w, L.T("Kopia zapasowa"), L.T($"Oryginał już nie istnieje:\n{PathUtil.Printable(fav.Path)}\n\nUsunąć jedyną kopię?"), L.T("Usuń kopię"), L.T("Anuluj")))
            return;
        try
        {
            await Task.Run(() => FavoritesStore.SetKeepCopy(fav, keep));
            App.Ops.Status(keep ? L.T($"Zachowano kopię: {FavoritesStore.DisplayName(fav)}") : L.T($"Usunięto kopię: {FavoritesStore.DisplayName(fav)}"));
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie udało się zrobić kopii:\n{ex.Message}"));
        }
        Rebuild();
        ConfigChanged?.Invoke();
    }

    async void Rename(FavoriteFile fav)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var fileName = Path.GetFileName(fav.Path);
        var name = (await Dialogs.Input(w, L.T("Nazwa w ulubionych"), L.T("Nazwa wyświetlana (puste = nazwa pliku):"), FavoritesStore.DisplayName(fav)))?.Trim();
        if (name == null) return;
        fav.Name = name.Length == 0 || name == fileName ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Argumenty skryptu / programu: jeden wiersz, dzielony jak w powłoce, ale bez niej (zmienne, * i ; to zwykły tekst).</summary>
    async void EditArguments(FavoriteFile fav)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var text = fav.Arguments ?? "";
        while (true)
        {
            var input = await Dialogs.Input(w, L.T("Argumenty"),
                L.T($"Argumenty dla „{FavoritesStore.DisplayName(fav)}” (oddzielone spacjami, z odstępem w cudzysłowie: \"a b\" albo 'a b'):"), text);
            if (input == null) return;
            text = input.Trim();
            if (ScriptLaunch.TrySplitArgs(text, out _, out var error)) break;
            if (!await Dialogs.Confirm(w, L.T("Argumenty"), error!, L.T("Popraw"), L.T("Anuluj"))) return;
        }
        fav.Arguments = text.Length == 0 ? null : text;
        Changed();
    }

    void MoveWithin(FavoriteFile fav, int delta)
    {
        if (!FavoritesTree.MoveWithinGroup(_cfg, fav, delta)) return;
        Changed();
    }

    void Changed()
    {
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>„Przenieś do grupy ▸” z listą wszystkich grup (wcięte jak w drzewie) i „Bez grupy”.</summary>
    MenuItem MoveToGroupMenu(FavoriteFile fav)
    {
        var parent = new MenuItem { Header = L.T("Przenieś do grupy") };
        void Item(string header, string group)
        {
            // TextBlock, nie tekst: „_” w nazwie grupy nie może zostać skrótem klawiszowym.
            var mi = new MenuItem
            {
                Header = new TextBlock { Text = header, Margin = new Thickness(12 * group.Count(c => c == '/'), 0, 0, 0) },
                IsEnabled = !fav.Group.Equals(group, StringComparison.OrdinalIgnoreCase),
            };
            mi.Click += (_, _) =>
            {
                if (FavoritesTree.MoveItem(_cfg, fav, group)) Changed();
            };
            parent.Items.Add(mi);
        }
        Item(L.T("Bez grupy"), "");
        if (_cfg.FavoriteGroups.Count > 0) parent.Items.Add(new Separator());
        foreach (var g in _cfg.FavoriteGroups)
            Item(FavoritesTree.LeafOf(g), g);
        var create = new MenuItem { Header = L.T("Nowa grupa…") };
        create.Click += async (_, _) =>
        {
            if (await NewFavGroup("") is string g && FavoritesTree.MoveItem(_cfg, fav, g)) Changed();
        };
        parent.Items.Add(new Separator());
        parent.Items.Add(create);
        return parent;
    }

    void ShowGroupMenu(Control anchor, GroupNode<FavoriteFile> g, bool collapsed)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(collapsed ? L.T("Rozwiń") : L.T("Zwiń"), () => ToggleGroup(g.Path));
        Add(L.T("Nowa podgrupa…"), () => _ = NewFavGroup(g.Path));
        Add(L.T("Zmień nazwę…"), () => RenameFavGroup(g.Path));
        cm.Items.Add(new Separator());
        Add(g.Total > 0 ? L.T("Usuń grupę (zawartość zostaje w ulubionych)") : L.T("Usuń grupę"), () => DeleteFavGroup(g.Path));
        cm.Open(anchor);
    }

    void ToggleGroup(string path)
    {
        FavoritesTree.SetCollapsed(_cfg, path, !FavoritesTree.IsCollapsed(_cfg, path));
        Changed();
    }

    void SetAllGroups(bool collapsed)
    {
        FavoritesTree.SetAllCollapsed(_cfg, collapsed);
        Changed();
    }

    /// <summary>Pyta o nazwę i tworzy grupę w <paramref name="parent"/>; zwraca jej ścieżkę albo null.</summary>
    async Task<string?> NewFavGroup(string parent)
    {
        var name = await AskGroupName(parent.Length == 0 ? L.T("Nowa grupa") : L.T("Nowa podgrupa"), "");
        if (name == null) return null;
        var path = parent.Length == 0 ? name : parent + "/" + name;
        if (!FavoritesTree.AddGroup(_cfg, path))
        {
            App.Ops.Warn(L.T($"Grupa „{name}” już tu jest."));
            return null;
        }
        if (parent.Length > 0) FavoritesTree.SetCollapsed(_cfg, parent, false);
        Changed();
        return _cfg.FavoriteGroups.FirstOrDefault(x => x.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    async void RenameFavGroup(string path)
    {
        var name = await AskGroupName(L.T("Nazwa grupy"), FavoritesTree.LeafOf(path));
        if (name == null || name == FavoritesTree.LeafOf(path)) return;
        var parent = FavoritesTree.ParentOf(path);
        var to = parent.Length == 0 ? name : parent + "/" + name;
        bool exists = !to.Equals(path, StringComparison.OrdinalIgnoreCase) &&
                      _cfg.FavoriteGroups.Contains(to, StringComparer.OrdinalIgnoreCase);
        if (exists && (TopLevel.GetTopLevel(this) is not Window w ||
                       !await Dialogs.Confirm(w, L.T("Ulubione"), L.T($"Grupa „{name}” już tu jest. Połączyć obie grupy?"), L.T("Połącz grupy"), L.T("Anuluj"))))
            return;
        if (FavoritesTree.RenameGroup(_cfg, path, to)) Changed();
    }

    void DeleteFavGroup(string path)
    {
        FavoritesTree.DeleteGroup(_cfg, path);
        var parent = FavoritesTree.ParentOf(path);
        App.Ops.Status(parent.Length == 0
            ? L.T($"Usunięto grupę „{FavoritesTree.LeafOf(path)}” - jej zawartość jest teraz bez grupy")
            : L.T($"Usunięto grupę „{FavoritesTree.LeafOf(path)}” - jej zawartość przeszła do „{FavoritesTree.LeafOf(parent)}”"));
        Changed();
    }

    /// <summary>Nazwa grupy bez „/” (to separator podgrup); null = anulowano.</summary>
    async Task<string?> AskGroupName(string title, string current)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return null;
        while (true)
        {
            var name = (await Dialogs.Input(w, title, L.T("Nazwa grupy:"), current))?.Trim();
            if (string.IsNullOrEmpty(name)) return null;
            if (!name.Contains('/') && !name.Contains('\\')) return name;
            await Dialogs.Info(w, "Explorer3000", L.T("Nazwa grupy nie może zawierać znaków / ani \\.\nPodgrupę zrobisz z menu grupy albo przeciągając grupę na grupę."));
            current = name.Replace("/", " ").Replace("\\", " ");
        }
    }

    // ---------------------------------------------------------- upuszczanie

    enum DropMark { Above, Below, Inside }

    /// <summary>Co zrobi upuszczenie przeciąganego wiersza: znacznik (kreska nad / pod, podświetlenie) i akcja.</summary>
    sealed record DropPlan(DropMark Mark, Func<bool> Apply, string Status);

    /// <summary>Przeciągany wiersz: plik albo grupa (dokładnie jedno nie-null).</summary>
    readonly record struct Dragged(FavoriteFile? Item, string? Group);

    Dragged? ParseDrag(string payload)
    {
        if (payload.StartsWith("f:") && int.TryParse(payload[2..], out var i) && i >= 0 && i < _cfg.Favorites.Count)
            return new Dragged(_cfg.Favorites[i], null);
        if (payload.StartsWith("g:") && payload.Length > 2) return new Dragged(null, payload[2..]);
        return null;
    }

    static string GroupLabel(string group) => group.Length == 0 ? L.T("bez grupy") : L.T($"do „{FavoritesTree.LeafOf(group)}”");

    // Całe zdania (nie „Przenieś ” + etykieta grupy), żeby dało się je przetłumaczyć.
    static string MoveLabel(string group) => group.Length == 0 ? L.T("Przenieś bez grupy") : L.T($"Przenieś do „{FavoritesTree.LeafOf(group)}”");
    static string MoveGroupLabel(string group) => group.Length == 0 ? L.T("Przenieś grupę bez grupy") : L.T($"Przenieś grupę do „{FavoritesTree.LeafOf(group)}”");
    static string SubgroupLabel(string group) => group.Length == 0 ? L.T("Zrób podgrupę bez grupy") : L.T($"Zrób podgrupę do „{FavoritesTree.LeafOf(group)}”");

    /// <summary>Na pliku: inny plik staje przed nim (górna połowa) albo za nim (dolna); grupa idzie do grupy tego pliku.</summary>
    DropPlan? ItemDrop(FavoriteFile fav, string group, FavoriteFile? next, Dragged d, double y, double h)
    {
        if (d.Item is { } it)
        {
            if (ReferenceEquals(it, fav)) return null;
            bool below = y > h / 2;
            var before = below ? next : fav;
            if (ReferenceEquals(before, it)) return null; // już tam jest
            return new DropPlan(below ? DropMark.Below : DropMark.Above, () => FavoritesTree.MoveItem(_cfg, it, group, before),
                MoveLabel(group));
        }
        if (d.Group is { } g && group.Length > 0 && FavoritesTree.CanPlaceGroupInto(g, group) &&
            !FavoritesTree.ParentOf(g).Equals(group, StringComparison.OrdinalIgnoreCase))
            return new DropPlan(DropMark.Inside, () => FavoritesTree.PlaceGroupInto(_cfg, g, group), MoveGroupLabel(group));
        return null;
    }

    /// <summary>Na grupie: plik do środka; grupa przed (górne 30%), za (dolne 30%) albo do środka jako podgrupa.</summary>
    DropPlan? GroupDrop(string path, Dragged d, double y, double h)
    {
        if (d.Item is { } it)
            return new DropPlan(DropMark.Inside, () => FavoritesTree.MoveItem(_cfg, it, path), MoveLabel(path));
        if (d.Group is not { } g || g.Equals(path, StringComparison.OrdinalIgnoreCase)) return null;
        if (y < h * 0.3 && FavoritesTree.CanPlaceGroup(g, path))
            return new DropPlan(DropMark.Above, () => FavoritesTree.PlaceGroup(_cfg, g, path, after: false), L.T("Przestaw grupę"));
        if (y > h * 0.7 && FavoritesTree.CanPlaceGroup(g, path))
            return new DropPlan(DropMark.Below, () => FavoritesTree.PlaceGroup(_cfg, g, path, after: true), L.T("Przestaw grupę"));
        if (FavoritesTree.CanPlaceGroupInto(g, path))
            return new DropPlan(DropMark.Inside, () => FavoritesTree.PlaceGroupInto(_cfg, g, path), SubgroupLabel(path));
        return null;
    }

    /// <summary>Na nagłówku „Ulubione”: plik na początek listy bez grupy, grupa na początek najwyższego poziomu.</summary>
    DropPlan? HeaderDrop(Dragged d, double y, double h)
    {
        if (d.Item is { } it)
        {
            var first = _cfg.Favorites.FirstOrDefault(f => f.Group.Length == 0);
            if (ReferenceEquals(first, it)) return null;
            return new DropPlan(DropMark.Inside, () => FavoritesTree.MoveItem(_cfg, it, "", first), L.T("Przenieś na początek (bez grupy)"));
        }
        if (d.Group is { } g)
        {
            var first = _cfg.FavoriteGroups.FirstOrDefault(x => !x.Contains('/'));
            if (first == null || first.Equals(g, StringComparison.OrdinalIgnoreCase)) return null;
            return new DropPlan(DropMark.Inside, () => FavoritesTree.PlaceGroup(_cfg, g, first, after: false), L.T("Przenieś grupę na początek"));
        }
        return null;
    }

    /// <summary>Pole pod listą: plik na koniec listy bez grupy, grupa na koniec najwyższego poziomu.</summary>
    DropPlan? EndDrop(Dragged d, double y, double h)
    {
        if (d.Item is { } it)
            return new DropPlan(DropMark.Inside, () => FavoritesTree.MoveItem(_cfg, it, ""), L.T("Przenieś na koniec (bez grupy)"));
        if (d.Group is { } g && FavoritesTree.CanPlaceGroupInto(g, ""))
            return new DropPlan(DropMark.Inside, () => FavoritesTree.PlaceGroupInto(_cfg, g, ""), L.T("Przenieś grupę na najwyższy poziom"));
        return null;
    }

    /// <summary>
    /// Upuszczony plik zostaje dodany do ulubionych w grupie <paramref name="fileGroup"/> (sam plik nie jest ruszany).
    /// Przeciągnięty wiersz panelu robi to, co mówi <paramref name="plan"/> - kreska albo podświetlenie pokazuje gdzie.
    /// </summary>
    void AttachDrop(Border zone, string fileGroup, Func<Dragged, double, double, DropPlan?> plan)
    {
        DragDrop.SetAllowDrop(zone, true);
        var basePadding = zone.Padding;

        static bool IsReorder(DragEventArgs e) => e.DataTransfer.TryGetValue(ReorderFormat) != null;
        DropPlan? PlanFor(DragEventArgs e) =>
            e.DataTransfer.TryGetValue(ReorderFormat) is { } s && ParseDrag(s) is { } d
                ? plan(d, e.GetPosition(zone).Y, zone.Bounds.Height)
                : null;

        void ShowMark(DropMark mark)
        {
            if (mark == DropMark.Inside)
            {
                zone.BorderThickness = new Thickness(0);
                zone.Padding = basePadding;
                zone.Background = Look.AccentSoft;
                return;
            }
            // Kreska nad albo pod wierszem (bez skoku układu).
            bool up = mark == DropMark.Above;
            zone.Background = Brushes.Transparent;
            zone.BorderBrush = Look.Accent;
            zone.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
            zone.Padding = up
                ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
        }

        void HideMark()
        {
            zone.BorderThickness = new Thickness(0);
            zone.Padding = basePadding;
            zone.Background = Brushes.Transparent;
        }

        // Przestawianie. Zdarzenia przeciągania w Avalonii tylko się wynurzają (bez tunelowania), więc te
        // procedury są dodane przed tymi od dodawania plików i oznaczają zdarzenie jako obsłużone.
        void ReorderOver(object? sender, DragEventArgs e)
        {
            if (!IsReorder(e)) return;
            e.Handled = true;
            var p = PlanFor(e);
            e.DragEffects = p != null ? DragDropEffects.Move : DragDropEffects.None;
            if (p != null)
            {
                ShowMark(p.Mark);
                App.Ops.Status(p.Status);
            }
            else HideMark();
        }
        zone.AddHandler(DragDrop.DragEnterEvent, ReorderOver);
        zone.AddHandler(DragDrop.DragOverEvent, ReorderOver);
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideMark());
        zone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (!IsReorder(e)) return;
            e.Handled = true;
            HideMark();
            var p = PlanFor(e);
            e.DragEffects = p != null ? DragDropEffects.Move : DragDropEffects.None;
            if (p != null)
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (p.Apply()) Changed();
                });
        });

        // Pliki do dodania; gdy wszystkie już są, to one: upuszczenie pokazuje wtedy, gdzie leżą.
        (string[] Files, FavoriteFile? There) Files(DragEventArgs e)
        {
            var paths = FilePane.PathsFrom(e.DataTransfer).Where(File.Exists).ToArray();
            var fresh = paths.Where(p => !IsFavorite(p)).ToArray();
            return fresh.Length > 0 || paths.Length == 0 ? (fresh, null) : (paths, FavoritesStore.Find(_cfg, paths[0]));
        }
        void Over(object? sender, DragEventArgs e)
        {
            if (IsReorder(e)) return; // przestawianie - obsłużone wyżej
            var allowed = e.DragEffects;
            var (files, there) = Files(e);
            e.DragEffects = files.Length > 0 ? ((allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy) : DragDropEffects.None;
            e.Handled = true;
            zone.Background = files.Length > 0 ? Look.AccentSoft : Brushes.Transparent;
            var where = fileGroup.Length == 0 ? "" : $" ({GroupLabel(fileGroup)})";
            if (there != null) App.Ops.Status(FavoritesStore.AlreadyThere(there));
            else if (files.Length > 0) App.Ops.Status((files.Length == 1 ? L.T("Dodaj do ulubionych") : L.T($"Dodaj do ulubionych: {Fmt.Count(files.Length)}")) + where);
        }
        zone.AddHandler(DragDrop.DragEnterEvent, Over);
        zone.AddHandler(DragDrop.DragOverEvent, Over);
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => zone.Background = Brushes.Transparent);
        zone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            zone.Background = Brushes.Transparent;
            var allowed = e.DragEffects;
            var (files, there) = Files(e);
            e.Handled = true;
            if (files.Length == 0) return;
            e.DragEffects = (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            App.Ops.AddFavorites(files);
            if (fileGroup.Length == 0 || there != null) return;
            bool moved = false;
            foreach (var f in files)
                if (FavoritesStore.Find(_cfg, f) is { } fav && fav.Group.Length == 0)
                    moved |= FavoritesTree.MoveItem(_cfg, fav, fileGroup);
            if (moved) Changed();
        });
    }
}
