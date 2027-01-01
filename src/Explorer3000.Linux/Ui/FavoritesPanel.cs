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
        var favLine = new DockPanel();
        var favMore = Pieces.More(ShowFavMenu);
        DockPanel.SetDock(favMore, Dock.Right);
        favLine.Children.Add(favMore);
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
            ShowFavMenu(favHeader);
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
            RebuildPostponed();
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
        RebuildWhenFree();
    });

    void OnRunningChanged() => RefreshStatus();

    /// <summary>Stan wierszy (np. wynik synchronizacji) mógł się zmienić: przebudowa, ale nie pod trwającym kliknięciem.</summary>
    public void RefreshStatus()
    {
        if (Signature() == _signature) return;
        RebuildWhenFree();
    }

    /// <summary>Rozwinięta: podział według belki. Zwinięta: tylko nagłówek „Synchronizacja” na dole panelu.</summary>
    void ApplySyncLayout()
    {
        bool open = !_cfg.SyncCollapsed;
        _favRow.Height = new GridLength(open ? 1 - _cfg.SyncPaneRatio : 1, GridUnitType.Star);
        _syncRow.Height = open ? new GridLength(_cfg.SyncPaneRatio, GridUnitType.Star) : GridLength.Auto;
        // układ: sekcję zwija i rozwija tylko użytkownik (klik w nagłówek, „Dodaj do synchronizacji”), nic nad nagłówkiem się nie przesuwa
        _splitter.IsVisible = open;
        _syncScroll.IsVisible = open; // układ: jak wyżej, klik użytkownika w nagłówek
        _syncChevron.Text = open ? "▾" : "▸"; // układ: znaczek ma stałą szerokość 14
    }

    bool _rebuildLater;
    bool _pointerDown;
    ContextMenu? _menu;

    /// <summary>
    /// Menu jest przypięte do wiersza, więc przebudowa w tle zamknęłaby je razem z nim: prawy klik na pliku, którego oryginał
    /// właśnie zniknął, nic nie pokazywał. Dopóki menu jest otwarte, przebudowa czeka.
    /// </summary>
    void OpenMenu(ContextMenu menu, Control anchor)
    {
        menu.Closed += (_, _) =>
        {
            if (_menu == menu) _menu = null;
            RebuildPostponed();
        };
        if (anchor is Button) menu.Placement = PlacementMode.BottomEdgeAlignedRight; // pod przyciskiem, nie na nim
        menu.Open(anchor);
        if (menu.IsOpen) _menu = menu;
    }

    /// <summary>Przebudowa z tła: nie pod trwającym kliknięciem ani otwartym menu.</summary>
    void RebuildWhenFree()
    {
        if (_pointerDown || _menu != null) _rebuildLater = true;
        else Rebuild();
    }

    /// <summary>Odłożona przebudowa, gdy kliknięcie zostało obsłużone, a menu zamknięte.</summary>
    void RebuildPostponed() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_rebuildLater) RebuildWhenFree();
    });

    /// <summary>„Więcej ▾” i prawy klik w nagłówku „Ulubione”.</summary>
    void ShowFavMenu(Control anchor)
    {
        var cm = new ContextMenu();
        AddGroupActions(cm, _cfg.FavoriteGroups.Count > 0, () => _ = NewFavGroup(""), SetAllGroups);
        OpenMenu(cm, anchor);
    }

    /// <summary>Czynności na grupach, takie same w obu sekcjach panelu.</summary>
    static void AddGroupActions(ContextMenu cm, bool any, Action create, Action<bool> collapseAll)
    {
        void Add(string header, Action action, string? blocked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(L.T("Nowa grupa…"), create);
        Add(L.T("Rozwiń wszystkie grupy"), () => collapseAll(false), any ? null : L.T("nie ma jeszcze grup"));
        Add(L.T("Zwiń wszystkie grupy"), () => collapseAll(true), any ? null : L.T("nie ma jeszcze grup"));
    }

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
        if (TopLevel.GetTopLevel(this) is Window w)
        {
            var name = FavoritesStore.DisplayName(fav);
            if (FavoritesStore.SourceOf(fav) == FavoriteSource.Backup)
            {
                if (!await Dialogs.Confirm(w, L.T("Kopia zapasowa"), L.T($"Oryginał już nie istnieje:\n{PathUtil.Printable(fav.Path)}\n\nUsunąć jedyną kopię?"), L.T("Usuń kopię"), L.T("Anuluj"), danger: true))
                    return false;
            }
            else if (!await Dialogs.Confirm(w, L.T("Ulubione"),
                         fav.KeepCopy ? L.T($"Usunąć „{name}” z ulubionych?\nZniknie wpis na liście i kopia zapasowa. Sam plik zostaje.")
                             : L.T($"Usunąć „{name}” z ulubionych?\nZniknie tylko wpis na liście. Sam plik zostaje."),
                         L.T("Usuń"), L.T("Anuluj")))
                return false;
        }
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

    /// <summary>Jedna wysokość wszystkich wierszy panelu: ▶, ⚠ i ikony z innych czcionek nie podnoszą żadnego z nich.</summary>
    const double RowHeight = 20;

    /// <summary>
    /// Nazwa na całą szerokość wiersza, a przy prawym brzegu to, co akurat ma do pokazania (stan, ▶). Pole nazwy ma zawsze
    /// tę samą wielkość: gdy stan się pojawia, długa nazwa skraca się wcześniej, a nic się nie przesuwa.
    /// </summary>
    static Grid NameLine(TextBlock name, params Control[] right)
    {
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        var side = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        side.Children.AddRange(right);
        side.SizeChanged += (_, e) => name.Padding = new Thickness(0, 0, e.NewSize.Width, 0); // układ: pole nazwy ma stałą wielkość, zmienia się tylko miejsce skrócenia
        var line = new Grid();
        line.Children.Add(name);
        line.Children.Add(side);
        return line;
    }

    public void Rebuild()
    {
        FavoritesTree.Normalize(_cfg);
        SyncTree.Normalize(); // przed podpisem, żeby porządkowanie grup nie wywołało zbędnej przebudowy
        _signature = Signature();
        _rebuildLater = false;
        // układ: lista stałej wielkości przewijana w środku, wiersze mają jedną wysokość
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
        var dock = new DockPanel { Height = RowHeight };
        var chevron = new TextBlock { Text = collapsed ? "▸" : "▾", FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Muted };
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);
        var icon = Look.Icon(Look.FolderGeo, Look.AccentText);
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

        var dock = new DockPanel { Height = RowHeight };
        var icon = Look.Icon(Look.GeometryFor(item), source == FavoriteSource.Missing ? Look.Muted : Look.BrushFor(item));
        // 14 z lewej: miejsce na ▸ grupy, więc plik w grupie stoi o poziom dalej niż jej nazwa.
        icon.Margin = new Thickness(14, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);

        // Przy prawym brzegu ▶ skryptu i stan słowem, tylko gdy jest co powiedzieć: reszta szerokości należy do nazwy.
        var right = new List<Control>();
        var (state, brush, stateTip) = ScriptRunner.IsRunning(fav.Path)
            ? (L.T("działa"), Look.AccentText, L.T("Działa w tle. Prawy przycisk → „Zatrzymaj”."))
            : source switch
            {
                FavoriteSource.Backup => (L.T("tylko kopia"), Look.Held, L.T("Oryginał zniknął - otworzy się kopia zapasowa")),
                FavoriteSource.Missing => (L.T("zniknął"), Look.Held, L.T("Nie ma tego pliku")),
                _ when fav.KeepCopy => (L.T("ma kopię"), Look.Muted, L.T("Zachowana kopia zapasowa (odświeżana po zmianie pliku)")),
                _ => ("", Look.Muted, ""),
            };
        if (state.Length > 0)
        {
            var text = new TextBlock { Text = state, FontSize = 11, Foreground = brush, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(text, stateTip);
            right.Add(text);
        }
        if (runnable && source == FavoriteSource.Original)
            right.Add(new TextBlock
            {
                Text = "▶", FontSize = 14, Width = 18, TextAlignment = TextAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0), Foreground = Look.AccentText, VerticalAlignment = VerticalAlignment.Center,
            });
        var label = new TextBlock { Text = name };
        if (source == FavoriteSource.Missing) label.Foreground = Look.Muted;
        dock.Children.Add(NameLine(label, [.. right]));

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + depth * Indent, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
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
            Fail(L.T($"Plik jest niedostępny:\n{fav.Path}") + (fav.KeepCopy ? L.T("\n\nKopii zapasowej też nie ma.") : "")
                 + "\n\n" + L.T("Jeśli leży na innym dysku, podłącz go i kliknij jeszcze raz. Jeśli go już nie ma, usuń wpis z ulubionych."),
                L.T("Usuń z ulubionych…"), () => _ = Remove(fav));
            return;
        }
        var dir = source == FavoriteSource.Original ? Path.GetDirectoryName(path) : Path.GetDirectoryName(fav.Path);
        if (dir == null || !Directory.Exists(dir)) dir = KnownPaths.Profile;

        var name = FavoritesStore.DisplayName(fav);
        if (NeedsPermission(path) && !_opensAsText.Contains(path) && !await AskForPermission(path, name)) return;
        var kind = KindOf(path);
        bool run = kind != RunKind.None;
        if (!run && _opensAsText.Contains(path))
            _ = Editors.EditAsync(path);
        else if (!run)
            _ = OpenWith.OpenAsync(path); // brak programu dla typu - „Otwórz za pomocą” zamiast ciszy
        else
        {
            // Argumenty jako lista (bez powłoki); program, terminal i skrypt działają niezależnie od Explorer3000.
            if (!ScriptLaunch.TrySplitArgs(fav.Arguments, out var args, out var argError))
            {
                Fail(L.T($"Nieprawidłowe argumenty „{name}”:\n{argError}"), L.T("Popraw argumenty…"), () => EditArguments(fav));
                return;
            }
            if (!await AdminMode.ConfirmRun(DialogOwner, name, [CustomCommand.Preview(path, fav.Arguments ?? "")])) return;
            var command = new List<string> { path };
            command.AddRange(args);
            if (terminal ?? UseTerminal(fav, kind))
            {
                if (Desktop.RunInTerminal(command, dir, name) is { } problem)
                {
                    Fail(L.T($"Nie udało się uruchomić:\n{path}\n\n{problem}"), L.T("Uruchom bez terminala"), () => Open(fav, terminal: false));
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
                    Fail(L.T($"Nie udało się uruchomić:\n{path}\n\n{ex.Message}"), L.T("Spróbuj ponownie"), () => Open(fav, terminal));
                    return;
                }
            }
        }

        if (source == FavoriteSource.Backup)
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
            Fail(L.T($"Nie udało się nadać prawa wykonywania:\n{ex.Message}") + "\n\n" + L.T("Skopiuj plik na dysk tego komputera i uruchom go stamtąd."),
                L.T("Pokaż w folderze"), () => ShowInFolderRequested?.Invoke(path));
            return false;
        }
        Rebuild(); // przy wpisie pojawia się ▶
        if (Executables.IsExecutable(path)) return true;
        Fail(L.T($"Ten dysk nie zapisuje prawa wykonywania, więc pliku nie da się stąd uruchomić:\n{path}") + "\n\n" + L.T("Skopiuj plik na dysk tego komputera i uruchom go stamtąd."),
            L.T("Pokaż w folderze"), () => ShowInFolderRequested?.Invoke(path)); // np. NTFS z fmask
        return false;
    }

    void Fail(string text, string button, Action next) => _ = Sidebar.Problem(this, L.T("Ulubione"), text, button, next);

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
        MenuItem Add(string header, Action action, string? blocked = null, bool? isChecked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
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

        Add(runnable ? (terminal ? L.T("Uruchom w terminalu") : L.T("Uruchom")) : L.T("Otwórz"), () => Open(fav), source != FavoriteSource.Missing ? null : L.T("nie ma tego pliku"));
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
        Add(L.T("Pokaż w folderze"), () => ShowInFolderRequested?.Invoke(fav.Path), FolderProbe.Exists(Path.GetDirectoryName(fav.Path)) ? null : L.T("folder niedostępny"));
        if (source == FavoriteSource.Backup && resolved != null)
            Add(L.T("Pokaż kopię zapasową"), () => ShowInFolderRequested?.Invoke(resolved));

        cm.Items.Add(new Separator());
        Add(L.T("Zachowaj kopię"), () => ToggleCopy(fav), fav.KeepCopy || source == FavoriteSource.Original ? null : L.T("brak oryginału do skopiowania"), fav.KeepCopy);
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
        Add(L.T("Przesuń wyżej"), () => MoveWithin(fav, -1), FavoritesTree.CanMoveWithinGroup(_cfg, fav, -1) ? null : L.T("już pierwszy"));
        Add(L.T("Przesuń niżej"), () => MoveWithin(fav, +1), FavoritesTree.CanMoveWithinGroup(_cfg, fav, +1) ? null : L.T("już ostatni"));
        cm.Items.Add(MoveToGroupMenu(fav));
        cm.Items.Add(new Separator());
        Add(fav.KeepCopy ? L.T("Usuń z ulubionych (i kopię)") : L.T("Usuń z ulubionych"), () => _ = Remove(fav));
        OpenMenu(cm, anchor);
    }

    async void ToggleCopy(FavoriteFile fav)
    {
        bool keep = !fav.KeepCopy;
        if (!keep && FavoritesStore.SourceOf(fav) == FavoriteSource.Backup && TopLevel.GetTopLevel(this) is Window w &&
            !await Dialogs.Confirm(w, L.T("Kopia zapasowa"), L.T($"Oryginał już nie istnieje:\n{PathUtil.Printable(fav.Path)}\n\nUsunąć jedyną kopię?"), L.T("Usuń kopię"), L.T("Anuluj"), danger: true))
            return;
        try
        {
            await Task.Run(() => FavoritesStore.SetKeepCopy(fav, keep));
            App.Ops.Status(keep ? L.T($"Zachowano kopię: {FavoritesStore.DisplayName(fav)}") : L.T($"Usunięto kopię: {FavoritesStore.DisplayName(fav)}"));
        }
        catch (Exception ex)
        {
            Fail(L.T($"Nie udało się zrobić kopii:\n{ex.Message}") + "\n\n" + L.T("Sprawdź, czy na dysku jest miejsce i czy plik da się otworzyć, a potem spróbuj ponownie."),
                L.T("Spróbuj ponownie"), () => ToggleCopy(fav));
        }
        Rebuild();
        ConfigChanged?.Invoke();
    }

    async void Rename(FavoriteFile fav)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var fileName = Path.GetFileName(fav.Path);
        var name = (await Dialogs.Input(w, L.T("Nazwa w ulubionych"), L.T("Nazwa wyświetlana (puste = nazwa pliku):"), FavoritesStore.DisplayName(fav), ok: L.T("Zapisz")))?.Trim();
        if (name == null) return;
        fav.Name = name.Length == 0 || name == fileName ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Argumenty skryptu / programu: jeden wiersz, dzielony jak w powłoce, ale bez niej (zmienne, * i ; to zwykły tekst).</summary>
    async void EditArguments(FavoriteFile fav)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var text = (await Dialogs.Input(w, L.T("Argumenty"),
            L.T($"Argumenty dla „{FavoritesStore.DisplayName(fav)}” (oddzielone spacjami, z odstępem w cudzysłowie: \"a b\" albo 'a b'):"), fav.Arguments ?? "",
            ok: L.T("Zapisz"), check: typed => ScriptLaunch.TrySplitArgs(typed, out _, out var error) ? null : error))?.Trim();
        if (text == null) return;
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
                Header = new TextBlock { Text = fav.Group.Equals(group, StringComparison.OrdinalIgnoreCase) ? "✓ " + header : header, Margin = new Thickness(12 * group.Count(c => c == '/'), 0, 0, 0) },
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
        OpenMenu(cm, anchor);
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
        var name = await AskGroupName(parent.Length == 0 ? L.T("Nowa grupa") : L.T("Nowa podgrupa"), "", text => _cfg.FavoriteGroups.Contains(In(text), StringComparer.OrdinalIgnoreCase));
        if (name == null) return null;
        var path = In(name);
        string In(string leaf) => parent.Length == 0 ? leaf : parent + "/" + leaf;
        if (!FavoritesTree.AddGroup(_cfg, path)) return null;
        if (parent.Length > 0) FavoritesTree.SetCollapsed(_cfg, parent, false);
        Changed();
        return _cfg.FavoriteGroups.FirstOrDefault(x => x.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    async void RenameFavGroup(string path)
    {
        var name = await AskGroupName(L.T("Zmień nazwę grupy"), FavoritesTree.LeafOf(path));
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

    async void DeleteFavGroup(string path)
    {
        if (TopLevel.GetTopLevel(this) is not Window w || !await Dialogs.Confirm(w, L.T("Usuń grupę"),
                L.T($"Usunąć grupę „{FavoritesTree.LeafOf(path)}”?\nZniknie tylko sama grupa. Jej pliki i podgrupy zostaną w ulubionych, poziom wyżej."),
                L.T("Usuń grupę"), L.T("Anuluj"))) return;
        FavoritesTree.DeleteGroup(_cfg, path);
        var parent = FavoritesTree.ParentOf(path);
        App.Ops.Status(parent.Length == 0
            ? L.T($"Usunięto grupę „{FavoritesTree.LeafOf(path)}” - jej zawartość jest teraz bez grupy")
            : L.T($"Usunięto grupę „{FavoritesTree.LeafOf(path)}” - jej zawartość przeszła do „{FavoritesTree.LeafOf(parent)}”"));
        Changed();
    }

    /// <summary>Nazwa grupy bez „/” (to separator podgrup); null = anulowano.</summary>
    async Task<string?> AskGroupName(string title, string current, Func<string, bool>? taken = null)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return null;
        return (await Dialogs.Input(w, title, L.T("Nazwa grupy:"), current, ok: current.Length == 0 ? L.T("Utwórz") : L.T("Zmień nazwę"), check: text => NameRules.Group(text, taken)))?.Trim();
    }

    /// <summary>Niedostępna pozycja menu mówi dlaczego.</summary>
    static string Why(string header, string? blocked) => blocked == null ? header : $"{header} ({blocked})";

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

        static bool IsReorder(DragEventArgs e) => e.DataTransfer.TryGetValue(ReorderFormat) != null;
        DropPlan? PlanFor(DragEventArgs e) =>
            e.DataTransfer.TryGetValue(ReorderFormat) is { } s && ParseDrag(s) is { } d
                ? plan(d, e.GetPosition(zone).Y, zone.Bounds.Height)
                : null;

        void ShowMark(DropMark mark)
        {
            // Kreska nad albo pod wierszem rysuje się na wierzchu, wiersz nie zmienia wielkości.
            Sidebar.DropLine(zone, mark switch { DropMark.Above => 1, DropMark.Below => 2, _ => 0 });
            zone.Background = mark == DropMark.Inside ? Look.AccentSoft : Brushes.Transparent;
        }

        void HideMark()
        {
            Sidebar.DropLine(zone, 0);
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
