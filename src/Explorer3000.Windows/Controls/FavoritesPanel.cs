using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;

namespace Explorer3000.Controls;

/// <summary>
/// Zwijany panel po prawej: przypięte pliki i skrypty otwierane jednym kliknięciem. Domyślnie link do oryginału;
/// z „Zachowaj kopię” plik ma kopię w %APPDATA%\Explorer3000\Ulubione, pokazywaną, gdy oryginał zniknie.
/// </summary>
public sealed partial class FavoritesPanel : UserControl
{
    /// <summary>Pokaż plik w aktywnym panelu (folder + zaznaczenie).</summary>
    public event Action<string>? ShowInFolderRequested;
    public event Action? ConfigChanged;

    readonly AppConfig _cfg;
    readonly StackPanel _rows = new();
    readonly StackPanel _syncRows = new();
    readonly Grid _grid = new();
    readonly RowDefinition _favRow = new();
    readonly RowDefinition _syncRow = new();
    readonly GridSplitter _splitter;
    readonly ScrollViewer _syncScroll;
    readonly TextBlock _syncChevron = new() { FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center };
    bool _syncing;

    public FavoritesPanel(AppConfig cfg)
    {
        _cfg = cfg;

        // Dwa okienka jedno nad drugim: Ulubione (nagłówek zawsze widoczny) | zielona belka | Synchronizacja (zwijana).
        _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _grid.RowDefinitions.Add(_favRow);
        _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _grid.RowDefinitions.Add(_syncRow);

        // Zielona belka nad „Ulubione” jak nad „Synchronizacja” (tu tylko ozdobna, nic nie przesuwa).
        var favBar = new Border { Height = 5, Margin = new Thickness(6, 6, 6, 0), CornerRadius = new CornerRadius(2) };
        favBar.SetResourceReference(Border.BackgroundProperty, "E3AccentBrush");
        var favLine = new DockPanel { LastChildFill = true };
        var favMore = Pieces.More(ShowFavMenu);
        DockPanel.SetDock(favMore, Dock.Right);
        favLine.Children.Add(favMore);
        favLine.Children.Add(SectionTitle(L.T("Ulubione")));
        var favHeader = new Border { Child = favLine, Background = Brushes.Transparent, Padding = new Thickness(12, 6, 8, 4) };
        favHeader.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowFavMenu(favHeader);
        };
        AttachDrop(favHeader, "", HeaderDrop);
        var favTop = new StackPanel();
        favTop.Children.Add(favBar);
        favTop.Children.Add(favHeader);
        _grid.Children.Add(favTop);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _rows,
            Padding = new Thickness(4, 0, 4, 4),
        };
        Grid.SetRow(scroll, 1);
        _grid.Children.Add(scroll);

        _splitter = new GridSplitter
        {
            Height = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Cursor = Cursors.SizeNS,
            Margin = new Thickness(6, 2, 6, 2),
            ToolTip = L.T("Przeciągnij, żeby zmienić podział"),
        };
        _splitter.SetResourceReference(BackgroundProperty, "E3AccentBrush");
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

        _syncScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _syncRows,
            Padding = new Thickness(4, 0, 4, 6),
        };
        var syncBlock = new DockPanel { LastChildFill = true };
        var syncHeader = BuildSyncHeader();
        DockPanel.SetDock(syncHeader, Dock.Top);
        syncBlock.Children.Add(syncHeader);
        syncBlock.Children.Add(_syncScroll);
        Grid.SetRow(syncBlock, 3);
        _grid.Children.Add(syncBlock);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            Margin = new Thickness(3),
            Child = _grid,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        Content = frame;
        PreviewMouseUp += (_, _) => RebuildPostponed();
        MouseLeave += (_, _) => RebuildPostponed(); // przycisk puszczony już poza panelem
        // Spóźniona albo zmieniona odpowiedź dysku (plik na wolnym udziale).
        Loaded += (_, _) =>
        {
            FavoriteProbe.Shared.Changed -= OnDiskChanged;
            FavoriteProbe.Shared.Changed += OnDiskChanged;
            if (Signature() != _signature) Rebuild();
        };
        Unloaded += (_, _) => FavoriteProbe.Shared.Changed -= OnDiskChanged;
        ApplySyncLayout();
        Rebuild();
    }

    void OnDiskChanged() => Dispatcher.InvokeAsync(RebuildWhenFree);

    static TextBlock SectionTitle(string text)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    /// <summary>Rozwinięta: podział według belki. Zwinięta: tylko nagłówek „Synchronizacja” na dole panelu.</summary>
    void ApplySyncLayout()
    {
        bool open = !_cfg.SyncCollapsed;
        _favRow.Height = new GridLength(open ? 1 - _cfg.SyncPaneRatio : 1, GridUnitType.Star);
        _syncRow.Height = open ? new GridLength(_cfg.SyncPaneRatio, GridUnitType.Star) : GridLength.Auto;
        // układ: sekcję zwija i rozwija tylko użytkownik (klik w nagłówek, „Dodaj do synchronizacji”), nic nad nagłówkiem się nie przesuwa
        _splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _syncScroll.Visibility = open ? Visibility.Visible : Visibility.Collapsed; // układ: jak wyżej, klik użytkownika w nagłówek
        _syncChevron.Text = open ? "▾" : "▸"; // układ: znaczek ma stałą szerokość 14
    }

    bool _rebuildLater;
    ContextMenu? _menu;

    /// <summary>
    /// Menu jest przypięte do wiersza, więc przebudowa w tle zamknęłaby je razem z nim: prawy klik na pliku, którego oryginał
    /// właśnie zniknął, nic nie pokazywał. Dopóki menu jest otwarte, przebudowa czeka.
    /// </summary>
    void OpenMenu(ContextMenu menu)
    {
        menu.Closed += (_, _) =>
        {
            if (_menu == menu) _menu = null;
            RebuildPostponed();
        };
        menu.IsOpen = true;
        if (menu.IsOpen) _menu = menu;
    }

    /// <summary>„Więcej ▾” i prawy klik w nagłówku „Ulubione”.</summary>
    void ShowFavMenu(FrameworkElement anchor)
    {
        var cm = HeaderMenu(anchor);
        AddGroupActions(cm, _cfg.FavoriteGroups.Count > 0, () => NewFavGroup(""), SetAllGroups);
        OpenMenu(cm);
    }

    /// <summary>Pod przyciskiem „Więcej ▾” albo przy myszy (prawy klik w nagłówku).</summary>
    static ContextMenu HeaderMenu(FrameworkElement anchor) =>
        new() { PlacementTarget = anchor, Placement = anchor is Button ? PlacementMode.Bottom : PlacementMode.MousePoint };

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

    bool InUse => _menu != null || IsMouseOver && (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed);

    /// <summary>Przebudowa z tła: nie pod trwającym kliknięciem ani otwartym menu.</summary>
    void RebuildWhenFree()
    {
        if (InUse) _rebuildLater = true;
        else Rebuild();
    }

    /// <summary>Odłożona przebudowa, gdy kliknięcie zostało obsłużone, a menu zamknięte.</summary>
    void RebuildPostponed() => Dispatcher.InvokeAsync(() =>
    {
        if (_rebuildLater) RebuildWhenFree();
    });

    // =====================================================================
    // Przypinanie - API dla reszty aplikacji
    // =====================================================================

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

    public bool Remove(string path) => FavoritesStore.Find(_cfg, path) is { } fav && Remove(fav);

    bool Remove(FavoriteFile fav)
    {
        // Oryginału już nie ma: kopia to jedyne, co zostało z pliku - jak przy odznaczeniu „Zachowaj kopię”, najpierw pytanie.
        if (Window.GetWindow(this) is { } w)
        {
            var name = FavoritesStore.DisplayName(fav);
            if (FavoritesStore.SourceOf(fav) == FavoriteSource.Backup)
            {
                if (!ConfirmLastCopy(w, fav)) return false;
            }
            else if (!Pieces.Confirm(w, L.T("Ulubione"),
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

    static bool ConfirmLastCopy(Window owner, FavoriteFile fav) => Pieces.Confirm(owner, L.T("Kopia zapasowa"),
        L.T($"Oryginał już nie istnieje:\n{PathUtil.Printable(fav.Path)}\n\nUsunąć jedyną kopię?"), L.T("Usuń kopię"), L.T("Anuluj"), danger: true);

    /// <summary>Stan wierszy (np. wynik synchronizacji) mógł się zmienić: przebudowa, ale nie pod trwającym kliknięciem.</summary>
    public void RefreshStatus()
    {
        if (Signature() == _signature) return;
        RebuildWhenFree();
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
        catch { }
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
        Dispatcher.InvokeAsync(() => _favoriteRows.GetValueOrDefault(fav)?.BringIntoView(), DispatcherPriority.Background);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_shown != fav) return;
            _shown = null;
            if (_favoriteRows.GetValueOrDefault(fav) is { } row) row.Background = Brushes.Transparent;
        };
        timer.Start();
    }

    // =====================================================================
    // Budowanie listy
    // =====================================================================

    string _signature = "";

    /// <summary>Wszystko, co widać w wierszach - porównywane, żeby nie przebudowywać panelu bez potrzeby.</summary>
    string Signature() => string.Join("\n", _cfg.Favorites.Select(f =>
        $"{f.Path}|{f.Name}|{f.Group}|{f.KeepCopy}|{f.RunInTerminal}|{f.Arguments}|{FavoriteProbe.Source(f)}|{FavoriteProbe.Known(f)}|{f.CopiedFromUtc?.Ticks}"))
        + "\n#groups\n" + string.Join("|", _cfg.FavoriteGroups) + "\n#collapsed\n" + string.Join("|", _cfg.FavoriteGroupsCollapsed)
        + "\n#sync\n" + SyncSignature();

    const double Indent = 16;

    /// <summary>Jedna wysokość wszystkich wierszy panelu: ▶, ⚠ i ikony z innych czcionek nie podnoszą żadnego z nich.</summary>
    const double RowHeight = 20;

    /// <summary>
    /// Nazwa na całą szerokość wiersza, a przy prawym brzegu to, co akurat ma do pokazania (stan, ▶). Pole nazwy ma zawsze
    /// tę samą wielkość: gdy stan się pojawia, długa nazwa skraca się wcześniej, a nic się nie przesuwa.
    /// </summary>
    static Grid NameLine(TextBlock name, params UIElement[] right)
    {
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;
        var side = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        foreach (var r in right) side.Children.Add(r);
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

        var hint = new TextBlock
        {
            Text = _cfg.Favorites.Count == 0
                ? L.T("Przeciągnij tu plik albo użyj prawego kliku na pliku → Dodaj do ulubionych. Kliknięcie otwiera plik, a skrypt uruchamia.")
                : L.T("Przeciągnij tu plik, aby go dodać"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(8, 6, 8, 6),
            Opacity = 0.8,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var zone = new Border { Child = hint, MinHeight = 80, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
        AttachDrop(zone, "", EndDrop);
        _rows.Children.Add(zone);

        RebuildSync();
    }

    /// <summary>Wiersz grupy: kliknięcie zwija / rozwija, prawy klik - menu, można go przeciągać i upuszczać na nim.</summary>
    Border MakeGroupRow(GroupNode<FavoriteFile> g, int depth, bool collapsed)
    {
        var dock = new DockPanel { Height = RowHeight };
        var chevron = new TextBlock { Text = collapsed ? "▸" : "▾", FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        DockPanel.SetDock(chevron, Dock.Left);
        dock.Children.Add(chevron);

        var icon = new SymbolIcon
        {
            Symbol = collapsed ? SymbolRegular.Folder24 : SymbolRegular.FolderOpen24,
            FontSize = 16,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(Control.ForegroundProperty, "E3AccentTextBrush");
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);

        var count = new TextBlock { Text = g.Total.ToString(), FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        count.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(count);

        var label = new TextBlock
        {
            Text = g.Name,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(label);

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + depth * Indent, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = L.T($"{g.Path.Replace("/", " › ")}\n{Fmt.Count(g.Total)}\nPrzeciągnij plik albo grupę tutaj, żeby włożyć do grupy"),
        };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        AttachDrag(row, "g:" + g.Path, () => ToggleGroup(g.Path));
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowGroupMenu(row, g, collapsed);
        };
        AttachDrop(row, g.Path, (drag, y, h) => GroupDrop(g.Path, drag, y, h));
        return row;
    }

    /// <summary>Wciśnięcie + ruch = przeciąganie (własny format), wciśnięcie + puszczenie = kliknięcie.</summary>
    void AttachDrag(Border row, string payload, Action click)
    {
        bool pressed = false;
        Point start = default;
        row.MouseLeftButtonDown += (_, e) =>
        {
            pressed = true;
            start = e.GetPosition(row);
        };
        row.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed || _cfg.Favorites.Count + _cfg.FavoriteGroups.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            pressed = false; // to przeciąganie, nie kliknięcie
            // Tylko własny format: upuszczenie ulubionego na panel z folderem nie może przenieść oryginału.
            DragDrop.DoDragDrop(row, new DataObject(ReorderFormat, payload), DragDropEffects.Move);
        };
        row.MouseLeave += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) pressed = false;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            click();
        };
    }

    Border MakeRow(FavoriteFile fav, string group, FavoriteFile? next, int depth)
    {
        var resolved = FavoriteProbe.Resolve(fav, out var source);
        var kind = resolved == null ? RunKind.None : KindOf(resolved);
        bool runnable = kind != RunKind.None;

        var dock = new DockPanel { Height = RowHeight };

        FrameworkElement iconEl = source switch
        {
            // Ikona powłoki pyta dysk - dopiero, gdy wiadomo, że odpowiada.
            FavoriteSource.Original when FavoriteProbe.Known(fav) => new Image { Source = ShellPathIcons.Get(fav.Path), Width = 16, Height = 16 },
            FavoriteSource.Original => new SymbolIcon { Symbol = SymbolRegular.Document24, FontSize = 16 },
            FavoriteSource.Backup => new Image { Source = ShellInfo.Get(fav.Path, false).Icon, Width = 16, Height = 16 },
            _ => new SymbolIcon { Symbol = SymbolRegular.Document24, FontSize = 16 },
        };
        // 14 z lewej: miejsce na ▸ grupy, więc plik w grupie stoi o poziom dalej niż jej nazwa.
        iconEl.Margin = new Thickness(14, 0, 8, 0);
        iconEl.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(iconEl, Dock.Left);
        dock.Children.Add(iconEl);

        // Przy prawym brzegu ▶ skryptu i stan słowem, tylko gdy jest co powiedzieć: reszta szerokości należy do nazwy.
        var right = new List<UIElement>();
        var (state, brush, stateTip) = source switch
        {
            FavoriteSource.Backup => (L.T("tylko kopia"), Look.Held, L.T("Oryginał zniknął - otworzy się kopia zapasowa")),
            FavoriteSource.Missing => (L.T("zniknął"), Look.Held, L.T("Nie ma tego pliku")),
            _ when fav.KeepCopy => (L.T("ma kopię"), Look.Muted, L.T("Zachowana kopia zapasowa (odświeżana po zmianie pliku)")),
            _ => ("", Look.Muted, ""),
        };
        if (state.Length > 0)
            right.Add(new TextBlock { Text = state, FontSize = 11, Foreground = brush, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = stateTip });
        if (runnable && source == FavoriteSource.Original)
        {
            var play = new TextBlock { Text = "▶", FontSize = 14, Width = 18, TextAlignment = TextAlignment.Center, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            play.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentTextBrush");
            right.Add(play);
        }
        var label = new TextBlock { Text = FavoritesStore.DisplayName(fav) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(NameLine(label, [.. right]));

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4 + depth * Indent, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = source switch
            {
                FavoriteSource.Backup => L.T($"{fav.Path}\nOryginał zniknął - otworzy się kopia zapasowa z {fav.CopiedFromUtc?.ToLocalTime():g}"),
                FavoriteSource.Missing => fav.KeepCopy ? L.T($"{fav.Path}\nPlik niedostępny, brak też kopii") : L.T($"{fav.Path}\nPlik niedostępny"),
                _ => fav.Path + (runnable ? (UseTerminal(fav, kind) ? L.T("\nKliknięcie uruchamia w terminalu") : L.T("\nKliknięcie uruchamia")) : "")
                     + (runnable && !string.IsNullOrWhiteSpace(fav.Arguments) ? L.T($"\nArgumenty: {fav.Arguments}") : "")
                     + (fav.KeepCopy ? L.T("\nMa kopię zapasową") : ""),
            },
        };
        if (source == FavoriteSource.Missing) row.Opacity = 0.55;
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        AttachDrag(row, "f:" + _cfg.Favorites.IndexOf(fav), () => Open(fav));
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(row, fav);
        };
        AttachDrop(row, group, (drag, y, h) => ItemDrop(fav, group, next, drag, y, h));
        if (fav == _shown) row.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
        _favoriteRows[fav] = row;
        return row;
    }

    /// <summary>Przeciągany wiersz: "f:indeks" (plik w _cfg.Favorites) albo "g:ścieżka grupy".</summary>
    const string ReorderFormat = "Explorer3000.FavoriteDrag";

    // =====================================================================
    // Otwieranie i uruchamianie
    // =====================================================================

    enum RunKind { None, Script, Program }

    /// <summary>Skrypty (.bat, .cmd, .ps1) i programy (.exe, .com). Reszta otwiera się skojarzonym programem.</summary>
    static RunKind KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".bat" or ".cmd" or ".ps1" => RunKind.Script,
        ".exe" or ".com" => RunKind.Program,
        _ => RunKind.None,
    };

    /// <summary>Skrypt domyślnie w oknie, które zostaje otwarte po zakończeniu (widać wynik), program bez.</summary>
    static bool UseTerminal(FavoriteFile fav, RunKind kind) => fav.RunInTerminal ?? kind == RunKind.Script;

    /// <summary>Ulubiony plik z palety poleceń.</summary>
    public void OpenFavorite(string path)
    {
        if (App.Config.Favorites.FirstOrDefault(f => f.Path == path) is { } fav) Open(fav);
    }

    void Open(FavoriteFile fav, bool? terminal = null)
    {
        var path = FavoritesStore.Resolve(fav, out var source);
        if (path == null)
        {
            Fail(L.T($"Plik jest niedostępny:\n{fav.Path}") + (fav.KeepCopy ? L.T("\n\nKopii zapasowej też nie ma.") : "")
                 + "\n\n" + L.T("Jeśli leży na innym dysku, podłącz go i kliknij jeszcze raz. Jeśli go już nie ma, usuń wpis z ulubionych."),
                L.T("Usuń z ulubionych…"), () => Remove(fav));
            return;
        }
        var dir = source == FavoriteSource.Original ? Path.GetDirectoryName(path) : Path.GetDirectoryName(fav.Path);
        if (dir == null || !Directory.Exists(dir)) dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var kind = KindOf(path);
        bool run = kind != RunKind.None;
        var args = new List<string>();
        if (run && !ScriptLaunch.TrySplitArgs(fav.Arguments, out args, out var argError, backslashEscapes: false))
        {
            Fail(L.T($"Nieprawidłowe argumenty „{FavoritesStore.DisplayName(fav)}”:\n{argError}"), L.T("Popraw argumenty…"), () => EditArguments(fav));
            return;
        }
        try
        {
            Process.Start(StartInfo(path, kind, run && (terminal ?? UseTerminal(fav, kind)), dir, args));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return; // anulowano okno "Otwórz za pomocą" albo UAC
        }
        catch (ArgumentException ex) // argumentu z cudzysłowem nie da się przekazać przez cmd
        {
            Fail(L.T($"Nie udało się uruchomić:\n{path}\n\n{ex.Message}"), L.T("Popraw argumenty…"), () => EditArguments(fav));
            return;
        }
        catch (Exception ex)
        {
            Fail(run ? L.T($"Nie udało się uruchomić:\n{path}\n\n{ex.Message}") : L.T($"Nie udało się otworzyć:\n{path}\n\n{ex.Message}"),
                L.T("Spróbuj ponownie"), () => Open(fav, terminal));
            return;
        }

        var name = FavoritesStore.DisplayName(fav);
        App.Ops.Status(source == FavoriteSource.Backup
            ? (run ? L.T($"Uruchomiono kopię zapasową: {name} (oryginał zniknął)") : L.T($"Otwarto kopię zapasową: {name} (oryginał zniknął)"))
            : (run ? L.T($"Uruchomiono: {name}") : L.T($"Otwarto: {name}")));
    }

    void Fail(string text, string button, Action next) => Sidebar.Problem(this, L.T("Ulubione"), text, button, next);

    static ProcessStartInfo StartInfo(string path, RunKind kind, bool terminal, string dir, IReadOnlyList<string> args)
    {
        bool ps1 = Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase);
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        ProcessStartInfo psi;
        if (kind == RunKind.Script && ps1)
        {
            // .ps1 przez ShellExecute otwiera się w Notatniku - uruchamiamy jawnie PowerShellem.
            psi = new ProcessStartInfo(Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false };
            psi.ArgumentList.Add("-NoLogo");
            if (terminal) psi.ArgumentList.Add("-NoExit");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(path);
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        else if (terminal)
        {
            // cmd /k zostawia okno po zakończeniu. Cudzysłowy: cmd zdejmuje zewnętrzną parę z całej reszty.
            // cmd ma własne zasady cudzysłowów (nie ArgumentList), więc każdy argument w "…"; cudzysłowu
            // w środku nie da się przekazać, a %ZMIENNA% cmd i tak rozwinie.
            if (args.Any(a => a.Contains('"'))) throw new ArgumentException(L.T("Skrypt .bat albo .cmd nie przyjmie argumentu ze znakiem cudzysłowu (\"). Usuń ten znak."));
            var tail = string.Concat(args.Select(a => $" \"{a}\""));
            psi = new ProcessStartInfo(Path.Combine(system, "cmd.exe"))
            {
                UseShellExecute = false,
                Arguments = $"/k \"\"{path}\"{tail}\"",
            };
        }
        else
        {
            psi = new ProcessStartInfo(path) { UseShellExecute = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        psi.WorkingDirectory = dir;
        return psi;
    }

    // =====================================================================
    // Menu kontekstowe
    // =====================================================================

    void ShowMenu(FrameworkElement anchor, FavoriteFile fav)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };

        void Add(string header, Action action, string? blocked = null, bool? isChecked = null)
        {
            var mi = new MenuItem { Header = Why(header, blocked), IsEnabled = blocked == null };
            if (isChecked is bool c)
            {
                mi.IsCheckable = true;
                mi.IsChecked = c;
            }
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }

        var resolved = FavoriteProbe.Resolve(fav, out var source);
        var kind = resolved == null ? RunKind.None : KindOf(resolved);
        bool runnable = kind != RunKind.None;
        bool terminal = UseTerminal(fav, kind);

        Add(runnable ? (terminal ? L.T("Uruchom w oknie konsoli") : L.T("Uruchom")) : L.T("Otwórz"), () => Open(fav), source != FavoriteSource.Missing ? null : L.T("nie ma tego pliku"));
        if (runnable)
            Add(terminal ? L.T("Uruchom bez zostawiania konsoli") : L.T("Uruchom w oknie konsoli"), () => Open(fav, terminal: !terminal));
        Add(L.T("Pokaż w folderze"), () => ShowInFolderRequested?.Invoke(fav.Path), FolderProbe.Exists(Path.GetDirectoryName(fav.Path)) ? null : L.T("folder niedostępny"));
        if (source == FavoriteSource.Backup && resolved != null)
            Add(L.T("Pokaż kopię zapasową"), () => ShowInFolderRequested?.Invoke(resolved));

        cm.Items.Add(new Separator());
        Add(L.T("Zachowaj kopię"), () => ToggleCopy(fav), fav.KeepCopy || source == FavoriteSource.Original ? null : L.T("brak oryginału do skopiowania"), fav.KeepCopy);
        if (runnable)
            Add(L.T("Zostawiaj okno konsoli"), () =>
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
        Add(fav.KeepCopy ? L.T("Usuń z ulubionych (i kopię)") : L.T("Usuń z ulubionych"), () => Remove(fav));
        OpenMenu(cm);
    }

    async void ToggleCopy(FavoriteFile fav)
    {
        bool keep = !fav.KeepCopy;
        if (!keep && FavoritesStore.SourceOf(fav) == FavoriteSource.Backup && Window.GetWindow(this) is { } w && !ConfirmLastCopy(w, fav))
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

    void Rename(FavoriteFile fav)
    {
        var dlg = new InputDialog(L.T("Nazwa w ulubionych"), L.T("Nazwa wyświetlana (puste = nazwa pliku):"), FavoritesStore.DisplayName(fav), ok: L.T("Zapisz"))
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;
        var name = dlg.Value.Trim();
        fav.Name = name.Length == 0 || name == Path.GetFileName(fav.Path) ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Argumenty skryptu / programu: jeden wiersz, z odstępem w cudzysłowie („"a b"”), bez interpretacji powłoki.</summary>
    void EditArguments(FavoriteFile fav)
    {
        var dlg = new InputDialog(L.T("Argumenty"),
            L.T($"Argumenty dla „{FavoritesStore.DisplayName(fav)}” (oddzielone spacjami, z odstępem w cudzysłowie: \"a b\" albo 'a b'):"), fav.Arguments ?? "",
            ok: L.T("Zapisz"), check: typed => ScriptLaunch.TrySplitArgs(typed, out _, out var error, backslashEscapes: false) ? null : error)
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;
        var text = dlg.Value.Trim();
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
            if (!mi.IsEnabled) ((TextBlock)mi.Header).Text = "✓ " + header; // układ: menu jeszcze zamknięte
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
        create.Click += (_, _) =>
        {
            if (NewFavGroup("") is string g && FavoritesTree.MoveItem(_cfg, fav, g)) Changed();
        };
        parent.Items.Add(new Separator());
        parent.Items.Add(create);
        return parent;
    }

    void ShowGroupMenu(FrameworkElement anchor, GroupNode<FavoriteFile> g, bool collapsed)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        Add(collapsed ? L.T("Rozwiń") : L.T("Zwiń"), () => ToggleGroup(g.Path));
        Add(L.T("Nowa podgrupa…"), () => NewFavGroup(g.Path));
        Add(L.T("Zmień nazwę…"), () => RenameFavGroup(g.Path));
        cm.Items.Add(new Separator());
        Add(g.Total > 0 ? L.T("Usuń grupę (zawartość zostaje w ulubionych)") : L.T("Usuń grupę"), () => DeleteFavGroup(g.Path));
        OpenMenu(cm);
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
    string? NewFavGroup(string parent)
    {
        var name = AskGroupName(parent.Length == 0 ? L.T("Nowa grupa") : L.T("Nowa podgrupa"), "", text => _cfg.FavoriteGroups.Contains(In(text), StringComparer.OrdinalIgnoreCase));
        if (name == null) return null;
        var path = In(name);
        string In(string leaf) => parent.Length == 0 ? leaf : parent + "/" + leaf;
        if (!FavoritesTree.AddGroup(_cfg, path)) return null;
        if (parent.Length > 0) FavoritesTree.SetCollapsed(_cfg, parent, false);
        Changed();
        return _cfg.FavoriteGroups.FirstOrDefault(x => x.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? path;
    }

    void RenameFavGroup(string path)
    {
        var name = AskGroupName(L.T("Zmień nazwę grupy"), FavoritesTree.LeafOf(path));
        if (name == null || name == FavoritesTree.LeafOf(path)) return;
        var parent = FavoritesTree.ParentOf(path);
        var to = parent.Length == 0 ? name : parent + "/" + name;
        bool exists = !to.Equals(path, StringComparison.OrdinalIgnoreCase) &&
                      _cfg.FavoriteGroups.Contains(to, StringComparer.OrdinalIgnoreCase);
        if (exists && (Window.GetWindow(this) is not { } w ||
                       !Pieces.Confirm(w, L.T("Ulubione"), L.T($"Grupa „{name}” już tu jest. Połączyć obie grupy?"), L.T("Połącz grupy"), L.T("Anuluj"))))
            return;
        if (FavoritesTree.RenameGroup(_cfg, path, to)) Changed();
    }

    void DeleteFavGroup(string path)
    {
        if (Window.GetWindow(this) is not { } w || !Pieces.Confirm(w, L.T("Usuń grupę"),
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
    string? AskGroupName(string title, string current, Func<string, bool>? taken = null)
    {
        if (Window.GetWindow(this) is not { } w) return null;
        var dlg = new InputDialog(title, L.T("Nazwa grupy:"), current, ok: current.Length == 0 ? L.T("Utwórz") : L.T("Zmień nazwę"),
            check: text => NameRules.Group(text, taken)) { Owner = w };
        return dlg.ShowDialog() == true ? dlg.Value.Trim() : null;
    }

    /// <summary>Niedostępna pozycja menu mówi dlaczego.</summary>
    static string Why(string header, string? blocked) => blocked == null ? header : $"{header} ({blocked})";

    // =====================================================================
    // Upuszczanie
    // =====================================================================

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
        zone.AllowDrop = true;

        DropPlan? PlanFor(DragEventArgs e) =>
            e.Data.GetDataPresent(ReorderFormat) && e.Data.GetData(ReorderFormat) is string s && ParseDrag(s) is { } d
                ? plan(d, e.GetPosition(zone).Y, zone.ActualHeight)
                : null;

        // Kreska nad albo pod wierszem rysuje się na wierzchu, wiersz nie zmienia wielkości.
        void ShowMark(DropMark mark)
        {
            DropLine.Show(zone, mark switch { DropMark.Above => 1, DropMark.Below => 2, _ => 0 });
            if (mark == DropMark.Inside) zone.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
            else zone.Background = Brushes.Transparent;
        }

        void HideMark()
        {
            DropLine.Show(zone, 0);
            zone.Background = Brushes.Transparent;
        }

        bool IsReorder(DragEventArgs e) => e.Data.GetDataPresent(ReorderFormat);

        zone.DragEnter += (_, e) => ReorderOver(e);
        zone.DragOver += (_, e) => ReorderOver(e);
        zone.DragLeave += (_, _) => HideMark();
        zone.PreviewDrop += (_, e) =>
        {
            if (!IsReorder(e)) return;
            e.Handled = true;
            HideMark();
            var p = PlanFor(e);
            e.Effects = p != null ? DragDropEffects.Move : DragDropEffects.None;
            if (p != null)
                Dispatcher.InvokeAsync(() =>
                {
                    if (p.Apply()) Changed();
                });
        };

        void ReorderOver(DragEventArgs e)
        {
            if (!IsReorder(e)) return;
            e.Handled = true;
            var p = PlanFor(e);
            e.Effects = p != null ? DragDropEffects.Move : DragDropEffects.None;
            if (p != null)
            {
                ShowMark(p.Mark);
                App.Ops.Status(p.Status);
            }
            else HideMark();
        }

        // Pliki do dodania; gdy wszystkie już są, to one: upuszczenie pokazuje wtedy, gdzie leżą.
        (string[] Files, FavoriteFile? There) Files(DragEventArgs e)
        {
            var paths = (e.Data.GetData(DataFormats.FileDrop) as string[] ?? []).Where(File.Exists).ToArray();
            var fresh = paths.Where(p => !IsFavorite(p)).ToArray();
            return fresh.Length > 0 || paths.Length == 0 ? (fresh, null) : (paths, FavoritesStore.Find(_cfg, paths[0]));
        }

        DragDropEffects Effect(DragEventArgs e) =>
            (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link
            : (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
            : DragDropEffects.None;

        void Over(object sender, DragEventArgs e)
        {
            if (IsReorder(e)) return; // przestawianie - obsłużone wyżej
            e.Handled = true;
            var (files, there) = Files(e);
            e.Effects = files.Length > 0 ? Effect(e) : DragDropEffects.None;
            if (e.Effects != DragDropEffects.None)
            {
                zone.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
                var where = fileGroup.Length == 0 ? "" : $" ({GroupLabel(fileGroup)})";
                if (there != null) App.Ops.Status(FavoritesStore.AlreadyThere(there));
                else App.Ops.Status((files.Length == 1 ? L.T("Dodaj do ulubionych") : L.T($"Dodaj do ulubionych: {Fmt.Count(files.Length)}")) + where);
            }
            else
            {
                zone.Background = Brushes.Transparent;
            }
        }

        zone.DragEnter += Over;
        zone.DragOver += Over;
        zone.DragLeave += (_, _) => zone.Background = Brushes.Transparent;
        zone.Drop += (_, e) =>
        {
            e.Handled = true;
            zone.Background = Brushes.Transparent;
            var (files, there) = Files(e);
            // Dodanie nie rusza pliku - źródło nie może niczego usuwać (nigdy Move).
            e.Effects = files.Length > 0 ? Effect(e) : DragDropEffects.None;
            if (files.Length == 0) return;
            Dispatcher.InvokeAsync(() =>
            {
                App.Ops.AddFavorites(files);
                if (fileGroup.Length == 0 || there != null) return;
                bool moved = false;
                foreach (var f in files)
                    if (FavoritesStore.Find(_cfg, f) is { } fav && fav.Group.Length == 0)
                        moved |= FavoritesTree.MoveItem(_cfg, fav, fileGroup);
                if (moved) Changed();
            });
        };
    }
}
