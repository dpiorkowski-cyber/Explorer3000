using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// „Analizuj zajętość”: drzewo folderów z rozmiarami liczonymi w tle i odświeżanymi na żywo. Drzewo to płaska
/// lista z wcięciami (wirtualizacja DataGrid znosi setki tysięcy plików). Dwuklik zagłębia się w folder bez
/// ponownego skanowania, pod spodem największe pliki i typy plików. Każde okno to osobna analiza.
/// </summary>
public sealed class DiskUsageDialog : DialogBase
{
    readonly DiskUsageScanner _scanner;
    readonly DiskUsageTree _tree;
    readonly DataGrid _grid;
    readonly DataGrid _topGrid;
    readonly DataGrid _extGrid;
    readonly TextBlock _progress;
    readonly TextBlock _current;
    readonly ProgressBar _busy;
    readonly WrapPanel _crumbs;
    readonly Button _stop;
    readonly Button _report;
    readonly TextBlock _listsNote;
    readonly DispatcherTimer _timer;
    int _tick;
    bool _listsBusy, _closed, _started;
    DiskNode? _crumbsFor;

    /// <summary>Otwiera okno analizy folderu albo dysku i od razu zaczyna skanowanie.</summary>
    public static void ShowFor(string path)
    {
        if (!Directory.Exists(path))
        {
            App.Ops.Warn(L.T($"Folder nie istnieje:\n{path}"));
            return;
        }
        new DiskUsageDialog(path).Show();
    }

