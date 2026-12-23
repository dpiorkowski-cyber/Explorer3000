using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Wersje zadania (4.10): po lewej drzewo folderów i plików, które mają wersje, po prawej wersje wybranego pliku
/// (albo wszystkie w wybranym folderze) z przywracaniem. Na dole „Stan na dzień”: przywrócenie stanu folderu
/// z wybranej chwili, z podglądem liczby plików. Jedno okno na zadanie, nie blokuje pracy.
/// </summary>
public sealed class SyncVersionsDialog : DialogBase
{
    static readonly Dictionary<string, SyncVersionsDialog> Open = new();

    /// <summary>Pokazuje okno wersji zadania (drugie wywołanie tylko wysuwa je na wierzch).</summary>
    public static void ShowFor(SyncJob job)
    {
        if (Open.TryGetValue(job.Id, out var w))
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            return;
        }
        w = new SyncVersionsDialog(job);
        Open[job.Id] = w;
        w.Closed += (_, _) => Open.Remove(job.Id);
        w.Show();
    }

    sealed class Node
    {
        public required string Name { get; init; }
        public required string Relative { get; init; }
        public bool IsFolder { get; init; }
        public List<Node> Children { get; } = new();
        public int Count { get; set; }
    }

    public sealed class Row
    {
        public required SyncVersion V { get; init; }
        public string StampText => V.Stamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        public string File => V.Relative;
        public string SizeText => Fmt.Size(V.Size);
        public long Size => V.Size;
        public DateTime Stamp => V.Stamp;
    }

    readonly SyncJob _job;
    readonly List<SyncVersionStore> _stores;
    readonly ComboBox _store = new() { MinWidth = 320, MaxWidth = 520, Margin = new Thickness(0, 0, 12, 0) };
    readonly ComboBox _target = new() { MinWidth = 260, MaxWidth = 460 };
    readonly Wpf.Ui.Controls.TextBox _filter = new() { Width = 220, Margin = new Thickness(0, 0, 12, 0) };
    readonly TextBlock _note;
    readonly TreeView _tree = new();
    readonly DataGrid _grid;
    readonly TextBlock _status;
    readonly DatePicker _date = new() { SelectedDate = DateTime.Today, Width = 150, SelectedDateFormat = DatePickerFormat.Short }; // długa data („wtorek, 22 grudnia…”) się nie mieści
    readonly System.Windows.Controls.TextBox _time = new() { Text = "23:59", Width = 60, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock _folderLabel;
    readonly Button _restore, _restoreCopy, _open, _reveal, _restoreFolder;
    readonly string _remoteNote;
    SyncVersionIndex? _index;
    Node? _selected;
    bool _busy;
    /// <summary>Przerwanie trwającego przywracania (zamykanie programu).</summary>
    CancellationToken _stop;

    SyncVersionsDialog(SyncJob job) : base(L.T($"Wersje: {job.Name}"), 1100)
    {
        _job = job;
        Height = 650;
        MinHeight = 360;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _stores = SyncVersionsBrowser.Stores(job, out var remote);
        _remoteNote = remote.Count > 0 ? L.T("Wersje dostępne tylko dla folderów na dysku (na serwerze usunięte i zastąpione pliki trafiają do kosza synchronizacji w folderze pary): ") + string.Join(", ", remote) : "";

        // Pasek: folder wersji, filtr, gdzie przywracać.
        _store.ItemsSource = _stores.Select(s => s.Label).ToList();
        _store.ToolTip = L.T("Folder wersji (strona pary, z której pochodzą wersje)");
        _target.ToolTip = L.T("Folder pary, do którego trafią przywrócone pliki");
        _filter.PlaceholderText = L.T("Filtruj pliki…");
        var storeLabel = Label(L.T("Wersje z:"), size: 13);
        storeLabel.VerticalAlignment = VerticalAlignment.Center;
        storeLabel.Margin = new Thickness(0, 0, 8, 0);
        var targetLabel = Label(L.T("Przywracaj do:"), size: 13);
        targetLabel.VerticalAlignment = VerticalAlignment.Center;
        targetLabel.Margin = new Thickness(0, 0, 8, 0);
        var refresh = new Button { Content = "⟳", Margin = new Thickness(8, 0, 0, 0), ToolTip = L.T("Odśwież") };
        refresh.Click += (_, _) => _ = Load();
        var bar = new WrapPanel { Margin = new Thickness(20, 8, 20, 0) };
        bar.Children.Add(storeLabel);
        bar.Children.Add(_store);
        bar.Children.Add(_filter);
        bar.Children.Add(targetLabel);
        bar.Children.Add(_target);
        bar.Children.Add(refresh);
        _note = Label("", secondary: true, size: 12);
        _note.Margin = new Thickness(20, 6, 20, 0);

        _tree.SelectedItemChanged += (_, _) =>
        {
            _selected = (_tree.SelectedItem as TreeViewItem)?.Tag as Node;
            ShowVersions();
        };

        _grid = new DataGrid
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
            RowHeight = 26,
            Background = Brushes.Transparent,
            RowStyle = (Style)Application.Current.FindResource("E3GridRowStyle"),
            CellStyle = (Style)Application.Current.FindResource("E3GridCellStyle"),
            Margin = new Thickness(6, 8, 20, 0),
        };
        var plain = TextStyle(HorizontalAlignment.Left);
        var right = TextStyle(HorizontalAlignment.Right);
        right.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(0, 0, 14, 0)));
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Data wersji"), Binding = new Binding(nameof(Row.StampText)), SortMemberPath = nameof(Row.Stamp), Width = new DataGridLength(170), ElementStyle = plain });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Plik"), Binding = new Binding(nameof(Row.File)), SortMemberPath = nameof(Row.File), Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = plain });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Rozmiar"), Binding = new Binding(nameof(Row.SizeText)), SortMemberPath = nameof(Row.Size), Width = new DataGridLength(100), ElementStyle = right });
        var headerTemplate = (DataTemplate)Application.Current.FindResource("SortHeaderTemplate");
        foreach (var col in _grid.Columns) col.HeaderTemplate = headerTemplate;
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.MouseDoubleClick += (_, _) => OpenSelected();

        _restore = new Button { Content = L.T("Przywróć"), Margin = new Thickness(0, 0, 8, 0), ToolTip = L.T("Wersja wraca na miejsce oryginału; bieżący plik (gdy inny) trafia najpierw do folderu wersji") };
        _restore.Click += (_, _) => _ = RestoreSelected(asCopy: false);
        _restoreCopy = new Button { Content = L.T("Przywróć jako kopię"), Margin = new Thickness(0, 0, 8, 0), ToolTip = L.T("Obok oryginału, np. plan (wersja 2026-12-17 1530).xlsx - nic nie jest nadpisywane") };
        _restoreCopy.Click += (_, _) => _ = RestoreSelected(asCopy: true);
        _open = new Button { Content = L.T("Otwórz"), Margin = new Thickness(0, 0, 8, 0) };
        _open.Click += (_, _) => OpenSelected();
        _reveal = new Button { Content = L.T("Pokaż w folderze") };
        _reveal.Click += (_, _) =>
        {
            if (_grid.SelectedItem is Row r) MainWindow.Reveal(r.V.Path);
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 8, 20, 0) };
        actions.Children.Add(_restore);
        actions.Children.Add(_restoreCopy);
        actions.Children.Add(_open);
        actions.Children.Add(_reveal);

        var rightPane = new DockPanel();
        DockPanel.SetDock(actions, Dock.Bottom);
        rightPane.Children.Add(actions);
        rightPane.Children.Add(_grid);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var treeCard = Card(_tree, new Thickness(4));
        treeCard.Margin = new Thickness(20, 8, 4, 0);
        var splitter = new GridSplitter { Width = 4, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(rightPane, 2);
        split.Children.Add(treeCard);
        split.Children.Add(splitter);
        split.Children.Add(rightPane);

        // Stan na dzień: cały folder wybrany w drzewie.
        var stateLabel = Label(L.T("Stan na dzień:"), size: 13);
        stateLabel.FontWeight = FontWeights.SemiBold;
        stateLabel.VerticalAlignment = VerticalAlignment.Center;
        stateLabel.Margin = new Thickness(0, 0, 8, 0);
        var at = Label(L.T("godz."), size: 13);
        at.VerticalAlignment = VerticalAlignment.Center;
        at.Margin = new Thickness(8, 0, 6, 0);
        _restoreFolder = new Button { Content = L.T("Przywróć stan folderu…"), Margin = new Thickness(12, 0, 12, 0), ToolTip = L.T("Każdy plik folderu wraca do zawartości z wybranej chwili. Nowsze pliki zostają, nic nie jest usuwane.") };
        _restoreFolder.Click += (_, _) => _ = RestoreFolder();
        _folderLabel = Label("", secondary: true, size: 12);
        _folderLabel.VerticalAlignment = VerticalAlignment.Center;
        var state = new WrapPanel { Margin = new Thickness(20, 10, 20, 0) };
        state.Children.Add(stateLabel);
        state.Children.Add(_date);
        state.Children.Add(at);
        state.Children.Add(_time);
        state.Children.Add(_restoreFolder);
        state.Children.Add(_folderLabel);

        _status = Label("", secondary: true, size: 12);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true };
        close.Click += (_, _) => Close();
        var folderBtn = new Button { Content = L.T("Folder wersji"), MinWidth = 120, Margin = new Thickness(0, 0, 8, 0) };
        folderBtn.Click += (_, _) =>
        {
            if (CurrentStore is not { } s) return;
            // Sam podfolder zadania, gdy już jest; inaczej folder wersji.
            var folder = Directory.Exists(s.Folder) ? s.Folder : s.Shown;
            if (Directory.Exists(folder)) MainWindow.Reveal(folder);
        };
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16), LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(folderBtn, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(folderBtn);
        footer.Children.Add(_status);

        var top = new StackPanel();
        top.Children.Add(bar);
        top.Children.Add(_note);
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(state, Dock.Bottom);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(footer);
        root.Children.Add(state);
        root.Children.Add(top);
        root.Children.Add(split);
        SetBody(root);

        _store.SelectionChanged += (_, _) =>
        {
            FillTargets();
            _ = Load();
        };
        _target.SelectionChanged += (_, _) => UpdateNote();
        _filter.TextChanged += (_, _) => BuildTree();

        if (_stores.Count > 0) _store.SelectedIndex = 0;
        else
        {
            _note.Text = _remoteNote.Length > 0 ? _remoteNote : L.T("Zadanie nie ma folderów na dysku.");
            UpdateButtons();
        }
    }

    static Style TextStyle(HorizontalAlignment align)
    {
        var s = new Style(typeof(TextBlock));
        s.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        s.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, align));
        s.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        return s;
    }

    SyncVersionStore? CurrentStore => _store.SelectedIndex >= 0 && _store.SelectedIndex < _stores.Count ? _stores[_store.SelectedIndex] : null;

    string? CurrentTarget => CurrentStore is { } s && _target.SelectedIndex >= 0 && _target.SelectedIndex < s.Targets.Count ? s.Targets[_target.SelectedIndex] : null;

    void FillTargets()
    {
        if (CurrentStore is not { } s) return;
        _target.ItemsSource = s.Targets.ToList();
        _target.SelectedIndex = Math.Max(0, s.Targets.ToList().FindIndex(t => PathUtil.SamePath(t, s.DefaultTarget)));
    }

    void UpdateNote()
    {
        var parts = new List<string>();
        if (!_job.Versioning) parts.Add(L.T("Wersjonowanie jest w tym zadaniu wyłączone - widać tylko wersje zapisane wcześniej."));
        if (CurrentStore is { } s && CurrentTarget is { } t && _job.Mode is SyncMode.Mirror or SyncMode.Update && PathUtil.SamePath(t, s.Root))
            parts.Add(L.T("Uwaga: plik przywrócony w folderze celu następna synchronizacja zastąpi plikiem ze źródła. Żeby go zachować, przywróć do lewego folderu."));
        if (_remoteNote.Length > 0) parts.Add(_remoteNote);
        _note.Text = string.Join("  ", parts);
        _note.Visibility = _note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task Load()
    {
        if (CurrentStore is not { } store) return;
        UpdateNote();
        _status.Text = L.T("Wczytywanie wersji…");
        try
        {
            _index = await Task.Run(() => SyncVersionsBrowser.Scan(store));
        }
        catch (Exception ex)
        {
            _index = null;
            _status.Text = ex.Message;
            return;
        }
        if (CurrentStore != store) return;
        _status.Text = _index.Count == 0
            ? L.T($"Brak wersji w {store.Shown}.")
            : L.T($"Wersji: {_index.Count} ({Fmt.Size(_index.Bytes)}) w {_index.Files.Count} plikach · {store.Shown}");
        BuildTree();
    }

    /// <summary>Drzewo z plików pasujących do filtra; zaznaczenie wraca na ten sam folder albo plik, gdy jeszcze jest.</summary>
    void BuildTree()
    {
        var keep = _selected?.Relative;
        var root = new Node { Name = L.T("(cały folder pary)"), Relative = "", IsFolder = true };
        if (_index != null)
        {
            foreach (var rel in _index.Filter(_filter.Text).OrderBy(r => r, StringComparer.CurrentCultureIgnoreCase))
            {
                var parts = rel.Split(Path.DirectorySeparatorChar);
                int count = _index.Files[rel].Count;
                var node = root;
                node.Count += count;
                for (int i = 0; i < parts.Length; i++)
                {
                    bool last = i == parts.Length - 1;
                    var relHere = string.Join(Path.DirectorySeparatorChar, parts.Take(i + 1));
                    var child = node.Children.FirstOrDefault(c => c.IsFolder == !last && string.Equals(c.Name, parts[i], StringComparison.OrdinalIgnoreCase));
                    if (child == null)
                    {
                        child = new Node { Name = parts[i], Relative = relHere, IsFolder = !last };
                        node.Children.Add(child);
                    }
                    child.Count += count;
                    node = child;
                }
            }
        }
        _tree.Items.Clear();
        TreeViewItem? select = null;
        TreeViewItem Item(Node n)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock { Text = n.IsFolder ? "\uE8B7" : "\uE8A5", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(new TextBlock { Text = $"{n.Name}  ({n.Count})", VerticalAlignment = VerticalAlignment.Center });
            var item = new TreeViewItem { Header = header, Tag = n, IsExpanded = n.Relative.Length == 0 };
            foreach (var c in n.Children.OrderBy(c => !c.IsFolder).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)) item.Items.Add(Item(c));
            if (keep != null && string.Equals(n.Relative, keep, StringComparison.OrdinalIgnoreCase)) select = item;
            return item;
        }
        var rootItem = Item(root);
        _tree.Items.Add(rootItem);
        select ??= rootItem;
        // Rozwinięcie drogi do zaznaczonego elementu.
        for (var p = select.Parent as TreeViewItem; p != null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
        select.IsSelected = true;
        _selected = select.Tag as Node;
        ShowVersions();
    }

    void ShowVersions()
    {
        var rows = new List<Row>();
        if (_index != null && _selected != null)
        {
            var filtered = new HashSet<string>(_index.Filter(_filter.Text), PathUtil.Comparer);
            IEnumerable<SyncVersion> list = _selected.IsFolder
                ? _index.VersionsUnder(_selected.Relative).Where(v => filtered.Contains(v.Relative))
                : _index.Files.TryGetValue(_selected.Relative, out var l) ? l : Enumerable.Empty<SyncVersion>();
            rows.AddRange(list.Select(v => new Row { V = v }));
        }
        _grid.ItemsSource = rows;
        var folder = FolderForState();
        _folderLabel.Text = folder == null ? "" : L.T($"Folder: {(folder.Length == 0 ? L.T("(cały folder pary)") : folder)}");
        UpdateButtons();
    }

    /// <summary>Folder do „Stan na dzień”: wybrany folder albo folder wybranego pliku.</summary>
    string? FolderForState() => _selected == null ? null : _selected.IsFolder ? _selected.Relative : Path.GetDirectoryName(_selected.Relative) ?? "";

    void UpdateButtons()
    {
        bool row = _grid.SelectedItem is Row && !_busy;
        bool target = CurrentTarget != null;
        _restore.IsEnabled = _restoreCopy.IsEnabled = row && target;
        _open.IsEnabled = _reveal.IsEnabled = _grid.SelectedItem is Row;
        _restoreFolder.IsEnabled = !_busy && target && _index != null && _selected != null;
    }

    void OpenSelected()
    {
        if (_grid.SelectedItem is not Row r) return;
        try { Process.Start(new ProcessStartInfo(r.V.Path) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L.T("Wersje"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    async Task RestoreSelected(bool asCopy)
    {
        if (_grid.SelectedItem is not Row r || CurrentStore is not { } store || CurrentTarget is not { } target) return;
        var dst = Path.Combine(target, r.V.Relative);
        if (!asCopy && MessageBox.Show(this,
                L.T($"Przywrócić wersję z {r.StampText}?\n\n{dst}\n\nBieżący plik (jeśli jest i ma inną zawartość) trafi najpierw do folderu wersji - nic nie zginie."),
                L.T("Przywróć wersję"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await Busy(async () =>
        {
            var done = await Task.Run(() => asCopy ? SyncVersionsBrowser.RestoreAsCopy(store, r.V, target) : SyncVersionsBrowser.Restore(store, r.V, target));
            _status.Text = done == null ? L.T($"Bez zmian: {dst} ma już tę zawartość.") : asCopy ? L.T($"Zapisano kopię: {done}") : L.T($"Przywrócono: {done}");
        });
    }

    async Task RestoreFolder()
    {
        if (_index is not { } index || CurrentTarget is not { } target || FolderForState() is not { } folder) return;
        var t = Regex.Match(_time.Text.Trim(), @"^(\d{1,2})[:.](\d{2})$");
        if (_date.SelectedDate is not { } day || !t.Success || int.Parse(t.Groups[1].Value) > 23 || int.Parse(t.Groups[2].Value) > 59)
        {
            _status.Text = L.T("Wybierz dzień i godzinę w formacie GG:MM.");
            return;
        }
        var at = day.Date.AddHours(int.Parse(t.Groups[1].Value)).AddMinutes(int.Parse(t.Groups[2].Value)).AddSeconds(59);
        await Busy(async () =>
        {
            _status.Text = L.T("Liczenie plików do przywrócenia…");
            var plan = await Task.Run(() => SyncVersionsBrowser.PlanFolder(index, folder, at, target));
            _status.Text = "";
            var where = folder.Length == 0 ? target : Path.Combine(target, folder);
            var when = at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            if (plan.ToRestore == 0)
            {
                MessageBox.Show(this, L.T($"{where}\nna {when}: nic do przywrócenia (bez zmian: {plan.Same}, nowszych: {plan.NotYet})."), L.T("Stan folderu"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var text = L.T($"Przywrócić stan folderu na {when}?\n\n{where}\n\n• do przywrócenia: {plan.ToRestore}\n• bez zmian: {plan.Same}\n• nowsze (powstały później - zostają bez zmian): {plan.NotYet}\n\nBieżące pliki o innej zawartości trafią najpierw do folderu wersji. Nic nie jest usuwane.");
            if (MessageBox.Show(this, text, L.T("Stan folderu"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var progress = new Progress<(int Done, int Total, string Current)>(p => _status.Text = L.T($"Przywracanie {p.Done}/{p.Total}: {p.Current}"));
            var stop = _stop;
            var result = await Task.Run(() => SyncVersionsBrowser.RestoreFolder(plan, progress: progress, ct: stop));
            _status.Text = L.T($"Przywrócono plików: {result.Restored}") + (result.Errors.Count > 0 ? L.T($", błędów: {result.Errors.Count}") : "");
            if (result.Errors.Count > 0)
                MessageBox.Show(this, string.Join("\n", result.Errors.Take(20)) + (result.Errors.Count > 20 ? "\n…" : ""), L.T("Błędy przywracania"), MessageBoxButton.OK, MessageBoxImage.Warning);
        });
    }

    /// <summary>Operacja na plikach: przyciski wyłączone, błąd w oknie, potem odświeżenie listy wersji.</summary>
    async Task Busy(Func<Task> work)
    {
        _busy = true;
        UpdateButtons();
        using var cts = new CancellationTokenSource();
        _stop = cts.Token;
        using var guard = App.Ops.Busy(cts.Cancel); // zamknięcie programu pyta
        try
        {
            await work();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L.T("Wersje"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
        }
        var status = _status.Text;
        await Load();
        if (!string.IsNullOrEmpty(status)) _status.Text = status;
    }
}
