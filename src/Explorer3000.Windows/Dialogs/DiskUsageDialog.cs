using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Controls;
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
    readonly WorkState _work = new() { Margin = new Thickness(20, 0, 20, 8) };
    readonly ItemsControl _crumbs = new() { ItemsPanel = RowPanel(), Focusable = false };
    readonly TextBlock _here = Steady.Line(Pieces.Text("", 14, bold: true));
    readonly DockPanel _path = new() { Height = 32, Margin = new Thickness(0, 0, 12, 0) };
    readonly Button _stop;
    readonly Button _report;
    readonly TextBlock _hint = Steady.Line(Pieces.Text(Hint, 12, muted: true));
    readonly TextBlock _listsNote = Steady.Line(Pieces.Text("", 12, muted: true));
    readonly DispatcherTimer _timer;
    int _tick;
    bool _listsBusy, _closed, _started;
    DiskNode? _crumbsFor;

    static string Hint => L.T("Dwuklik na folderze pokazuje tylko jego zawartość · → / ← rozwija i zwija · Backspace wraca wyżej · prawy klik: więcej opcji");

    static ItemsPanelTemplate RowPanel()
    {
        var factory = new FrameworkElementFactory(typeof(StackPanel));
        factory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        return new ItemsPanelTemplate(factory);
    }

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
        MinHeight = 480;
        MinWidth = 1000;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _scanner = new DiskUsageScanner(path);
        _tree = new DiskUsageTree(_scanner.Root);

        // ---------------- góra: ścieżka (korzeń widoku) i stan skanowania
        _stop = Steady.Captions(new Button { Content = L.T("Zatrzymaj"), MinWidth = 120, VerticalAlignment = VerticalAlignment.Center }, L.T("Zatrzymaj"), L.T("Skanuj ponownie"));
        _stop.Click += (_, _) =>
        {
            if (_scanner.IsRunning) _scanner.Cancel();
            else StartScan(_scanner.Root);
        };
        var top = new DockPanel { Margin = new Thickness(20, 4, 20, 6) };
        DockPanel.SetDock(_stop, Dock.Right);
        top.Children.Add(_stop);
        _crumbs.VerticalAlignment = _here.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_crumbs, Dock.Left);
        _path.Children.Add(_crumbs);
        _path.Children.Add(_here);
        _path.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) FitCrumbs();
        };
        top.Children.Add(_path);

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
        _grid.Columns.Add(Col(L.T("Rozmiar"), nameof(DiskRow.SizeText), 105, right));
        _grid.Columns.Add(Col(_scanner.AllocatedIsEstimate ? L.T("Zajęte (≈ rozmiar)") : L.T("Zajęte na dysku"), nameof(DiskRow.AllocatedText), 150, right));
        _grid.Columns.Add(Col(L.T("Pliki"), nameof(DiskRow.FilesText), 95, right));
        _grid.Columns.Add(Col(L.T("Foldery"), nameof(DiskRow.FoldersText), 95, right));
        _grid.Columns.Add(Col(L.T("Zmodyfikowano"), nameof(DiskRow.ModifiedText), 150, TextStyle(HorizontalAlignment.Left)));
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

        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = L.T("Największe pliki"), Content = _topGrid });
        tabs.Items.Add(new TabItem { Header = L.T("Typy plików"), Content = _extGrid });
        // Czego dotyczą listy: w wolnym miejscu obok nazw kart, żeby nie zabierać listom wysokości.
        _listsNote.VerticalAlignment = VerticalAlignment.Top;
        _listsNote.TextAlignment = TextAlignment.Right;
        _listsNote.Margin = new Thickness(400, 10, 4, 0);
        var lists = new Grid { Margin = new Thickness(20, 0, 20, 0) };
        lists.Children.Add(tabs);
        lists.Children.Add(_listsNote);

        // ---------------- stopka
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true };
        close.Click += (_, _) => Close();
        _report = new Button { Content = L.T("Raport do czatu AI…"), Margin = new Thickness(12, 0, 8, 0), IsEnabled = false };
        ToolTipService.SetShowOnDisabled(_report, true);
        _report.Click += (_, _) => ShowReport(_tree.ViewRoot);
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 14) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_report, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_report);
        _hint.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_hint);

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
        Place(body, _work, 1);
        Place(body, gridHost, 2);
        Place(body, splitter, 3);
        Place(body, lists, 4);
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
    <Grid DockPanel.Dock=""Right"" Width=""80"" Height=""17"" Margin=""10,0,6,0"" VerticalAlignment=""Center"" ToolTip=""{PERCENT}"">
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
        return (DataTemplate)XamlReader.Parse(xaml.Replace("{PERCENT}", System.Security.SecurityElement.Escape(L.T("% zajętości folderu nadrzędnego"))));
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
        SetReport(false);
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
        SetReport(true);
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

    void SetReport(bool ready)
    {
        _report.IsEnabled = ready;
        _report.ToolTip = ready
            ? L.T("Tekst do wklejenia w Claude albo innym czacie AI, który podpowie, co można usunąć: drzewo folderów, największe pliki, pliki podręczne programów, kopie i pliki tymczasowe. Najpierw zobaczysz podgląd.")
            : L.T("Będzie dostępne, gdy program skończy");
    }

    void UpdateStatus()
    {
        var p = _scanner.Progress;
        if (p.Running)
        {
            _work.Progress(DiskUsageText.Running(p), p.CurrentPath);
            return;
        }
        var text = DiskUsageText.Result(_scanner);
        if (_scanner.Root.AccessDenied) _work.Error(text, (L.T("Spróbuj ponownie"), () => StartScan(_scanner.Root)));
        else if (DiskUsageText.IsPartial(_scanner)) _work.Warn(text);
        else _work.Info(text);
    }

    static string? ParentOf(string path) => Path.GetDirectoryName(path.TrimEnd('\\')) is { Length: > 0 } parent ? parent : null;

    void UpdateCrumbs()
    {
        if (ReferenceEquals(_crumbsFor, _tree.ViewRoot)) return;
        _crumbsFor = _tree.ViewRoot;
        FitCrumbs();
    }

    /// <summary>
    /// Ścieżka nad drzewem ma stałą wysokość: foldery, które się w niej nie mieszczą, są pod „…” na początku.
    /// Foldery nad miejscem startu analizy też tu są, klik zaczyna od nich nową analizę.
    /// </summary>
    void FitCrumbs()
    {
        var links = new List<(string Name, string Tip, Action Go, bool Outside)>();
        for (var p = ParentOf(_scanner.Root.FullPath); p != null; p = ParentOf(p))
        {
            string target = p;
            var caption = p.Length <= 3 ? p : Path.GetFileName(p);
            links.Insert(0, (caption, L.T($"Analizuj {p} (nowe skanowanie)"), () => AnalyzeOther(target), true));
        }
        bool outside = links.Count > 0;
        var chain = _tree.Breadcrumb;
        string NameOf(int i) => i == 0 ? (outside ? chain[i].Name : chain[i].FullPath) : chain[i].Name;
        for (int i = 0; i < chain.Count - 1; i++)
        {
            var node = chain[i];
            links.Add((NameOf(i), node.FullPath, () => SetViewRoot(node), false));
        }
        _here.Text = PathUtil.Printable(NameOf(chain.Count - 1)); // układ: jedna linia o stałej wysokości w pasku ścieżki

        // Od końca, bo najbliższe foldery są najważniejsze; bieżący ma dostać co najmniej jedną trzecią miejsca.
        double room = _path.ActualWidth * 2 / 3 - CrumbWidth("…");
        int first = links.Count;
        while (first > 0 && (room -= CrumbWidth(links[first - 1].Name)) >= 0) first--;
        var shown = new List<UIElement>();
        if (first > 0)
        {
            var hidden = links[..first];
            TextBlock? more = null;
            more = Crumb("…", L.T("Pokaż foldery wyżej"), () =>
            {
                var menu = new ContextMenu { PlacementTarget = more };
                foreach (var h in hidden)
                {
                    var item = new MenuItem { Header = PathUtil.Printable(h.Name).Replace("_", "__"), ToolTip = h.Tip };
                    item.Click += (_, _) => h.Go();
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
            });
            Show(more);
        }
        foreach (var link in links[first..])
        {
            var b = Crumb(PathUtil.Printable(link.Name), link.Tip, link.Go);
            if (link.Outside) b.Opacity = 0.75;
            Show(b);
        }
        _crumbs.ItemsSource = shown;

        void Show(TextBlock b)
        {
            shown.Add(b);
            var arrow = Pieces.Text("›", CrumbSize, muted: true);
            arrow.VerticalAlignment = VerticalAlignment.Center;
            arrow.Margin = new Thickness(CrumbGap, 0, CrumbGap, 0);
            shown.Add(arrow);
        }
    }

    const double CrumbSize = 14, CrumbGap = 7;

    double CrumbWidth(string name)
    {
        var text = new FormattedText(name + "›", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(_here.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), CrumbSize, System.Windows.Media.Brushes.Black, 1);
        return Math.Ceiling(text.WidthIncludingTrailingWhitespace) + 2 * CrumbGap + 4;
    }

    static TextBlock Crumb(string name, string tip, Action go)
    {
        var link = new Hyperlink(new Run(name));
        link.SetResourceReference(TextElement.ForegroundProperty, "E3AccentTextBrush");
        link.Click += (_, _) => go();
        return new TextBlock(link) { FontSize = CrumbSize, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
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
            // Bez zaznaczenia: inaczej podmiana listy przenosiłaby zaznaczenie w drzewie, a Delete wyrzucałby ten plik.
            SetItems(_topGrid, topFiles);
            SetItems(_extGrid, exts);
            _listsNote.Text = L.T($"Największe pliki i typy plików w: {root.FullPath}"); // układ: jedna linia obok nazw kart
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
        _hint.Text = Hint; // układ: jedna linia o stałej wysokości w stopce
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
                else if (ParentOf(_scanner.Root.FullPath) is { } parent) AnalyzeOther(parent);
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
                else if (ParentOf(_scanner.Root.FullPath) is { } parent)
                    AnalyzeOther(parent); // ponad folder startu: nowa analiza folderu nadrzędnego
                break;
            case Key.Delete:
                if (DiskUsageText.WhyNotDelete(row, _scanner) is { } why) _hint.Text = L.T($"Nie można usunąć: {why}"); // układ: jedna linia o stałej wysokości
                else _ = DeleteAsync(row);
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
        bool busy = _scanner.IsRunning;
        string wait = L.T("poczekaj, aż skończy się skanowanie");
        void AddUnless(string? why, string header, Action action, string? gesture = null) => Add(why == null ? header : $"{header} ({why})", action, why == null, gesture);
        Add(L.T("Pokaż w folderze"), () => RevealInPanel(row));
        if (row.IsFile) Add(L.T("Otwórz"), () => OpenFile(path), gesture: "Enter");
        if (row.IsFolder && !ReferenceEquals(row.Node, _tree.ViewRoot)) Add(L.T("Pokaż tylko ten folder"), () => SetViewRoot(row.Node), gesture: "Enter");
        Add(L.T("Kopiuj ścieżkę"), () => CopyPath(path), gesture: "Ctrl+C");
        cm.Items.Add(new Separator());
        if (!row.IsGroup) AddUnless(DiskUsageText.WhyNotDelete(row, _scanner), L.T("Przenieś do Kosza"), () => _ = DeleteAsync(row), "Delete");
        if (!row.IsFile) AddUnless(busy ? wait : null, L.T("Skanuj ten folder ponownie"), () => StartScan(row.Node), "F5");
        if (row.IsFolder) AddUnless(busy ? wait : null, L.T("Raport do czatu AI…"), () => ShowReport(row.Node));
        cm.IsOpen = true;
    }

    /// <summary>Raport do czatu AI z folderu tej analizy (bez ponownego skanowania).</summary>
    void ShowReport(DiskNode node)
    {
        if (!_scanner.IsRunning) new DiskReportDialog(_scanner, node) { Owner = this }.Show();
    }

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

    void CopyPath(string path)
    {
        try
        {
            Clipboard.SetText(path);
            _hint.Text = L.T("Skopiowano ścieżkę"); // układ: jedna linia o stałej wysokości w stopce
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            _hint.Text = L.T("Schowek jest zajęty przez inny program. Spróbuj jeszcze raz.");
        }
    }
}
