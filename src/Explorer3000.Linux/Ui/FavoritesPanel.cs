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
        var favHeader = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(12, 6, 6, 4),
            Child = Look.Text("Ulubione", 13, bold: true, muted: true),
        };
        AttachDrop(favHeader, 0);
        var favTop = new StackPanel();
        favTop.Children.Add(new Border { Height = 5, Margin = new Thickness(6, 6, 6, 0), CornerRadius = new CornerRadius(2), Background = Look.Accent });
        favTop.Children.Add(favHeader);
        _grid.Children.Add(favTop);

        var scroll = new ScrollViewer { Content = _rows };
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
        ToolTip.SetTip(_splitter, "Przeciągnij, żeby zmienić podział");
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
        AddHandler(PointerReleasedEvent, (_, _) =>
        {
            if (!_rebuildAfterClick) return;
            _rebuildAfterClick = false;
            Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Rebuild();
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

    public void Remove(string path)
    {
        if (FavoritesStore.Find(_cfg, path) is { } fav) Remove(fav);
    }

    void Remove(FavoriteFile fav)
    {
        FavoritesStore.Remove(_cfg, fav);
        Rebuild();
        ConfigChanged?.Invoke();
    }

    /// <summary>Odświeża kopie zapasowe zmienionych plików (w tle) i stan wierszy (np. oryginał zniknął).</summary>
    public async void Refresh()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            int copied = _cfg.Favorites.Any(f => f.KeepCopy) ? await Task.Run(() => FavoritesStore.SyncAll(_cfg)) : 0;
            // Przebudowa tylko przy zmianie: Refresh przychodzi przy aktywacji okna, czyli często w trakcie
            // kliknięcia w wiersz - podmiana wierszy między wciśnięciem a puszczeniem gubiła to kliknięcie.
            if (Signature() != _signature)
            {
                if (_pointerDown) _rebuildAfterClick = true;
                else Rebuild();
            }
            if (copied > 0) ConfigChanged?.Invoke();
        }
        finally
        {
            _syncing = false;
        }
    }

    // ---------------------------------------------------------- budowanie

    string _signature = "";

    /// <summary>Wszystko, co widać w wierszach - porównywane, żeby nie przebudowywać panelu bez potrzeby.</summary>
    string Signature() => string.Join("\n", _cfg.Favorites.Select(f =>
        $"{f.Path}|{f.Name}|{f.KeepCopy}|{f.RunInTerminal}|{FavoritesStore.SourceOf(f)}|{f.CopiedFromUtc?.Ticks}")) + "\n#sync\n" + SyncSignature();

    public void Rebuild()
    {
        _signature = Signature();
        _rows.Children.Clear();

        for (int i = 0; i < _cfg.Favorites.Count; i++)
            _rows.Children.Add(MakeRow(_cfg.Favorites[i], i));

        var hint = new Border
        {
            Background = Brushes.Transparent,
            MinHeight = 80,
            Padding = new Thickness(8, 6),
            Child = new TextBlock
            {
                Text = _cfg.Favorites.Count == 0
                    ? "Przeciągnij tu plik albo użyj prawego kliku na pliku → Dodaj do ulubionych. Kliknięcie otwiera plik, a skrypt uruchamia."
                    : "Przeciągnij tu plik, aby go dodać",
                FontSize = 11,
                Foreground = Look.Muted,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        AttachDrop(hint, _cfg.Favorites.Count - 1);
        _rows.Children.Add(hint);

        RebuildSync();
    }

    Border MakeRow(FavoriteFile fav, int index)
    {
        var source = FavoritesStore.SourceOf(fav);
        var name = FavoritesStore.DisplayName(fav);
        var item = new FileItem { Name = Path.GetFileName(fav.Path), FullPath = fav.Path };
        var kind = source == FavoriteSource.Missing ? RunKind.None : KindOf(FavoritesStore.Resolve(fav, out _)!);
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
            if (fill != null) t.Foreground = Brushes.White;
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

        // Miejsce na ▶ zawsze zajęte (najwyżej niewidoczne), żeby „kopia” i „brak” stały w jednej kolumnie.
        var play = Badge("▶", null, null);
        ((TextBlock)play.Child!).FontSize = 14; // tej samej wielkości co ▶ przy zadaniach synchronizacji
        if (!(runnable && source == FavoriteSource.Original)) play.Opacity = 0;

        switch (source)
        {
            case FavoriteSource.Backup:
                ToolTip.SetTip(Badge("kopia", Look.Alert, null), "Oryginał zniknął - otworzy się kopia zapasowa");
                break;
            case FavoriteSource.Missing:
                Badge("brak", Look.Muted, null);
                break;
            default:
                if (fav.KeepCopy) ToolTip.SetTip(Badge("kopia", null, Look.Alert), "Zachowana kopia zapasowa (odświeżana po zmianie pliku)");
                break;
        }
        dock.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (source == FavoriteSource.Missing) row.Opacity = 0.55;
        ToolTip.SetTip(row, source switch
        {
            FavoriteSource.Backup => $"{fav.Path}\nOryginał zniknął - otworzy się kopia zapasowa z {fav.CopiedFromUtc?.ToLocalTime():g}",
            FavoriteSource.Missing => $"{fav.Path}\nPlik niedostępny" + (fav.KeepCopy ? ", brak też kopii" : ""),
            _ => fav.Path + (runnable ? "\nKliknięcie uruchamia" + (UseTerminal(fav, kind) ? " w terminalu" : "") : "") + (fav.KeepCopy ? "\nMa kopię zapasową" : ""),
        });
        row.PointerEntered += (_, _) => row.Background = Look.Hover;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;

        bool pressed = false;
        Point start = default;
        PointerPressedEventArgs? pressEvent = null;
        row.PointerPressed += (_, e) =>
        {
            var props = e.GetCurrentPoint(row).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                ShowMenu(row, fav, index);
                return;
            }
            pressed = props.IsLeftButtonPressed;
            _pointerDown = pressed;
            start = e.GetPosition(row);
            pressEvent = e;
        };
        row.PointerMoved += async (_, e) =>
        {
            if (!pressed || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || _cfg.Favorites.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < 4 && Math.Abs(p.Y - start.Y) < 4) return;
            pressed = false; // to przeciąganie, nie kliknięcie
            _pointerDown = false;
            // Tylko własny format: upuszczenie ulubionego na panel z folderem nie może przenieść oryginału.
            if (pressEvent == null) return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(ReorderFormat, index.ToString()));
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
            Open(fav);
        };
        AttachDrop(row, index);
        return row;
    }

    /// <summary>Tylko wewnątrz aplikacji - inne programy nie widzą przeciąganego ulubionego jako pliku.</summary>
    static readonly DataFormat<string> ReorderFormat = DataFormat.CreateInProcessFormat<string>("explorer3000-favorite-index");

    // ---------------------------------------------------------- otwieranie

    void Open(FavoriteFile fav, bool? terminal = null)
    {
        var path = FavoritesStore.Resolve(fav, out var source);
        if (path == null)
        {
            App.Ops.Warn($"Plik jest niedostępny:\n{fav.Path}" + (fav.KeepCopy ? "\n\nKopii zapasowej też nie ma." : ""));
            return;
        }
        var dir = source == FavoriteSource.Original ? Path.GetDirectoryName(path) : Path.GetDirectoryName(fav.Path);
        if (dir == null || !Directory.Exists(dir)) dir = KnownPaths.Profile;

        var kind = KindOf(path);
        bool run = kind != RunKind.None;
        bool ok;
        if (!run)
            ok = Desktop.Open(path);
        else if (terminal ?? UseTerminal(fav, kind))
            ok = Desktop.RunInTerminal(ShellQuote(path), dir);
        else
            ok = Desktop.Run(path, Array.Empty<string>(), dir);

        var name = FavoritesStore.DisplayName(fav);
        if (!ok) App.Ops.Warn($"Nie udało się {(run ? "uruchomić" : "otworzyć")}:\n{path}");
        else if (source == FavoriteSource.Backup) App.Ops.Status($"{(run ? "Uruchomiono" : "Otwarto")} kopię zapasową: {name} (oryginał zniknął)");
        else App.Ops.Status($"{(run ? "Uruchomiono" : "Otwarto")}: {name}");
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

    static string ShellQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    // ---------------------------------------------------------- menu

    void ShowMenu(Control anchor, FavoriteFile fav, int index)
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
        var source = FavoritesStore.SourceOf(fav);
        var resolved = FavoritesStore.Resolve(fav, out _);
        var kind = resolved == null ? RunKind.None : KindOf(resolved);
        bool runnable = kind != RunKind.None;
        bool terminal = UseTerminal(fav, kind);

        Add(runnable ? (terminal ? "Uruchom w terminalu" : "Uruchom") : "Otwórz", () => Open(fav), source != FavoriteSource.Missing);
        if (runnable)
            Add(terminal ? "Uruchom bez terminala" : "Uruchom w terminalu", () => Open(fav, terminal: !terminal));
        Add("Pokaż w folderze", () => ShowInFolderRequested?.Invoke(fav.Path), Directory.Exists(Path.GetDirectoryName(fav.Path)));
        if (source == FavoriteSource.Backup && resolved != null)
            Add("Pokaż kopię zapasową", () => ShowInFolderRequested?.Invoke(resolved));

        cm.Items.Add(new Separator());
        Add("Zachowaj kopię", () => ToggleCopy(fav), fav.KeepCopy || source == FavoriteSource.Original, fav.KeepCopy);
        if (runnable)
            Add("Uruchamiaj w terminalu", () =>
            {
                // Zapamiętujemy tylko odstępstwo od zachowania domyślnego dla tego rodzaju pliku.
                bool want = !terminal;
                fav.RunInTerminal = want == (kind == RunKind.Script) ? null : want;
                Rebuild();
                ConfigChanged?.Invoke();
            }, isChecked: terminal);
        Add("Zmień nazwę wyświetlaną…", () => Rename(fav));
        Add("Przesuń wyżej", () => Move(index, index - 1), index > 0);
        Add("Przesuń niżej", () => Move(index, index + 1), index < _cfg.Favorites.Count - 1);
        cm.Items.Add(new Separator());
        Add(fav.KeepCopy ? "Usuń z ulubionych (i kopię)" : "Usuń z ulubionych", () => Remove(fav));
        cm.Open(anchor);
    }

    async void ToggleCopy(FavoriteFile fav)
    {
        bool keep = !fav.KeepCopy;
        if (!keep && FavoritesStore.SourceOf(fav) == FavoriteSource.Backup && TopLevel.GetTopLevel(this) is Window w &&
            !await Dialogs.Confirm(w, "Kopia zapasowa", $"Oryginał już nie istnieje:\n{fav.Path}\n\nUsunąć jedyną kopię?", "Usuń kopię", "Anuluj"))
            return;
        try
        {
            await Task.Run(() => FavoritesStore.SetKeepCopy(fav, keep));
            App.Ops.Status(keep ? $"Zachowano kopię: {FavoritesStore.DisplayName(fav)}" : $"Usunięto kopię: {FavoritesStore.DisplayName(fav)}");
        }
        catch (Exception ex)
        {
            App.Ops.Warn("Nie udało się zrobić kopii:\n" + ex.Message);
        }
        Rebuild();
        ConfigChanged?.Invoke();
    }

    async void Rename(FavoriteFile fav)
    {
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        var fileName = Path.GetFileName(fav.Path);
        var name = (await Dialogs.Input(w, "Nazwa w ulubionych", "Nazwa wyświetlana (puste = nazwa pliku):", FavoritesStore.DisplayName(fav)))?.Trim();
        if (name == null) return;
        fav.Name = name.Length == 0 || name == fileName ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void Move(int from, int to)
    {
        if (!FavoritesStore.Move(_cfg, from, to)) return;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    // ---------------------------------------------------------- upuszczanie

    /// <summary>
    /// Upuszczony plik zostaje dodany do ulubionych (sam plik nie jest ruszany). Przeciągnięty wiersz panelu
    /// trafia na pozycję <paramref name="targetIndex"/> - kreska pokazuje, gdzie wyląduje.
    /// </summary>
    void AttachDrop(Border zone, int targetIndex)
    {
        DragDrop.SetAllowDrop(zone, true);
        var basePadding = zone.Padding;

        static int? ReorderFrom(DragEventArgs e) =>
            e.DataTransfer.TryGetValue(ReorderFormat) is { } s && int.TryParse(s, out var i) ? i : null;

        void ShowInsert(int from)
        {
            // Kreska nad wierszem przy przesuwaniu w górę, pod nim przy przesuwaniu w dół (bez skoku układu).
            bool up = from > targetIndex;
            zone.BorderBrush = Look.Accent;
            zone.BorderThickness = up ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
            zone.Padding = up
                ? new Thickness(basePadding.Left, Math.Max(0, basePadding.Top - 2), basePadding.Right, basePadding.Bottom)
                : new Thickness(basePadding.Left, basePadding.Top, basePadding.Right, Math.Max(0, basePadding.Bottom - 2));
        }

        void HideInsert()
        {
            zone.BorderThickness = new Thickness(0);
            zone.Padding = basePadding;
        }

        // Zmiana kolejności. Zdarzenia przeciągania w Avalonii tylko się wynurzają (bez tunelowania), więc te
        // procedury są dodane przed tymi od dodawania plików i oznaczają zdarzenie jako obsłużone.
        void ReorderOver(object? sender, DragEventArgs e)
        {
            if (ReorderFrom(e) is not int from) return;
            e.Handled = true;
            bool useful = targetIndex >= 0 && from != targetIndex;
            e.DragEffects = useful ? DragDropEffects.Move : DragDropEffects.None;
            if (useful) ShowInsert(from);
            else HideInsert();
        }
        zone.AddHandler(DragDrop.DragEnterEvent, ReorderOver);
        zone.AddHandler(DragDrop.DragOverEvent, ReorderOver);
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HideInsert());
        zone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (ReorderFrom(e) is not int from) return;
            e.Handled = true;
            HideInsert();
            e.DragEffects = DragDropEffects.Move;
            if (targetIndex >= 0 && from != targetIndex)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => Move(from, targetIndex));
        });

        string[] Files(DragEventArgs e) => FilePane.PathsFrom(e.DataTransfer).Where(File.Exists).Where(p => !IsFavorite(p)).ToArray();
        void Over(object? sender, DragEventArgs e)
        {
            if (ReorderFrom(e) != null) return; // zmiana kolejności - obsłużona wyżej
            var allowed = e.DragEffects;
            var files = Files(e);
            e.DragEffects = files.Length > 0 ? ((allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy) : DragDropEffects.None;
            e.Handled = true;
            zone.Background = files.Length > 0 ? Look.AccentSoft : Brushes.Transparent;
            if (files.Length > 0) App.Ops.Status(files.Length == 1 ? "Dodaj do ulubionych" : $"Dodaj do ulubionych: {Fmt.Count(files.Length)}");
        }
        zone.AddHandler(DragDrop.DragEnterEvent, Over);
        zone.AddHandler(DragDrop.DragOverEvent, Over);
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => zone.Background = Brushes.Transparent);
        zone.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            zone.Background = Brushes.Transparent;
            var allowed = e.DragEffects;
            var files = Files(e);
            e.Handled = true;
            if (files.Length == 0) return;
            e.DragEffects = (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
            App.Ops.AddFavorites(files);
        });
    }
}
