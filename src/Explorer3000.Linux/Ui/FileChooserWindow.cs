using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Linux.Services.Portal;
using Explorer3000.Linux.Services.X11;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Portal;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Okno otwierania i zapisu plików dla innych programów (backend portalu, proces <c>--portal</c>).
/// Po lewej miejsca Explorer3000 (foldery paneli, przypięte, ulubione), w środku lista plików jak w panelu.
/// Zwraca tylko to, co wybrał użytkownik. „Okno systemowe” oddaje wywołanie backendowi gtk.
/// </summary>
public sealed class FileChooserWindow : Window
{
    readonly FileChooserRequest _r;
    readonly AppConfig _cfg;
    readonly PortalState _state;
    readonly MimeGlobs _mime;
    readonly TaskCompletionSource<ChooserOutcome> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    readonly TextBox _pathBox = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _search = new() { PlaceholderText = L.T("Szukaj w folderze"), Width = 200, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly DataGrid _grid;
    readonly StackPanel _places = new() { Spacing = 1, Margin = new Thickness(4, 6) };
    readonly TextBox _name = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _picked = Steady.Line(Look.Text("", 13));
    readonly ComboBox _filter = Steady.Choice(new() { MinWidth = 220, VerticalAlignment = VerticalAlignment.Center, PlaceholderText = L.T("Wszystkie pliki"), Margin = new Thickness(8, 0, 0, 0) }, max: 320);
    readonly ListMessage _message = new();
    bool _replaces; // zapis zastąpi istniejący plik
    readonly TextBlock _hint = Steady.Line(new TextBlock { FontSize = 12, Foreground = Look.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0) });
    readonly Button _accept = new() { MinWidth = 110, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
    readonly List<(PortalChoice Choice, Control Control)> _choiceControls = new();
    readonly Stack<string> _back = new();

    string _folder = "/";
    bool _showHidden;
    int _generation;
    List<FileItem> _items = new();
    int _hidden;
    bool _loading;
    string _sortKey = "Name";
    bool _sortDesc;
    bool _finished;

    public Task<ChooserOutcome> Result => _done.Task;

    bool IsSave => _r.Mode == ChooserMode.Save;
    bool PicksFolder => _r.Directory; // także SaveFiles (wybór folderu docelowego)

    public FileChooserWindow(FileChooserRequest request, AppConfig cfg, PortalState state, MimeGlobs mime)
    {
        _r = request;
        _cfg = cfg;
        _state = state;
        _mime = mime;
        _showHidden = cfg.ShowHidden;
        FileItem.ShowExtensions = true; // w oknie wyboru nazwy muszą być pełne

        Title = request.Title.Length > 0 ? request.Title : request.Mode switch
        {
            ChooserMode.Save => L.T("Zapisz plik"),
            ChooserMode.SaveFiles => L.T("Zapisz pliki w folderze"),
            _ => request.Directory ? L.T("Wybierz folder") : request.Multiple ? L.T("Otwórz pliki") : L.T("Otwórz plik"),
        };
        Width = Math.Clamp(state.Width ?? 940, 600, 2400);
        Height = Math.Clamp(state.Height ?? 580, 400, 1600);
        MinWidth = 600;
        MinHeight = 400;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            SelectionMode = request.Multiple ? DataGridSelectionMode.Extended : DataGridSelectionMode.Single,
            CanUserSortColumns = true,
            CanUserReorderColumns = false,
            CanUserResizeColumns = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            RowHeight = 28,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        BuildColumns();
        _grid.Styles.Add(new Style(x => x.OfType<DataGridRow>())
        {
            Setters = { new Setter(Visual.OpacityProperty, new Binding(nameof(FileItem.IsHidden)) { Converter = HiddenOpacity }) },
        });

        Content = BuildLayout();
        BuildPlaces();
        LoadMounts();
        FolderProbe.Shared.Changed += OnPlacesChanged;
        FavoriteProbe.Shared.Changed += OnPlacesChanged;
        Closed += (_, _) =>
        {
            FolderProbe.Shared.Changed -= OnPlacesChanged;
            FavoriteProbe.Shared.Changed -= OnPlacesChanged;
        };

        _grid.DoubleTapped += (_, e) =>
        {
            // Tylko na wierszu: dwuklik w nagłówek (sortowanie) albo pasek przewijania wybierał zaznaczony plik.
            if (e.Source is Visual v && v.FindAncestorOfType<DataGridRow>(includeSelf: true) != null && _grid.SelectedItem is FileItem item) ActivateItem(item);
        };
        _grid.SelectionChanged += (_, _) => OnSelectionChanged();
        _grid.Sorting += (_, e) =>
        {
            e.Handled = true;
            var key = e.Column.SortMemberPath ?? "Name";
            if (_sortKey == key) _sortDesc = !_sortDesc;
            else
            {
                _sortKey = key;
                _sortDesc = key is "Modified" or "Size";
            }
            ApplyList();
        };
        _pathBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            GoToTyped(_pathBox.Text ?? "");
        };
        _search.TextChanged += (_, _) => ApplyList();
        _name.TextChanged += (_, _) => UpdateAccept();
        _filter.SelectionChanged += (_, _) => ApplyList();

        KeyDown += OnKey;
        _grid.AddHandler(KeyDownEvent, OnGridKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => OnOpened();
        Closing += (_, _) => Finish(ChooserOutcome.Done(ChooserResult.Cancel), close: false);

        // FolderProbe: ostatni folder z zawieszonego udziału nie może zatrzymać otwierania okna.
        var start = state.StartFolder(request, FolderProbe.Exists, FolderProbe.Exists(KnownPaths.Downloads) ? KnownPaths.Downloads : KnownPaths.Profile);
        Navigate(start, remember: false);
        if (IsSave) _name.Text = request.CurrentName ?? "";
        UpdateAccept();
    }

    // ------------------------------------------------------------------ układ

    Control BuildLayout()
    {
        // Pasek górny: ← ↑ ścieżka, szukaj.
        var top = new DockPanel { Margin = new Thickness(8, 8, 8, 4) };
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 6, 0) };
        nav.Children.Add(Look.Button("←", GoBack, L.T("Wstecz (Alt+←)")));
        nav.Children.Add(Look.Button("↑", GoUp, L.T("Folder wyżej (Alt+↑)")));
        DockPanel.SetDock(nav, Dock.Left);
        DockPanel.SetDock(_search, Dock.Right);
        top.Children.Add(nav);
        top.Children.Add(_search);
        top.Children.Add(_pathBox);

