using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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

    static readonly Brush BackupBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD9, 0x82, 0x2B)));
    static readonly Brush MissingBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)));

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
        var favHeader = new Border { Child = SectionTitle("Ulubione"), Background = Brushes.Transparent, Padding = new Thickness(12, 6, 6, 4) };
        AttachDrop(favHeader, 0);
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
            ToolTip = "Przeciągnij, żeby zmienić podział",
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
        PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (!_rebuildAfterClick) return;
            _rebuildAfterClick = false;
            Dispatcher.InvokeAsync(Rebuild); // po obsłużeniu kliknięcia
        };
        ApplySyncLayout();
        Rebuild();
    }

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
        _splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _syncScroll.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _syncChevron.Text = open ? "▾" : "▸";
    }

    bool _rebuildAfterClick;

    static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }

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
                if (Mouse.LeftButton == MouseButtonState.Pressed && IsMouseOver) _rebuildAfterClick = true;
                else Rebuild();
            }
            if (copied > 0) ConfigChanged?.Invoke();
        }
        catch { }
        finally
        {
            _syncing = false;
        }
    }

    // =====================================================================
    // Budowanie listy
    // =====================================================================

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

        var hint = new TextBlock
        {
            Text = _cfg.Favorites.Count == 0
                ? "Przeciągnij tu plik albo użyj prawego kliku na pliku → Dodaj do ulubionych. Kliknięcie otwiera plik, a skrypt uruchamia."
                : "Przeciągnij tu plik, aby go dodać",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(8, 6, 8, 6),
            Opacity = 0.8,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var zone = new Border { Child = hint, MinHeight = 80, Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
        AttachDrop(zone, _cfg.Favorites.Count - 1);
        _rows.Children.Add(zone);

        RebuildSync();
    }

    Border MakeRow(FavoriteFile fav, int index)
    {
        var source = FavoritesStore.SourceOf(fav);
        var resolved = FavoritesStore.Resolve(fav, out _);
        var kind = resolved == null ? RunKind.None : KindOf(resolved);
        bool runnable = kind != RunKind.None;

        var dock = new DockPanel { LastChildFill = true };

        FrameworkElement iconEl = source switch
        {
            FavoriteSource.Original => new Image { Source = ShellPathIcons.Get(fav.Path), Width = 16, Height = 16 },
            FavoriteSource.Backup => new Image { Source = ShellInfo.Get(fav.Path, false).Icon, Width = 16, Height = 16 },
            _ => new SymbolIcon { Symbol = SymbolRegular.Document24, FontSize = 16 },
        };
        iconEl.Margin = new Thickness(4, 0, 8, 0);
        iconEl.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(iconEl, Dock.Left);
        dock.Children.Add(iconEl);

        // Znaczniki od prawej: ▶ (skrypt/program), „kopia” (obrys: kopia zapasowa jest; wypełnienie: oryginał
        // zniknął i otworzy się kopia), „brak”.
        Border Badge(string text, Brush? fill, Brush? outline)
        {
            var t = new TextBlock { Text = text, FontSize = 11 };
            var b = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 0, 5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = t,
                Background = fill ?? Brushes.Transparent,
            };
            if (fill != null) t.Foreground = Brushes.White;
            else if (outline != null)
            {
                b.BorderBrush = outline;
                b.BorderThickness = new Thickness(1);
                t.Foreground = outline;
            }
            else t.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentBrush");
            DockPanel.SetDock(b, Dock.Right);
            dock.Children.Add(b);
            return b;
        }

        // Miejsce na ▶ zawsze zajęte (najwyżej niewidoczne), żeby „kopia” i „brak” stały w jednej kolumnie.
        var play = Badge("▶", null, null);
        ((TextBlock)play.Child).FontSize = 14; // tej samej wielkości co ▶ przy zadaniach synchronizacji
        if (!(runnable && source == FavoriteSource.Original)) play.Visibility = Visibility.Hidden;

        switch (source)
        {
            case FavoriteSource.Backup:
                Badge("kopia", BackupBrush, null).ToolTip = "Oryginał zniknął - otworzy się kopia zapasowa";
                break;
            case FavoriteSource.Missing:
                Badge("brak", MissingBrush, null);
                break;
            default:
                if (fav.KeepCopy) Badge("kopia", null, BackupBrush).ToolTip = "Zachowana kopia zapasowa (odświeżana po zmianie pliku)";
                break;
        }

        var label = new TextBlock
        {
            Text = FavoritesStore.DisplayName(fav),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        dock.Children.Add(label);

        var row = new Border
        {
            Child = dock,
            Padding = new Thickness(4, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = source switch
            {
                FavoriteSource.Backup => $"{fav.Path}\nOryginał zniknął - otworzy się kopia zapasowa z {fav.CopiedFromUtc?.ToLocalTime():g}",
                FavoriteSource.Missing => $"{fav.Path}\nPlik niedostępny" + (fav.KeepCopy ? ", brak też kopii" : ""),
                _ => fav.Path + (runnable ? "\nKliknięcie uruchamia" + (UseTerminal(fav, kind) ? " w terminalu" : "") : "")
                     + (fav.KeepCopy ? "\nMa kopię zapasową" : ""),
            },
        };
        if (source == FavoriteSource.Missing) row.Opacity = 0.55;
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "E3HoverBrush");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        bool pressed = false;
        Point start = default;
        row.MouseLeftButtonDown += (_, e) =>
        {
            pressed = true;
            start = e.GetPosition(row);
        };
        row.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed || _cfg.Favorites.Count < 2) return;
            var p = e.GetPosition(row);
            if (Math.Abs(p.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            pressed = false; // to przeciąganie, nie kliknięcie
            // Tylko własny format: upuszczenie ulubionego na panel z folderem nie może przenieść oryginału.
            DragDrop.DoDragDrop(row, new DataObject(ReorderFormat, index), DragDropEffects.Move);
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
            Open(fav);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(row, fav, index);
        };
        AttachDrop(row, index);
        return row;
    }

    const string ReorderFormat = "Explorer3000.FavoriteIndex";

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

    void Open(FavoriteFile fav, bool? terminal = null)
    {
        var path = FavoritesStore.Resolve(fav, out var source);
        if (path == null)
        {
            App.Ops.Warn($"Plik jest niedostępny:\n{fav.Path}" + (fav.KeepCopy ? "\n\nKopii zapasowej też nie ma." : ""));
            return;
        }
        var dir = source == FavoriteSource.Original ? Path.GetDirectoryName(path) : Path.GetDirectoryName(fav.Path);
        if (dir == null || !Directory.Exists(dir)) dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var kind = KindOf(path);
        bool run = kind != RunKind.None;
        try
        {
            Process.Start(StartInfo(path, kind, run && (terminal ?? UseTerminal(fav, kind)), dir));
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return; // anulowano okno "Otwórz za pomocą" albo UAC
        }
        catch (Exception ex)
        {
            App.Ops.Warn($"Nie udało się {(run ? "uruchomić" : "otworzyć")}:\n{path}\n\n{ex.Message}");
            return;
        }

        var name = FavoritesStore.DisplayName(fav);
        App.Ops.Status(source == FavoriteSource.Backup
            ? $"{(run ? "Uruchomiono" : "Otwarto")} kopię zapasową: {name} (oryginał zniknął)"
            : $"{(run ? "Uruchomiono" : "Otwarto")}: {name}");
    }

    static ProcessStartInfo StartInfo(string path, RunKind kind, bool terminal, string dir)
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
        }
        else if (terminal)
        {
            // cmd /k zostawia okno po zakończeniu. Cudzysłowy: cmd zdejmuje zewnętrzną parę z całej reszty.
            psi = new ProcessStartInfo(Path.Combine(system, "cmd.exe"))
            {
                UseShellExecute = false,
                Arguments = $"/k \"\"{path}\"\"",
            };
        }
        else
        {
            psi = new ProcessStartInfo(path) { UseShellExecute = true };
        }
        psi.WorkingDirectory = dir;
        return psi;
    }

    // =====================================================================
    // Menu kontekstowe
    // =====================================================================

    void ShowMenu(FrameworkElement anchor, FavoriteFile fav, int index)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.MousePoint };

        void Add(string header, Action action, bool enabled = true, bool? isChecked = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (isChecked is bool c)
            {
                mi.IsCheckable = true;
                mi.IsChecked = c;
            }
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }

        var source = FavoritesStore.SourceOf(fav);
        var resolved = FavoritesStore.Resolve(fav, out _);
        var kind = resolved == null ? RunKind.None : KindOf(resolved);
        bool runnable = kind != RunKind.None;
        bool terminal = UseTerminal(fav, kind);

        Add(runnable ? (terminal ? "Uruchom w oknie konsoli" : "Uruchom") : "Otwórz", () => Open(fav), source != FavoriteSource.Missing);
        if (runnable)
            Add(terminal ? "Uruchom bez zostawiania konsoli" : "Uruchom w oknie konsoli", () => Open(fav, terminal: !terminal));
        Add("Pokaż w folderze", () => ShowInFolderRequested?.Invoke(fav.Path), Directory.Exists(Path.GetDirectoryName(fav.Path)));
        if (source == FavoriteSource.Backup && resolved != null)
            Add("Pokaż kopię zapasową", () => ShowInFolderRequested?.Invoke(resolved));

        cm.Items.Add(new Separator());
        Add("Zachowaj kopię", () => ToggleCopy(fav), fav.KeepCopy || source == FavoriteSource.Original, fav.KeepCopy);
        if (runnable)
            Add("Zostawiaj okno konsoli", () =>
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
        cm.IsOpen = true;
    }

    async void ToggleCopy(FavoriteFile fav)
    {
        bool keep = !fav.KeepCopy;
        if (!keep && FavoritesStore.SourceOf(fav) == FavoriteSource.Backup &&
            MessageBox.Show(Window.GetWindow(this), $"Oryginał już nie istnieje:\n{fav.Path}\n\nUsunąć jedyną kopię?",
                "Kopia zapasowa", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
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

    void Rename(FavoriteFile fav)
    {
        var dlg = new InputDialog("Nazwa w ulubionych", "Nazwa wyświetlana (puste = nazwa pliku):", FavoritesStore.DisplayName(fav))
        {
            Owner = Window.GetWindow(this),
        };
        if (dlg.ShowDialog() != true) return;
        var name = dlg.Value.Trim();
        fav.Name = name.Length == 0 || name == Path.GetFileName(fav.Path) ? null : name;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    void Move(int from, int to)
    {
        if (!FavoritesStore.Move(_cfg, from, to)) return;
        Rebuild();
        ConfigChanged?.Invoke();
    }

    // =====================================================================
    // Upuszczanie
    // =====================================================================

    /// <summary>
    /// Upuszczony plik zostaje dodany do ulubionych (sam plik nie jest ruszany). Przeciągnięty wiersz panelu
    /// trafia na pozycję <paramref name="targetIndex"/> - kreska pokazuje, gdzie wyląduje.
    /// </summary>
    void AttachDrop(Border zone, int targetIndex)
    {
        zone.AllowDrop = true;
        var basePadding = zone.Padding;

        int? ReorderFrom(DragEventArgs e) =>
            e.Data.GetDataPresent(ReorderFormat) && e.Data.GetData(ReorderFormat) is int i ? i : null;

        void ShowInsert(int from)
        {
            // Kreska nad wierszem przy przesuwaniu w górę, pod nim przy przesuwaniu w dół (bez skoku układu).
            bool up = from > targetIndex;
            zone.SetResourceReference(Border.BorderBrushProperty, "E3AccentBrush");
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

        zone.DragEnter += (_, e) => ReorderOver(e);
        zone.DragOver += (_, e) => ReorderOver(e);
        zone.DragLeave += (_, _) => HideInsert();
        zone.PreviewDrop += (_, e) =>
        {
            if (ReorderFrom(e) is not int from) return;
            e.Handled = true;
            HideInsert();
            e.Effects = DragDropEffects.Move;
            if (targetIndex >= 0 && from != targetIndex)
                Dispatcher.InvokeAsync(() => Move(from, targetIndex));
        };

        void ReorderOver(DragEventArgs e)
        {
            if (ReorderFrom(e) is not int from) return;
            e.Handled = true;
            bool useful = targetIndex >= 0 && from != targetIndex;
            e.Effects = useful ? DragDropEffects.Move : DragDropEffects.None;
            if (useful) ShowInsert(from);
            else HideInsert();
        }

        string[] Files(DragEventArgs e) =>
            e.Data.GetData(DataFormats.FileDrop) is string[] paths
                ? paths.Where(File.Exists).Where(p => !IsFavorite(p)).ToArray()
                : Array.Empty<string>();

        DragDropEffects Effect(DragEventArgs e) =>
            (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link
            : (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy
            : DragDropEffects.None;

        void Over(object sender, DragEventArgs e)
        {
            if (ReorderFrom(e) != null) return; // zmiana kolejności - obsłużona wyżej
            e.Handled = true;
            var files = Files(e);
            e.Effects = files.Length > 0 ? Effect(e) : DragDropEffects.None;
            if (e.Effects != DragDropEffects.None)
            {
                zone.SetResourceReference(Border.BackgroundProperty, "E3SelectionBrush");
                App.Ops.Status(files.Length == 1 ? "Dodaj do ulubionych" : $"Dodaj do ulubionych: {Fmt.Count(files.Length)}");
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
            var files = Files(e);
            // Dodanie nie rusza pliku - źródło nie może niczego usuwać (nigdy Move).
            e.Effects = files.Length > 0 ? Effect(e) : DragDropEffects.None;
            if (files.Length == 0) return;
            Dispatcher.InvokeAsync(() => App.Ops.AddFavorites(files));
        };
    }
}