    DiskUsageDialog(string path) : base(L.T($"Zajętość: {PathUtil.DisplayName(path)}"), 1240)
    {
        Height = 800;
        MinHeight = 420;
        MinWidth = 760;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _scanner = new DiskUsageScanner(path);
        _tree = new DiskUsageTree(_scanner.Root);

        // ---------------- góra: ścieżka (korzeń widoku) i stan skanowania
        _crumbs = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _stop = new Button { Content = L.T("Zatrzymaj"), MinWidth = 120, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _stop.Click += (_, _) =>
        {
            if (_scanner.IsRunning) _scanner.Cancel();
            else StartScan(_scanner.Root);
        };
        var top = new DockPanel { Margin = new Thickness(20, 4, 20, 4) };
        DockPanel.SetDock(_stop, Dock.Right);
        top.Children.Add(_stop);
        top.Children.Add(_crumbs);

        _progress = Label("", size: 13);
        _current = Label("", secondary: true, size: 12);
        _current.TextWrapping = TextWrapping.NoWrap;
        _current.TextTrimming = TextTrimming.CharacterEllipsis;
        _busy = new ProgressBar { IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 4, 0, 0) };
        var status = new StackPanel { Margin = new Thickness(20, 0, 20, 6) };
        status.Children.Add(_progress);
        status.Children.Add(_current);
        status.Children.Add(_busy);

        // ---------------- drzewo
        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = false,
            CanUserResizeColumns = true,
            CanUserReorderColumns = false,
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            RowHeight = 24,
            EnableRowVirtualization = true,
            EnableColumnVirtualization = false,
        };
        VirtualizingPanel.SetIsVirtualizing(_grid, true);
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);
        ApplyGridStyles(_grid);

        var right = TextStyle(HorizontalAlignment.Right);
        right.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(0, 0, 12, 0)));
        DataGridTextColumn Col(string header, string binding, double width, Style style) => new()
        {
            Header = header,
            Binding = new Binding(binding) { Mode = BindingMode.OneWay },
            Width = new DataGridLength(width),
            ElementStyle = style,
        };
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Nazwa"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 280,
            CellTemplate = NameTemplate(),
        });
        _grid.Columns.Add(Col(L.T("Rozmiar"), nameof(DiskRow.SizeText), 90, right));
        _grid.Columns.Add(Col(_scanner.AllocatedIsEstimate ? L.T("Zajęte (≈ rozmiar)") : L.T("Zajęte na dysku"), nameof(DiskRow.AllocatedText), 120, right));
        _grid.Columns.Add(Col(L.T("Pliki"), nameof(DiskRow.FilesText), 85, right));
        _grid.Columns.Add(Col(L.T("Foldery"), nameof(DiskRow.FoldersText), 80, right));
        _grid.Columns.Add(Col(L.T("Ostatnia modyfikacja"), nameof(DiskRow.ModifiedText), 175, TextStyle(HorizontalAlignment.Left)));
        if (_scanner.AllocatedIsEstimate)
            _grid.Columns[2].HeaderStyle = TipHeader(L.T("System nie podaje miejsca zajętego na dysku dla tej lokalizacji - pokazany jest rozmiar plików."));
        _grid.ItemsSource = _tree.Rows;

        _grid.PreviewMouseLeftButtonDown += Grid_PreviewMouseLeftButtonDown;
        _grid.MouseDoubleClick += Grid_MouseDoubleClick;
        _grid.PreviewMouseRightButtonUp += Grid_PreviewMouseRightButtonUp;
        _grid.PreviewKeyDown += Grid_PreviewKeyDown;

        // ---------------- zakładki: największe pliki i typy
        _topGrid = ListGrid();
        _topGrid.Columns.Add(SortCol(L.T("Plik"), nameof(DiskFile.Name), nameof(DiskFile.Name), new DataGridLength(1, DataGridLengthUnitType.Star), TextStyle(HorizontalAlignment.Left)));
        _topGrid.Columns.Add(SortCol("Folder", nameof(DiskFile.FolderPath), nameof(DiskFile.FolderPath), new DataGridLength(2, DataGridLengthUnitType.Star), TextStyle(HorizontalAlignment.Left)));
        _topGrid.Columns.Add(SortCol(L.T("Rozmiar"), nameof(DiskFile.SizeText), nameof(DiskFile.Size), new DataGridLength(110), right));
        _topGrid.Columns.Add(SortCol(L.T("Zajęte"), nameof(DiskFile.AllocatedText), nameof(DiskFile.Allocated), new DataGridLength(105), right));
        _topGrid.Columns.Add(SortCol(L.T("Zmodyfikowano"), nameof(DiskFile.ModifiedText), nameof(DiskFile.Modified), new DataGridLength(165), TextStyle(HorizontalAlignment.Left)));
        _topGrid.SelectionChanged += (_, e) =>
        {
            if (e.AddedItems.Count > 0 && e.AddedItems[0] is DiskFile f) RevealInTree(_tree.Reveal(f));
        };

        _extGrid = ListGrid();
        _extGrid.Columns.Add(SortCol(L.T("Rozszerzenie"), nameof(DiskExtensionStat.Extension), nameof(DiskExtensionStat.Extension), new DataGridLength(1, DataGridLengthUnitType.Star), TextStyle(HorizontalAlignment.Left)));
        _extGrid.Columns.Add(SortCol(L.T("Rozmiar"), nameof(DiskExtensionStat.SizeText), nameof(DiskExtensionStat.Size), new DataGridLength(110), right));
        _extGrid.Columns.Add(SortCol(L.T("Zajęte"), nameof(DiskExtensionStat.AllocatedText), nameof(DiskExtensionStat.Allocated), new DataGridLength(110), right));
        _extGrid.Columns.Add(SortCol(L.T("Pliki"), nameof(DiskExtensionStat.CountText), nameof(DiskExtensionStat.Count), new DataGridLength(100), right));
        _extGrid.Columns.Add(SortCol(L.T("Udział"), nameof(DiskExtensionStat.ShareText), nameof(DiskExtensionStat.Share), new DataGridLength(100), right));

        var tabs = new TabControl { Margin = new Thickness(20, 0, 20, 0) };
        tabs.Items.Add(new TabItem { Header = L.T("Największe pliki"), Content = _topGrid });
        tabs.Items.Add(new TabItem { Header = L.T("Typy plików"), Content = _extGrid });

        // ---------------- stopka
        _listsNote = Label("", secondary: true, size: 12);
        _listsNote.VerticalAlignment = VerticalAlignment.Center;
        _listsNote.TextTrimming = TextTrimming.CharacterEllipsis;
        _listsNote.TextWrapping = TextWrapping.NoWrap;
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true };
        close.Click += (_, _) => Close();
        _report = new Button
        {
            Content = L.T("Eksportuj jako Markdown do analizy przez LLM…"),
            Margin = new Thickness(12, 0, 8, 0),
            IsEnabled = false,
            ToolTip = L.T("Tekst z tej analizy do wklejenia w Claude albo inny model językowy: drzewo folderów, największe pliki, rozpoznane cache, kopie i pliki tymczasowe. Najpierw podgląd."),
        };
        ToolTipService.SetShowOnDisabled(_report, true);
        _report.Click += (_, _) => ShowReport(_tree.ViewRoot);
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 14) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_report, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_report);
        footer.Children.Add(_listsNote);

        var splitter = new GridSplitter
        {
            Height = 6,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            ResizeDirection = GridResizeDirection.Rows,
            Background = System.Windows.Media.Brushes.Transparent,
            Cursor = Cursors.SizeNS,
        };
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 120 });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.3, GridUnitType.Star), MinHeight = 90 });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var gridHost = new Border { Margin = new Thickness(20, 0, 20, 0), Child = _grid };
        Place(body, top, 0);
        Place(body, status, 1);
        Place(body, gridHost, 2);
        Place(body, splitter, 3);
        Place(body, tabs, 4);
        Place(body, footer, 5);
        SetBody(body);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
        _timer.Tick += (_, _) => OnTick();
        _scanner.Completed += () => Dispatcher.BeginInvoke(OnFinished);
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _scanner.Cancel();
        };
        Loaded += (_, _) =>
        {
            StartScan(_scanner.Root);
            _grid.Focus();
            if (_tree.Rows.Count > 0) Select(_tree.Rows[0]);
        };
    }

    static void Place(Grid grid, UIElement e, int row)
    {
        Grid.SetRow(e, row);
        grid.Children.Add(e);
    }

    static Style TextStyle(HorizontalAlignment align)
    {
        var s = new Style(typeof(TextBlock));
        s.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        s.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, align));
        s.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        return s;
    }

    static Style TipHeader(string tip)
    {
        var s = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        s.Setters.Add(new Setter(ToolTipProperty, tip));
        return s;
    }

    static DataGrid ListGrid()
    {
        var g = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = true,
            CanUserResizeColumns = true,
            CanUserReorderColumns = false,
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Single,
            RowHeight = 24,
            EnableRowVirtualization = true,
        };
        VirtualizingPanel.SetIsVirtualizing(g, true);
        VirtualizingPanel.SetVirtualizationMode(g, VirtualizationMode.Recycling);
        ApplyGridStyles(g);
        return g;
    }

    /// <summary>Zaznaczony wiersz w kolorze zaznaczenia aplikacji (jak lista plików), także bez fokusu.</summary>
    static void ApplyGridStyles(DataGrid g)
    {
        if (Application.Current.TryFindResource("E3GridRowStyle") is Style row) g.RowStyle = row;
        if (Application.Current.TryFindResource("E3GridCellStyle") is Style cell) g.CellStyle = cell;
    }

    /// <summary>Analiza folderu nadrzędnego (ponad folder, od którego zaczęto): nowe skanowanie w tym samym miejscu ekranu.</summary>
    void AnalyzeOther(string path)
    {
        if (!Directory.Exists(path)) return;
        var d = new DiskUsageDialog(path)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = Left,
            Top = Top,
            Width = Width,
            Height = Height,
        };
        if (WindowState == WindowState.Maximized) d.WindowState = WindowState.Maximized;
        d.Show();
        Close();
    }

    static DataGridTextColumn SortCol(string header, string binding, string sort, DataGridLength width, Style style) => new()
    {
        Header = header,
        Binding = new Binding(binding) { Mode = BindingMode.OneWay },
        SortMemberPath = sort,
        Width = width,
        ElementStyle = style,
        HeaderTemplate = (DataTemplate)Application.Current.FindResource("SortHeaderTemplate"),
    };

    /// <summary>Komórka nazwy: wcięcie, ▸/▾, ikona, nazwa, a z prawej pasek udziału w folderze nadrzędnym i rozmiar.</summary>
    static DataTemplate NameTemplate()
    {
        // i18n: bez tłumaczenia (XAML)
        const string xaml = @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
              xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">
  <DockPanel LastChildFill=""True"" Background=""Transparent"" ToolTip=""{Binding Tip, Mode=OneWay}"">
    <Border DockPanel.Dock=""Left"" Width=""{Binding Indent, Mode=OneWay}"" />
    <TextBlock DockPanel.Dock=""Left"" Tag=""toggle"" Text=""{Binding Glyph, Mode=OneWay}"" Width=""18"" TextAlignment=""Center""
               VerticalAlignment=""Center"" Background=""Transparent"" Cursor=""Hand"" Foreground=""{DynamicResource TextFillColorSecondaryBrush}"" />
    <TextBlock x:Name=""Icon"" DockPanel.Dock=""Left"" FontFamily=""Segoe Fluent Icons, Segoe MDL2 Assets"" FontSize=""14"" Margin=""2,0,7,0""
               VerticalAlignment=""Center"" Text=""&#xE8B7;"" Foreground=""{DynamicResource E3FolderBrush}"" />
    <TextBlock DockPanel.Dock=""Right"" Text=""{Binding SizeText, Mode=OneWay}"" Width=""66"" TextAlignment=""Right"" VerticalAlignment=""Center""
               Margin=""0,0,10,0"" FontSize=""11"" Foreground=""{DynamicResource TextFillColorSecondaryBrush}"" />
    <Grid DockPanel.Dock=""Right"" Width=""80"" Height=""17"" Margin=""10,0,6,0"" VerticalAlignment=""Center"" ToolTip=""% zajętości folderu nadrzędnego"">
      <Border Background=""{DynamicResource E3GraphBackBrush}"" CornerRadius=""3"" />
      <Border HorizontalAlignment=""Left"" Width=""{Binding BarWidth, Mode=OneWay}"" Background=""{DynamicResource E3AccentBrush}"" Opacity=""0.75"" CornerRadius=""3"" />
      <TextBlock Text=""{Binding PercentText, Mode=OneWay}"" FontSize=""10.5"" FontWeight=""SemiBold"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""
                 Foreground=""{DynamicResource TextFillColorPrimaryBrush}"" />
    </Grid>
    <TextBlock x:Name=""NameText"" Text=""{Binding Name, Mode=OneWay}"" TextTrimming=""CharacterEllipsis"" VerticalAlignment=""Center"" />
  </DockPanel>
  <DataTemplate.Triggers>
    <DataTrigger Binding=""{Binding IsGroup, Mode=OneWay}"" Value=""True"">
      <Setter TargetName=""Icon"" Property=""Text"" Value=""&#xE8A5;"" />
      <Setter TargetName=""Icon"" Property=""Foreground"" Value=""{DynamicResource E3FileBrush}"" />
      <Setter TargetName=""NameText"" Property=""FontStyle"" Value=""Italic"" />
    </DataTrigger>
    <DataTrigger Binding=""{Binding IsFile, Mode=OneWay}"" Value=""True"">
      <Setter TargetName=""Icon"" Property=""Text"" Value=""&#xE7C3;"" />
      <Setter TargetName=""Icon"" Property=""Foreground"" Value=""{DynamicResource E3FileBrush}"" />
    </DataTrigger>
    <DataTrigger Binding=""{Binding IsPending, Mode=OneWay}"" Value=""True"">
      <Setter TargetName=""NameText"" Property=""Opacity"" Value=""0.65"" />
    </DataTrigger>
    <DataTrigger Binding=""{Binding IsDenied, Mode=OneWay}"" Value=""True"">
      <Setter TargetName=""NameText"" Property=""Foreground"" Value=""{DynamicResource E3AlertBrush}"" />
    </DataTrigger>
  </DataTemplate.Triggers>
</DataTemplate>";
        return (DataTemplate)XamlReader.Parse(xaml);
    }

    // =====================================================================
    // Skanowanie i odświeżanie
    // =====================================================================

    void StartScan(DiskNode node)
    {
        if (_scanner.IsRunning) return;
        try
        {
            if (!_started)
            {
                _started = true;
                _ = _scanner.StartAsync();
            }
            else
            {
                // Ponownie: tylko ta gałąź (albo całość), bez skanowania reszty.
                _tree.ForgetContents(node);
                _ = _scanner.RescanAsync(node);
            }
        }
        catch (InvalidOperationException)
        {
            return;
        }
        _stop.Content = L.T("Zatrzymaj");
        _report.IsEnabled = false;
        _busy.Visibility = Visibility.Visible;
        _tick = 0;
        _timer.Start();
        OnTick();
    }

    void OnTick()
    {
        if (_closed) return;
        RefreshTree();
        UpdateStatus();
        // Listy pod drzewem co ok. 3 s (liczenie idzie w tle).
        if (_tick++ % 9 == 0) RefreshLists();
    }

    void OnFinished()
    {
        if (_closed || _scanner.IsRunning) return; // w międzyczasie ruszyło ponowne skanowanie
        _timer.Stop();
        _stop.Content = L.T("Skanuj ponownie");
        _report.IsEnabled = true;
        _busy.Visibility = Visibility.Collapsed;
        RefreshTree();
        UpdateStatus();
        RefreshLists();
    }

    /// <summary>Przelicza drzewo, zachowując zaznaczenie (po Resecie listy DataGrid je gubi).</summary>
    void RefreshTree()
    {
        var sel = _grid.SelectedItem as DiskRow;
        bool focused = _grid.IsKeyboardFocusWithin;
        _tree.Update();
        if (sel != null && !ReferenceEquals(_grid.SelectedItem, sel) && _tree.Rows.Contains(sel)) Select(sel, scroll: false);
        // Wiersz z fokusem mógł zniknąć z listy przy przestawianiu - fokus wraca na zaznaczony wiersz, żeby strzałki działały dalej.
        if (focused && !_grid.IsKeyboardFocusWithin) FocusSelected();
        UpdateCrumbs();
    }

    void UpdateStatus()
    {
        var p = _scanner.Progress;
        var root = _scanner.Root;
        int denied = root.DeniedInside;
        string extra = (denied > 0 ? L.T($" · brak dostępu: {denied:N0}") : "")
                       + (p.Skipped > 0 ? L.T($" · pominięte dowiązania, inne dyski i foldery chmury: {p.Skipped:N0}") : "");
        if (p.Running)
        {
            _progress.Text = L.T($"Skanuję… {p.Files:N0} {DiskRow.Pl((int)Math.Min(p.Files, int.MaxValue), "plik", "pliki", "plików")} · {p.Folders:N0} {DiskRow.Pl((int)Math.Min(p.Folders, int.MaxValue), "folder", "foldery", "folderów")} · {Fmt.Size(p.Bytes)}{extra} · {p.Elapsed:m\\:ss}");
            _current.Text = p.CurrentPath;
            _current.Visibility = Visibility.Visible;
            return;
        }
        string head = p.Cancelled ? L.T("Zatrzymano (wyniki niepełne):") : L.T($"Gotowe w {p.Elapsed.TotalSeconds:0.0} s:");
        _progress.Text = L.T($"{head} {Fmt.Size(root.Size)} w {root.Files:N0} {DiskRow.Pl(root.Files, "pliku", "plikach", "plikach")} i {root.Folders:N0} {DiskRow.Pl(root.Folders, "folderze", "folderach", "folderach")}, na dysku {Fmt.Size(root.Allocated)}")
                         + (_scanner.AllocatedIsEstimate ? L.T(" (≈ rozmiar)") : "") + extra;
        _current.Text = L.T("Dwuklik na folderze pokazuje go jako korzeń · → / ← rozwija i zwija · Backspace wraca wyżej · prawy klik: więcej opcji");
    }

    void UpdateCrumbs()
    {
        if (ReferenceEquals(_crumbsFor, _tree.ViewRoot)) return;
        _crumbsFor = _tree.ViewRoot;
        _crumbs.Children.Clear();
        // Foldery nad miejscem startu analizy: klik zaczyna nową analizę od tego folderu.
        var above = new List<string>();
        for (var p = Path.GetDirectoryName(_scanner.Root.FullPath.TrimEnd('\\')); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            above.Insert(0, p);
        foreach (var p in above)
        {
            var name = p.Length <= 3 ? p : Path.GetFileName(p);
            var up = new Hyperlink(new Run(name));
            up.SetResourceReference(TextElement.ForegroundProperty, "E3AccentBrush");
            string target = p;
            up.Click += (_, _) => AnalyzeOther(target);
            _crumbs.Children.Add(new TextBlock(up) { FontSize = 14, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, ToolTip = L.T($"Analizuj {p} (nowe skanowanie)") });
            _crumbs.Children.Add(Label("  ›  ", secondary: true));
        }
        var chain = _tree.Breadcrumb;
        for (int i = 0; i < chain.Count; i++)
        {
            var node = chain[i];
            var name = i == 0 ? (above.Count > 0 ? node.Name : node.FullPath) : node.Name;
            if (i > 0) _crumbs.Children.Add(Label("  ›  ", secondary: true));
            if (i == chain.Count - 1)
            {
                var last = Label(name, size: 14);
                last.FontWeight = FontWeights.SemiBold;
                last.TextWrapping = TextWrapping.NoWrap;
                _crumbs.Children.Add(last);
                continue;
            }
            var link = new Hyperlink(new Run(name));
            link.SetResourceReference(TextElement.ForegroundProperty, "E3AccentBrush");
            link.Click += (_, _) => SetViewRoot(node);
            _crumbs.Children.Add(new TextBlock(link) { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, ToolTip = node.FullPath });
        }
    }

    async void RefreshLists()
    {
        if (_listsBusy) return;
        _listsBusy = true;
        var root = _tree.ViewRoot;
        try
        {
            var (topFiles, exts) = await Task.Run(() => (DiskUsageScanner.TopFiles(root, 100), DiskUsageScanner.Extensions(root)));
            if (_closed) return;
            SetItems(_topGrid, topFiles);
            SetItems(_extGrid, exts);
            _listsNote.Text = L.T($"Największe pliki i typy plików w: {root.FullPath}");
        }
        finally
        {
            _listsBusy = false;
        }
    }

    /// <summary>Podmienia listę z zachowaniem sortowania wybranego w nagłówku.</summary>
    static void SetItems<T>(DataGrid grid, List<T> items)
    {
        var sorts = grid.Items.SortDescriptions.ToList();
        var dirs = grid.Columns.Select(c => c.SortDirection).ToList();
        grid.ItemsSource = items;
        foreach (var s in sorts) grid.Items.SortDescriptions.Add(s);
        for (int i = 0; i < dirs.Count; i++) grid.Columns[i].SortDirection = dirs[i];
    }

    void SetViewRoot(DiskNode node)
    {
        _tree.SetViewRoot(node);
        UpdateCrumbs();
        if (_tree.Rows.Count > 0) Select(_tree.Rows[0]);
        RefreshLists();
    }

    void Select(DiskRow row, bool scroll = true)
    {
        _grid.SelectedItem = row;
        _grid.CurrentCell = new DataGridCellInfo(row, _grid.Columns[0]);
        if (scroll) _grid.ScrollIntoView(row);
    }

    void FocusSelected()
    {
        if (_grid.SelectedItem is { } item)
        {
            _grid.UpdateLayout();
            if (_grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row && row.Focus()) return;
        }
        _grid.Focus();
    }

    void RevealInTree(DiskRow? row)
    {
        if (row == null) return;
        UpdateCrumbs();
        Select(row);
    }

    // =====================================================================
    // Mysz i klawiatura
    // =====================================================================

    static DiskRow? RowAt(object source) =>
        source is DependencyObject d ? Visuals.FindAncestor<DataGridRow>(d)?.Item as DiskRow : null;

    void Grid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is TextBlock { Tag: "toggle" } && RowAt(e.OriginalSource) is { } row)
        {
            e.Handled = true;
            Select(row, scroll: false);
            _tree.Toggle(row);
            _grid.Focus();
        }
    }

    void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is TextBlock { Tag: "toggle" }) return;
        if (RowAt(e.OriginalSource) is not { } row) return;
        e.Handled = true;
        Activate(row);
    }

    /// <summary>Dwuklik / Enter: folder staje się korzeniem widoku, grupa plików się rozwija, plik się otwiera.</summary>
    void Activate(DiskRow row)
    {
        switch (row.Kind)
        {
            case DiskRowKind.Folder when !ReferenceEquals(row.Node, _tree.ViewRoot):
                SetViewRoot(row.Node);
                break;
            case DiskRowKind.FileGroup:
                _tree.Toggle(row);
                break;
            case DiskRowKind.File:
                OpenFile(row.FullPath);
                break;
        }
    }

    /// <summary>Miejsce usuniętego wiersza, gdy po usunięciu nic nie jest zaznaczone.</summary>
    int _deletedAt = -1;

    void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_grid.SelectedItem == null && _deletedAt >= 0 && _tree.Rows.Count > 0 && e.Key is Key.Up or Key.Down)
        {
            SelectAt(Math.Clamp(e.Key == Key.Up ? _deletedAt - 1 : _deletedAt, 0, _tree.Rows.Count - 1));
            _deletedAt = -1;
            e.Handled = true;
            return;
        }
        if (_grid.SelectedItem is not DiskRow row)
        {
            if (e.Key == Key.Back)
            {
                if (_tree.ViewUp()) { UpdateCrumbs(); RefreshLists(); }
                else if (Path.GetDirectoryName(_scanner.Root.FullPath.TrimEnd('\\')) is { Length: > 0 } parent) AnalyzeOther(parent);
                e.Handled = true;
            }
            return;
        }
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Right:
                if (row.CanExpand && !row.IsExpanded) _tree.Expand(row);
                else if (row.IsExpanded) SelectAt(_tree.Rows.IndexOf(row) + 1);
                break;
            case Key.Left:
                if (row.IsExpanded) _tree.Collapse(row);
                else if (_tree.ParentRow(row) is { } parent) Select(parent);
                break;
            case Key.Enter:
                Activate(row);
                break;
            case Key.Back:
                if (_tree.ViewUp())
                {
                    UpdateCrumbs();
                    RefreshLists();
                }
                else if (Path.GetDirectoryName(_scanner.Root.FullPath.TrimEnd('\\')) is { Length: > 0 } parent)
                    AnalyzeOther(parent); // ponad folder startu: nowa analiza folderu nadrzędnego
                break;
            case Key.Delete:
                if (CanDelete(row)) _ = DeleteAsync(row);
                break;
            case Key.F5:
                if (row.IsFolder || row.IsGroup) StartScan(row.Node);
                break;
            case Key.C when ctrl:
                CopyPath(row.FullPath);
                break;
            case Key.Apps:
                ShowMenu(row);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void SelectAt(int index)
    {
        if (index >= 0 && index < _tree.Rows.Count) Select(_tree.Rows[index]);
    }

    void Grid_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e.OriginalSource) is not { } row) return;
        e.Handled = true;
        Select(row, scroll: false);
        ShowMenu(row);
    }

    // =====================================================================
    // Menu kontekstowe i akcje
    // =====================================================================

    void ShowMenu(DiskRow row)
    {
        var cm = new ContextMenu { PlacementTarget = _grid };
        void Add(string header, Action action, bool enabled = true, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = gesture ?? "" };
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var path = row.FullPath;
        Add(L.T("Otwórz w panelu"), () => RevealInPanel(row));
        if (row.IsFile) Add(L.T("Otwórz"), () => OpenFile(path), gesture: "Enter");
        if (row.IsFolder && !ReferenceEquals(row.Node, _tree.ViewRoot)) Add(L.T("Pokaż jako korzeń"), () => SetViewRoot(row.Node), gesture: "Enter");
        Add(L.T("Kopiuj ścieżkę"), () => CopyPath(path), gesture: "Ctrl+C");
        cm.Items.Add(new Separator());
        if (!row.IsGroup) Add(L.T("Usuń do Kosza"), () => _ = DeleteAsync(row), CanDelete(row), "Delete");
        if (!row.IsFile) Add(L.T("Przeskanuj ponownie"), () => StartScan(row.Node), !_scanner.IsRunning, "F5");
        if (row.IsFolder) Add(L.T("Eksportuj jako Markdown do analizy przez LLM…"), () => ShowReport(row.Node), !_scanner.IsRunning);
        cm.IsOpen = true;
    }

    /// <summary>Raport dla LLM z folderu tej analizy (bez ponownego skanowania).</summary>
    void ShowReport(DiskNode node)
    {
        if (!_scanner.IsRunning) new DiskReportDialog(_scanner, node) { Owner = this }.Show();
    }

    /// <summary>Usuwać można plik albo w pełni przeskanowany folder (poza korzeniem skanowania).</summary>
    bool CanDelete(DiskRow row) => row.Kind switch
    {
        DiskRowKind.File => true,
        DiskRowKind.Folder => row.Node.Parent != null && row.Node.IsComplete && !ReferenceEquals(row.Node, _scanner.Root),
        _ => false,
    };

    async Task DeleteAsync(DiskRow row)
    {
        var path = row.FullPath;
        int index = _tree.Rows.IndexOf(row);
        await App.Ops.DeleteAsync(new[] { path }, permanent: false);
        if (_closed || PathUtil.Exists(path)) return; // anulowano albo się nie udało

        // Bez ponownego skanowania: odejmij rozmiar w górę drzewa.
        if (row.File is { } file)
        {
            DiskUsageScanner.RemoveFile(file);
            _tree.Forget(file);
        }
        else
        {
            DiskUsageScanner.Remove(row.Node);
            _tree.Forget(row.Node);
        }
        RefreshTree();
        UpdateStatus();
        RefreshLists();
        // Bez zaznaczania sąsiada: drugi Delete wyrzuciłby do kosza także jego. Strzałka idzie dalej od tego miejsca.
        _grid.SelectedItem = null;
        _deletedAt = index;
    }

    static void RevealInPanel(DiskRow row)
    {
        var path = row.FullPath.TrimEnd('\\');
        if (Path.GetDirectoryName(path) == null)
        {
            // Dysk: pokaż jego zawartość (zaznaczony największy folder albo pierwszy element).
            var inside = row.Node.Children.OrderByDescending(c => c.Size).FirstOrDefault()?.FullPath
                         ?? row.Node.FileList.FirstOrDefault()?.FullPath;
            if (inside != null) MainWindow.Reveal(inside);
            return;
        }
        MainWindow.Reveal(path);
    }

    static void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T("Nie udało się otworzyć pliku:\n") + ex.Message);
        }
    }

    static void CopyPath(string path)
    {
        try
        {
            Clipboard.SetText(path);
            App.Ops.Status(L.T("Skopiowano ścieżkę"));
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T("Schowek jest zajęty przez inny program.\n") + ex.Message);
        }
    }
}