        // Dół: nazwa (zapis), filtr, wybory, przyciski.
        var bottom = new StackPanel { Spacing = 8, Margin = new Thickness(12, 6, 12, 12) };
        var nameRow = new DockPanel();
        if (IsSave)
        {
            var label = Look.Text(L.T("Nazwa:"), 13);
            label.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(label, Dock.Left);
            nameRow.Children.Add(label);
        }
        if (_r.Filters.Count > 0 && !_r.Directory)
        {
            _filter.ItemsSource = _r.Filters;
            _filter.SelectedIndex = Math.Max(0, _r.CurrentFilter is { } cf ? _r.Filters.FindIndex(f => f.SameAs(cf)) : 0);
            DockPanel.SetDock(_filter, Dock.Right);
            nameRow.Children.Add(_filter);
        }
        nameRow.Children.Add(IsSave ? _name : _picked);
        bottom.Children.Add(nameRow);

        if (_r.Choices.Count > 0)
        {
            var choices = new WrapPanel();
            foreach (var c in _r.Choices)
            {
                Control control;
                if (c.IsCheckBox)
                {
                    control = new CheckBox { Content = c.Label, IsChecked = c.Initial == "true", Margin = new Thickness(0, 0, 16, 0) };
                }
                else
                {
                    var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 16, 0) };
                    sp.Children.Add(Look.Text(c.Label + ":", 13));
                    var combo = Steady.Choice(new ComboBox { ItemsSource = c.Options.Select(o => o.Label).ToList(), SelectedIndex = Math.Max(0, c.Options.ToList().FindIndex(o => o.Id == c.Initial)) });
                    sp.Children.Add(combo);
                    control = sp;
                }
                choices.Children.Add(control);
                _choiceControls.Add((c, control));
            }
            bottom.Children.Add(choices);
        }

        var buttons = new DockPanel();
        var system = Look.Button(L.T("Okno systemowe"), () => Finish(ChooserOutcome.SystemDialog), L.T("Zwykłe okno wyboru pliku (GTK) zamiast Explorer3000"));
        DockPanel.SetDock(system, Dock.Left);
        buttons.Children.Add(system);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        _accept.Classes.Add("accent");
        // układ: napis ustawia się raz, przy budowaniu okna
        _accept.Content = _r.AcceptLabel ?? (IsSave ? L.T("Zapisz") : _r.Mode == ChooserMode.SaveFiles ? L.T("Zapisz tutaj") : _r.Directory ? L.T("Wybierz folder") : L.T("Otwórz"));
        _accept.Click += (_, _) => _ = Accept();
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Finish(ChooserOutcome.Done(ChooserResult.Cancel));
        right.Children.Add(_accept);
        right.Children.Add(cancel);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        buttons.Children.Add(_hint);
        bottom.Children.Add(buttons);

        var places = new ScrollViewer { Content = _places, Width = 220 };
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*") };
        var gridBorder = new Border { Child = new Panel { Children = { _grid, _message } }, BorderBrush = Look.Stroke, BorderThickness = new Thickness(1, 0, 0, 0) };
        Grid.SetColumn(gridBorder, 1);
        split.Children.Add(places);
        split.Children.Add(gridBorder);

        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(top);
        dock.Children.Add(bottom);
        dock.Children.Add(split);
        return dock;
    }

    static readonly IBrush FolderBrush = Look.FolderBrush;

    List<MountInfo> _mounts = new();
    List<GvfsMount> _gvfs = new();

    /// <summary>Dyski w tle (przy zawieszonym udziale odczyt trwa minutami); lista miejsc rysuje się drugi raz.</summary>
    async void LoadMounts()
    {
        try
        {
            (_mounts, _gvfs) = await Task.Run(() => (Mounts.List(), Gvfs.List()));
            BuildPlaces();
        }
        catch
        {
            // lista dysków jest dodatkiem
        }
    }

    void OnPlacesChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(BuildPlaces);

    void BuildPlaces()
    {
        // układ: lista miejsc ma stałą szerokość i przewija się w środku, a zmienia się tylko z folderami na dysku
        _places.Children.Clear();
        void Header(string text)
        {
            var t = Look.Text(text, 11, bold: true, muted: true);
            t.Margin = new Thickness(8, _places.Children.Count == 0 ? 2 : 10, 0, 2);
            _places.Children.Add(t);
        }
        void Place(string label, string path, Geometry icon, IBrush brush, bool isFile = false)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            sp.Children.Add(Look.Icon(icon, brush, 14));
            sp.Children.Add(new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170, VerticalAlignment = VerticalAlignment.Center });
            var b = new Border { Child = sp, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent };
            ToolTip.SetTip(b, path);
            b.PointerEntered += (_, _) => b.Background = Look.Hover;
            b.PointerExited += (_, _) => b.Background = Brushes.Transparent;
            b.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                if (isFile) PickFavorite(path);
                else Navigate(path);
            };
            _places.Children.Add(b);
        }

        var open = OpenFolders.FromConfig(_cfg, FolderProbe.Exists, 10);
        if (open.Count > 0)
        {
            Header(L.T("OTWARTE W EXPLORER3000"));
            foreach (var p in open) Place(PathUtil.DisplayName(p), p, Look.FolderGeo, FolderBrush);
        }
        if (Places.Pinned(_cfg, FolderProbe.Exists) is { } pinned)
        {
            Header(L.T("PRZYPIĘTE"));
            string sub = "";
            foreach (var p in pinned.Items)
            {
                // Grupa przypiętych jako mały podtytuł nad jej pierwszym folderem („Praca › Klienci”).
                if (p.Sub != sub && (sub = p.Sub).Length > 0)
                {
                    var t = Look.Text(sub, 11, muted: true);
                    t.TextWrapping = TextWrapping.NoWrap;
                    t.TextTrimming = TextTrimming.CharacterEllipsis;
                    t.Margin = new Thickness(10, 4, 4, 1);
                    _places.Children.Add(t);
                }
                Place(p.Name, p.Path, Look.FolderGeo, FolderBrush);
            }
        }
        if (_r.Mode == ChooserMode.Open && !_r.Directory)
        {
            var favs = _cfg.Favorites
                .Select(f => (Fav: f, Path: FavoriteProbe.Resolve(f, out _)))
                .Where(t => t.Path != null)
                .Take(12).ToList();
            if (favs.Count > 0)
            {
                Header(L.T("ULUBIONE"));
                foreach (var (fav, path) in favs) Place(FavoritesStore.DisplayName(fav), path!, Look.FileGeo, Look.Muted, isFile: true);
            }
        }

        // Sekcje jak w pasku bocznym Explorer3000: Ten komputer, katalog domowy, Chmura, Sieć.
        foreach (var g in Places.Sections(_cfg, _mounts, _gvfs))
        {
            Header(g.Title.ToUpper());
            foreach (var p in g.Items)
            {
                var (icon, brush) = p.Kind switch
                {
                    PlaceKind.Home => (Look.HomeGeo, Look.Muted),
                    PlaceKind.UserDir => (Look.FolderGeo, FolderBrush),
                    PlaceKind.Cloud => (Look.CloudGeo, Look.AccentText),
                    PlaceKind.Network => (Look.DriveGeo, Look.AccentText),
                    _ => (Look.DriveGeo, Look.Muted),
                };
                Place(p.Name, p.Path, icon, brush);
            }
        }
    }

    void BuildColumns()
    {
        var name = new DataGridTemplateColumn
        {
            Header = L.T("Nazwa"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 160,
            CanUserSort = true,
            SortMemberPath = "Name",
            CellTemplate = new FuncDataTemplate<FileItem>((item, _) =>
            {
                var icon = new AvPath { Width = 16, Height = 16, Stretch = Stretch.Uniform, Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                icon.Bind(AvPath.DataProperty, new Binding { Converter = new Avalonia.Data.Converters.FuncValueConverter<FileItem?, Geometry>(Look.GeometryFor) });
                icon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new Binding { Converter = new Avalonia.Data.Converters.FuncValueConverter<FileItem?, IBrush>(Look.BrushFor) });
                var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                text.Bind(TextBlock.TextProperty, new Binding(nameof(FileItem.Name)));
                return new ShrinkRow(text, icon, text) { VerticalAlignment = VerticalAlignment.Center };
            }, supportsRecycling: true),
        };
        _grid.Columns.Add(name);
        void Text(string key, string header, string binding, double width)
        {
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(binding),
                Width = new DataGridLength(width),
                CanUserSort = true,
                SortMemberPath = key,
            });
        }
        Text("Modified", L.T("Data modyfikacji"), nameof(FileItem.ModifiedText), 150);
        Text("Type", L.T("Typ"), nameof(FileItem.TypeName), 110);
        Text("Size", L.T("Rozmiar"), nameof(FileItem.SizeText), 100);
        _grid.SizeChanged += (_, e) => FitColumns(e.NewSize.Width);
    }

    static readonly Avalonia.Data.Converters.FuncValueConverter<bool, double> HiddenOpacity = new(h => h ? 0.55 : 1.0);

    // ------------------------------------------------------------------ nawigacja i lista

    void Navigate(string path, bool remember = true)
    {
        path = path.Length > 1 ? path.TrimEnd('/') : path;
        if (!PosixPath.IsAbsolute(path)) return;
        if (remember && path != _folder) _back.Push(_folder);
        _folder = path;
        _pathBox.Text = path;
        _search.Text = "";
        Load();
    }

    void GoBack()
    {
        while (_back.Count > 0)
        {
            var p = _back.Pop();
            if (Directory.Exists(p))
            {
                Navigate(p, remember: false);
                return;
            }
        }
    }

    void GoUp()
    {
        if (_folder == "/") return;
        Navigate(PosixPath.Parent(_folder));
    }

    /// <summary>Wpisana ścieżka: folder → przejdź; plik w otwieraniu → wybierz; w zapisie → folder + nazwa.</summary>
    void GoToTyped(string text)
    {
        text = text.Trim();
        if (text.StartsWith("~/") || text == "~") text = KnownPaths.Profile + text[1..];
        if (!PosixPath.IsAbsolute(text)) text = PosixPath.Combine(_folder, text);
        text = PosixPath.Normalize(text);
        if (Directory.Exists(text))
        {
            Navigate(text);
            return;
        }
        var parent = PosixPath.Parent(text);
        if (Directory.Exists(parent))
        {
            if (IsSave)
            {
                Navigate(parent);
                _name.Text = PosixPath.FileName(text);
                return;
            }
            if (File.Exists(text) && !PicksFolder)
            {
                Navigate(parent);
                SelectByName(PosixPath.FileName(text));
                _ = Accept();
                return;
            }
        }
        // Wpisany tekst zostaje do poprawienia, a powód stoi na dole.
        _hint.Foreground = Look.Error;
        _hint.Text = L.F("Nie ma takiego folderu ani pliku: {0}", PathUtil.Printable(text));
    }

    void Load()
    {
        int gen = ++_generation;
        var folder = _folder;
        bool hidden = _showHidden;
        _loading = true;
        _items = new List<FileItem>();
        _grid.ItemsSource = null;
        _message.Hide();
        DispatcherTimer.RunOnce(() =>
        {
            if (_loading && gen == _generation) _message.Show(L.T("Wczytuję folder…"));
        }, TimeSpan.FromMilliseconds(300)); // krótkie wczytywanie obywa się bez napisu, który by tylko mignął
        UpdateAccept();
        Task.Run(() =>
        {
            var list = new List<FileItem>();
            int skipped = 0;
            string? error = null;
            try
            {
                var dir = new DirectoryInfo(folder);
                foreach (var e in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false }))
                {
                    if (!FileItem.Visible(e.Attributes, e.Name, hidden))
                    {
                        skipped++;
                        continue;
                    }
                    bool isDir = (e.Attributes & FileAttributes.Directory) != 0;
                    if (!isDir && e.LinkTarget != null)
                    {
                        try { isDir = Directory.Exists(e.FullName); } catch { }
                    }
                    var item = new FileItem
                    {
                        Name = e.Name,
                        FullPath = e.FullName,
                        IsDirectory = isDir,
                        Modified = FileDate.Shown(e),
                        Attributes = e.Attributes,
                        Size = !isDir && e is FileInfo fi ? fi.Length : null,
                    };
                    item.TypeName = Look.TypeName(item);
                    list.Add(item);
                    if (list.Count > 50000) break;
                }
            }
            catch (Exception ex)
            {
                error = ex is UnauthorizedAccessException ? L.T("Brak uprawnień do tego folderu. Należy do innego użytkownika albo jest chroniony.") : SystemMessages.Explain(ex);
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (gen != _generation) return;
                _loading = false;
                (_items, _hidden) = (list, skipped);
                ApplyList();
                if (error != null)
                    _message.Show(L.T("Nie da się otworzyć tego folderu"), error, Look.Button(L.T("Spróbuj ponownie"), Load), Look.Button(L.T("Przejdź wyżej"), GoUp));
            });
        });
    }

    FileFilterMatcher? CurrentMatcher() =>
        _filter.SelectedItem is PortalFilter f ? new FileFilterMatcher(f, _mime) : null;

    void ApplyList()
    {
        if (_loading) return;
        var matcher = CurrentMatcher();
        var q = _search.Text?.Trim() ?? "";
        IEnumerable<FileItem> items = _items;
        if (PicksFolder) items = items.Where(i => i.IsDirectory);
        else if (matcher is { AllowsAll: false } m) items = items.Where(i => i.IsDirectory || m.Matches(i.Name));
        if (q.Length > 0) items = items.Where(i => i.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        var sorted = items.ToList();
        sorted.Sort((a, b) => FileItem.Compare(a, b, _sortKey, _sortDesc));
        _grid.ItemsSource = sorted;
        UpdateHeaders();
        if (sorted.Count > 0) _message.Hide();
        else if (q.Length > 0) _message.Show(L.T("Nic nie pasuje do wyszukiwania"), "", Look.Button(L.T("Pokaż wszystko"), () => _search.Text = ""));
        else if (_items.Count > 0 && PicksFolder) _message.Show(L.T("Nie ma tu innych folderów"), L.T("Możesz wybrać ten, który jest otwarty."));
        else if (_items.Count > 0) _message.Show(L.T("Nie ma tu plików tego rodzaju"), L.F("Lista pokazuje tylko: {0}", _filter.SelectedItem), Look.Button(L.T("Pokaż wszystkie pliki"), () => _filter.SelectedIndex = -1));
        else if (_hidden > 0) _message.Show(L.T("Są tu tylko ukryte pliki"), L.F("Ukryte pliki i foldery w tym miejscu: {0}. Ich nazwy zaczynają się od kropki.", _hidden), Look.Button(L.T("Pokaż ukryte"), ToggleHidden));
        else _message.Show(L.T("Folder jest pusty"));
        UpdateAccept();
    }

    void ToggleHidden()
    {
        _showHidden = !_showHidden;
        Load();
    }

    void UpdateHeaders()
    {
        foreach (var col in _grid.Columns)
        {
            var key = col.SortMemberPath;
            var title = key switch { "Name" => L.T("Nazwa"), "Modified" => L.T("Data modyfikacji"), "Type" => L.T("Typ"), "Size" => L.T("Rozmiar"), _ => key ?? "" };
            col.Header = key == _sortKey ? GridSort.Marked(title, _sortDesc) : title;
        }
    }

    /// <summary>W wąskim oknie nazwa i data są ważniejsze niż typ i rozmiar. Zależy tylko od szerokości listy.</summary>
    void FitColumns(double width)
    {
        foreach (var col in _grid.Columns)
            col.IsVisible = col.SortMemberPath switch { "Type" => width >= 560, "Size" => width >= 440, _ => true };
    }

    void SelectByName(string name)
    {
        // Lista wczytuje się w tle: zaznaczenie po jej nadejściu.
        void Apply()
        {
            if (_grid.ItemsSource is IEnumerable<FileItem> items && items.FirstOrDefault(i => i.Name == name) is { } it)
            {
                _grid.SelectedItem = it;
                _grid.ScrollIntoView(it, null);
            }
        }
        Apply();
        Dispatcher.UIThread.Post(Apply, DispatcherPriority.Background);
    }

    void PickFavorite(string path)
    {
        var parent = PosixPath.Parent(path);
        if (!Directory.Exists(parent)) return;
        Navigate(parent);
        var name = PosixPath.FileName(path);
        int gen = _generation;
        // Po wczytaniu listy zaznacz plik (filtr mógłby go schować: wtedy pokaż wszystko).
        void TrySelect(int attempt)
        {
            if (gen != _generation || attempt > 20) return;
            if (_items.Count == 0 && attempt < 20)
            {
                DispatcherTimer.RunOnce(() => TrySelect(attempt + 1), TimeSpan.FromMilliseconds(50));
                return;
            }
            if (_grid.ItemsSource is IEnumerable<FileItem> items && !items.Any(i => i.Name == name) && _r.Filters.Count > 0)
                _filter.SelectedIndex = -1;
            SelectByName(name);
        }
        TrySelect(0);
    }

    List<FileItem> Selected() => _grid.SelectedItems.OfType<FileItem>().ToList();

    void OnSelectionChanged()
    {
        if (IsSave && Selected() is [{ IsDirectory: false } file])
            _name.Text = file.Name;
        UpdateAccept();
    }

    void UpdateAccept()
    {
        var sel = Selected();
        _replaces = false;
        var (can, hint) = Next(sel);
        Pieces.Enable(_accept, can, hint);
        _hint.Foreground = _replaces ? Look.Warning : Look.Muted;
        _hint.Text = hint;
        _picked.Text = sel switch
        {
            [] => "",
            [{ } one] => PathUtil.Printable(one.Name),
            _ => L.F("Zaznaczone: {0}", string.Join(", ", sel.Select(i => PathUtil.Printable(i.Name)))),
        };
    }

    /// <summary>Czy da się zatwierdzić i co się wtedy stanie, a gdy się nie da, czego brakuje.</summary>
    (bool Can, string Hint) Next(List<FileItem> sel)
    {
        if (IsSave)
        {
            var name = (_name.Text ?? "").Trim();
            if (name.Length == 0) return sel is [{ IsDirectory: true } dir] ? (true, Enters(dir)) : (false, L.T("Wpisz nazwę pliku."));
            if (name.Contains('/'))
            {
                // Dysku nie pytamy przy każdej literze: czy folder istnieje, okaże się przy zapisie.
                var full = PosixPath.Normalize(PosixPath.IsAbsolute(name) ? name : PosixPath.Combine(_folder, name));
                return name.EndsWith('/') ? (true, L.F("Przejdzie do: {0}", PathUtil.Printable(full)))
                    : NameRules.File(PosixPath.FileName(full)) is { } bad ? (false, bad)
                    : (true, L.F("Zapisze w: {0} (brakujący folder utworzy, ale najpierw zapyta)", PathUtil.Printable(PosixPath.Parent(full) ?? "/")));
            }
            if (NameRules.File(name) is { } why) return (false, why);
            var there = _items.FirstOrDefault(i => i.Name == name);
            if (there is { IsDirectory: true }) return (true, Enters(there));
            _replaces = there != null;
            return (true, there != null ? L.T("Plik o tej nazwie już tu jest. Program zapyta, czy go zastąpić.") : L.F("Zapisze w: {0}", PathUtil.Printable(_folder)));
        }
        if (PicksFolder)
        {
            var folder = PathUtil.Printable(sel is [{ IsDirectory: true } d, ..] ? d.FullPath : _folder);
            return (true, _r.Mode == ChooserMode.SaveFiles ? L.F("Zapisze w: {0}", folder) : L.F("Wybierasz: {0}", folder));
        }
        if (sel.Count == 0) return (false, _r.Multiple ? L.T("Zaznacz na liście jeden plik albo kilka (z Ctrl).") : L.T("Zaznacz plik na liście."));
        return (true, sel is [{ IsDirectory: true } only] ? Enters(only) : L.F("Zaznaczone: {0}", Fmt.Count(sel.Count(i => !i.IsDirectory))));

        static string Enters(FileItem dir) => L.F("Otworzy folder „{0}”", PathUtil.Printable(dir.Name));
    }

    void ActivateItem(FileItem item)
    {
        if (item.IsDirectory)
        {
            Navigate(item.FullPath);
            return;
        }
        if (PicksFolder) return;
        if (IsSave) _name.Text = item.Name;
        _ = Accept();
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Finish(ChooserOutcome.Done(ChooserResult.Cancel));
        }
        else if (e.Key == Key.H && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            ToggleHidden();
        }
        else if (e.Key == Key.L && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _pathBox.Focus();
            _pathBox.SelectAll();
        }
        else if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            GoBack();
        }
        else if (e.Key == Key.Up && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            GoUp();
        }
        else if (e.Key == Key.Back && !(e.Source is TextBox))
        {
            e.Handled = true;
            GoUp();
        }
    }

    /// <summary>Enter na liście, przed samą listą: DataGrid zjadał go i tylko schodził o wiersz niżej, więc nic nie wybierał.</summary>
    void OnGridKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        if (Selected() is [{ IsDirectory: true } dir]) Navigate(dir.FullPath);
        else _ = Accept();
    }

    // ------------------------------------------------------------------ wynik

    async Task Accept()
    {
        if (_finished) return;
        var sel = Selected();
        List<string> paths;
        switch (_r.Mode)
        {
            case ChooserMode.Save:
                {
                    var name = (_name.Text ?? "").Trim();
                    if (name.Length == 0)
                    {
                        if (sel is [{ IsDirectory: true } d]) Navigate(d.FullPath);
                        return;
                    }
                    var folder = _folder;
                    if (name.Contains('/'))
                    {
                        // Ścieżka w polu nazwy (jak w GTK): folder + nazwa.
                        var full = PosixPath.Normalize(PosixPath.IsAbsolute(name) ? name : PosixPath.Combine(_folder, name));
                        if (Directory.Exists(full))
                        {
                            Navigate(full);
                            _name.Text = "";
                            return;
                        }
                        folder = PosixPath.Parent(full);
                        name = PosixPath.FileName(full);
                        if (!Directory.Exists(folder))
                        {
                            if (!await Dialogs.Confirm(this, L.T("Nie ma takiego folderu"), L.F("Folderu „{0}” jeszcze nie ma.\n\nUtworzyć go i zapisać w nim plik?", PathUtil.Printable(folder)), L.T("Utwórz folder"), L.T("Anuluj"))) return;
                            try { Directory.CreateDirectory(folder); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                if (await Dialogs.Retry(this, L.T("Nowy folder"), L.T($"Nie udało się utworzyć folderu:\n{ex.Message}") + "\n\n" + L.T("Sprawdź, czy możesz tu zapisywać, albo wpisz inny folder.")))
                                    await Accept();
                                return;
                            }
                        }
                    }
                    if (!FileChooserRequest.IsValidFileName(name))
                    {
                        await Dialogs.Info(this, L.T("Zapisz plik"), NameRules.File(name) ?? L.T("Ta nazwa ma znaki, których nie wolno używać w nazwie pliku. Wpisz inną."));
                        return;
                    }
                    var path = PosixPath.Combine(folder, name);
                    if (Directory.Exists(path))
                    {
                        Navigate(path);
                        _name.Text = "";
                        return;
                    }
                    if (File.Exists(path) &&
                        !await Dialogs.Confirm(this, L.T("Plik już istnieje"), L.T($"Plik „{PathUtil.Printable(name)}” już istnieje w folderze „{PathUtil.Printable(folder)}”.\n\nZastąpić go?"), L.T("Zastąp"), L.T("Anuluj"), danger: true))
                        return;
                    paths = new List<string> { path };
                    break;
                }
            case ChooserMode.SaveFiles:
                {
                    var folder = sel is [{ IsDirectory: true } d] ? d.FullPath : _folder;
                    paths = _r.Files.Select(f => PosixPath.Combine(folder, f)).ToList();
                    var existing = paths.Where(File.Exists).Select(PosixPath.FileName).ToList();
                    if (existing.Count > 0 &&
                        !await Dialogs.Confirm(this, L.T("Pliki już istnieją"),
                            L.T($"W folderze „{PathUtil.Printable(folder)}” już istnieje: {string.Join(", ", existing.Take(5).Select(n => PathUtil.Printable(n)))}{(existing.Count > 5 ? L.T($" i {existing.Count - 5} innych") : "")}.\n\nZastąpić?"),
                            L.T("Zastąp"), L.T("Anuluj"), danger: true))
                        return;
                    if (paths.Count == 0) paths.Add(folder); // bez listy plików: sam folder
                    break;
                }
            default:
                if (PicksFolder)
                {
                    var dirs = sel.Where(i => i.IsDirectory).Select(i => i.FullPath).ToList();
                    paths = dirs.Count > 0 ? dirs : new List<string> { _folder };
                    if (!_r.Multiple) paths = paths.Take(1).ToList();
                }
                else
                {
                    if (sel is [{ IsDirectory: true } d])
                    {
                        Navigate(d.FullPath);
                        return;
                    }
                    paths = sel.Where(i => !i.IsDirectory).Select(i => i.FullPath).ToList();
                    if (paths.Count == 0) return;
                    if (!_r.Multiple) paths = paths.Take(1).ToList();
                }
                break;
        }

        var choices = new List<(string, string)>();
        foreach (var (c, control) in _choiceControls)
        {
            if (control is CheckBox cb) choices.Add((c.Id, cb.IsChecked == true ? "true" : "false"));
            else if (control is StackPanel sp && sp.Children.OfType<ComboBox>().FirstOrDefault() is { } combo && combo.SelectedIndex >= 0 && combo.SelectedIndex < c.Options.Count)
                choices.Add((c.Id, c.Options[combo.SelectedIndex].Id));
        }

        // Następnym razem ten program zacznie tam, gdzie skończył (przy zapisie: folder pliku).
        var remember = _r.Mode == ChooserMode.Open ? _folder : PosixPath.Parent(paths[0]);
        _state.Remember(_r.AppId, remember);
        var filter = _filter.SelectedItem as PortalFilter;
        Finish(ChooserOutcome.Done(new ChooserResult(ChooserResult.Success, paths.Select(FileUri.FromPath).ToList(), choices, filter)));
    }

    void Finish(ChooserOutcome outcome, bool close = true)
    {
        if (_finished) return;
        _finished = true;
        if (WindowState == WindowState.Normal)
        {
            _state.Width = Bounds.Width;
            _state.Height = Bounds.Height;
        }
        _done.TrySetResult(outcome);
        if (close) Close();
    }

    /// <summary>Program zamknął zapytanie (Request.Close).</summary>
    public void CloseByCaller() => Finish(ChooserOutcome.Done(ChooserResult.Cancel));

    void OnOpened()
    {
        // Nad oknem programu, który prosi o plik (x11:XID): podrzędne i wyśrodkowane.
        if (_r.ParentXid is { } parent && TryGetPlatformHandle()?.Handle is { } own && own != IntPtr.Zero)
        {
            try
            {
                X11Window.SetTransientFor(own, parent);
                if (X11Window.Geometry(parent) is { } g)
                {
                    double scale = RenderScaling;
                    int w = (int)(Bounds.Width * scale), h = (int)(Bounds.Height * scale);
                    Position = new PixelPoint(g.X + (g.Width - w) / 2, Math.Max(g.Y, g.Y + (g.Height - h) / 3));
                }
            }
            catch
            {
                // tylko wygoda: bez tego okno jest na środku ekranu
            }
        }
        Activate();
        if (IsSave)
        {
            _name.Focus();
            var n = _name.Text ?? "";
            var dot = n.LastIndexOf('.');
            _name.SelectionStart = 0;
            _name.SelectionEnd = dot > 0 ? dot : n.Length;
        }
        else
        {
            _grid.Focus();
        }
    }
}
