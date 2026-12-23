using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Wersje zadania (4.10): po lewej drzewo folderów i plików, które mają wersje, po prawej wersje wybranego pliku
/// (albo wszystkie w wybranym folderze) z przywracaniem. Na dole „Stan na dzień”: przywrócenie stanu folderu
/// z wybranej chwili, z podglądem liczby plików. Jedno okno na zadanie, nie blokuje pracy.
/// </summary>
public sealed class SyncVersionsWindow : Window
{
    static readonly Dictionary<string, SyncVersionsWindow> Open = new();

    /// <summary>Pokazuje okno wersji zadania (drugie wywołanie tylko wysuwa je na wierzch).</summary>
    public static void ShowFor(SyncJob job)
    {
        if (Open.TryGetValue(job.Id, out var w))
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            return;
        }
        w = new SyncVersionsWindow(job);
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
        public string Display => $"{Name}  ({Count})";
    }

    sealed class Row
    {
        public required SyncVersion V { get; init; }
        public string StampText => V.Stamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        public string File => V.Relative;
        public string SizeText => Explorer3000.Services.Fmt.Size(V.Size);
        public long Size => V.Size;
        public DateTime Stamp => V.Stamp;
    }

    readonly SyncJob _job;
    readonly List<SyncVersionStore> _stores;
    readonly ComboBox _store = new() { MinWidth = 320, MaxWidth = 520, Margin = new Thickness(0, 0, 12, 0) };
    readonly ComboBox _target = new() { MinWidth = 260, MaxWidth = 460 };
    readonly TextBox _filter = new() { Width = 220, Margin = new Thickness(0, 0, 12, 0), PlaceholderText = L.T("Filtruj pliki…") };
    readonly TextBlock _note = Look.Text("", 12, muted: true);
    readonly TreeView _tree = new();
    readonly DataGrid _grid;
    readonly List<Row> _rows = new();
    readonly TextBlock _status = Look.Text("", 12, muted: true);
    readonly CalendarDatePicker _date = new() { SelectedDate = DateTime.Today, Width = 150 };
    readonly TextBox _time = new() { Text = "23:59", Width = 70 };
    readonly TextBlock _folderLabel = Look.Text("", 12, muted: true);
    readonly Button _restore, _restoreCopy, _open, _reveal, _restoreFolder;
    SyncVersionIndex? _index;
    Node? _selected;
    bool _busy;
    /// <summary>Przerwanie trwającego przywracania (zamykanie programu).</summary>
    CancellationToken _stop;

    SyncVersionsWindow(SyncJob job)
    {
        _job = job;
        Title = L.T($"Wersje: {job.Name}");
        Width = 1100;
        Height = 650;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = App.Config?.AlwaysOnTop == true;

        _stores = SyncVersionsBrowser.Stores(job, out var remote);

        // Pasek: folder wersji, filtr, gdzie przywracać.
        _store.ItemsSource = _stores.Select(s => s.Label).ToList();
        ToolTip.SetTip(_store, L.T("Folder wersji (strona pary, z której pochodzą wersje)"));
        ToolTip.SetTip(_target, L.T("Folder pary, do którego trafią przywrócone pliki"));
        var storeLabel = Look.Text(L.T("Wersje z:"), 13);
        storeLabel.Margin = new Thickness(0, 0, 8, 0);
        var targetLabel = Look.Text(L.T("Przywracaj do:"), 13);
        targetLabel.Margin = new Thickness(0, 0, 8, 0);
        var refresh = Look.Button("⟳", () => _ = Load(), L.T("Odśwież"));
        refresh.Margin = new Thickness(8, 0, 0, 0);
        var bar = new WrapPanel { Margin = new Thickness(20, 12, 20, 0) };
        // Etykieta łamie się do nowego wiersza razem ze swoim polem.
        bar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { storeLabel, _store } });
        bar.Children.Add(_filter);
        bar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { targetLabel, _target, refresh } });
        _note.Margin = new Thickness(20, 6, 20, 0);

        _tree.ItemTemplate = new FuncTreeDataTemplate<Node>((n, _) => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                Look.Icon(n.IsFolder ? Look.FolderGeo : Look.FileGeo, n.IsFolder ? Look.FolderBrush : Look.Muted, 14),
                new TextBlock { Text = n.Display, VerticalAlignment = VerticalAlignment.Center },
            },
        }, n => n.Children);
        _tree.SelectionChanged += (_, _) =>
        {
            _selected = _tree.SelectedItem as Node;
            ShowVersions();
        };

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = true,
            CanUserResizeColumns = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Single,
            RowHeight = 28,
            Margin = new Thickness(6, 8, 20, 0),
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Data wersji"), Binding = new Binding(nameof(Row.StampText)), Width = new DataGridLength(215), SortMemberPath = nameof(Row.Stamp) });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Plik"), Binding = new Binding(nameof(Row.File)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Rozmiar"),
            Width = new DataGridLength(110),
            SortMemberPath = nameof(Row.Size),
            CellTemplate = new FuncDataTemplate<Row>((_, _) =>
            {
                var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 14, 0) };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(Row.SizeText)));
                return t;
            }, supportsRecycling: true),
        });
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.DoubleTapped += (_, _) => OpenSelected();

        _restore = Look.Button(L.T("Przywróć"), () => _ = RestoreSelected(asCopy: false), L.T("Wersja wraca na miejsce oryginału; bieżący plik (gdy inny) trafia najpierw do folderu wersji"));
        _restore.Classes.Add("accent");
        _restoreCopy = Look.Button(L.T("Przywróć jako kopię"), () => _ = RestoreSelected(asCopy: true), L.T("Obok oryginału, np. plan (wersja 2026-12-17 1530).xlsx - nic nie jest nadpisywane"));
        _open = Look.Button(L.T("Otwórz"), OpenSelected);
        _reveal = Look.Button(L.T("Pokaż w folderze"), () =>
        {
            if (_grid.SelectedItem is Row r) MainWindow.Reveal(r.V.Path);
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6, 8, 20, 0) };
        actions.Children.Add(_restore);
        actions.Children.Add(_restoreCopy);
        actions.Children.Add(_open);
        actions.Children.Add(_reveal);

        var right = new DockPanel();
        DockPanel.SetDock(actions, Dock.Bottom);
        right.Children.Add(actions);
        right.Children.Add(_grid);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("340,Auto,*") };
        var splitter = new GridSplitter { Width = 4, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(right, 2);
        var treeFrame = Look.Framed(new ScrollViewer { Content = _tree }, new Thickness(0));
        treeFrame.Margin = new Thickness(20, 8, 4, 0);
        split.Children.Add(treeFrame);
        split.Children.Add(splitter);
        split.Children.Add(right);

        // Stan na dzień: cały folder wybrany w drzewie.
        var stateLabel = Look.Text(L.T("Stan na dzień:"), 13, bold: true);
        stateLabel.Margin = new Thickness(0, 0, 8, 0);
        var at = Look.Text(L.T("godz."), 13);
        at.Margin = new Thickness(8, 0, 6, 0);
        _restoreFolder = Look.Button(L.T("Przywróć stan folderu…"), () => _ = RestoreFolder(), L.T("Każdy plik folderu wraca do zawartości z wybranej chwili. Nowsze pliki zostają, nic nie jest usuwane."));
        _restoreFolder.Margin = new Thickness(12, 0, 12, 0);
        var state = new WrapPanel { Margin = new Thickness(20, 10, 20, 0) };
        state.Children.Add(stateLabel);
        state.Children.Add(_date);
        state.Children.Add(at);
        state.Children.Add(_time);
        state.Children.Add(_restoreFolder);
        state.Children.Add(_folderLabel);

        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        close.Click += (_, _) => Close();
        var folderBtn = new Button { Content = L.T("Folder wersji"), Margin = new Thickness(0, 0, 8, 0) };
        folderBtn.Click += (_, _) =>
        {
            if (CurrentStore is not { } s) return;
            // Sam podfolder zadania, gdy już jest; inaczej folder wersji.
            var folder = Directory.Exists(s.Folder) ? s.Folder : s.Shown;
            if (Directory.Exists(folder)) MainWindow.Reveal(folder);
        };
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(folderBtn, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(folderBtn);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.TextWrapping = TextWrapping.NoWrap;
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
        Content = root;

        _store.SelectionChanged += (_, _) =>
        {
            FillTargets();
            _ = Load();
        };
        _target.SelectionChanged += (_, _) => UpdateNote();
        _filter.TextChanged += (_, _) => BuildTree();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };

        _remoteNote = remote.Count > 0 ? L.T("Wersje dostępne tylko dla folderów na dysku (na serwerze usunięte i zastąpione pliki trafiają do kosza synchronizacji w folderze pary): ") + string.Join(", ", remote) : "";
        if (_stores.Count > 0) _store.SelectedIndex = 0;
        else
        {
            _note.Text = _remoteNote.Length > 0 ? _remoteNote : L.T("Zadanie nie ma folderów na dysku.");
            UpdateButtons();
        }
    }

    readonly string _remoteNote;

    SyncVersionStore? CurrentStore => _store.SelectedIndex >= 0 && _store.SelectedIndex < _stores.Count ? _stores[_store.SelectedIndex] : null;

    string? CurrentTarget => CurrentStore is { } s && _target.SelectedIndex >= 0 && _target.SelectedIndex < s.Targets.Count ? s.Targets[_target.SelectedIndex] : null;

    void FillTargets()
    {
        if (CurrentStore is not { } s) return;
        _target.ItemsSource = s.Targets.ToList();
        _target.SelectedIndex = Math.Max(0, s.Targets.ToList().FindIndex(t => t == s.DefaultTarget));
    }

    void UpdateNote()
    {
        var parts = new List<string>();
        if (!_job.Versioning) parts.Add(L.T("Wersjonowanie jest w tym zadaniu wyłączone - widać tylko wersje zapisane wcześniej."));
        if (CurrentStore is { } s && CurrentTarget is { } t && _job.Mode is SyncMode.Mirror or SyncMode.Update && PathUtilSame(t, s.Root))
            parts.Add(L.T("Uwaga: plik przywrócony w folderze celu następna synchronizacja zastąpi plikiem ze źródła. Żeby go zachować, przywróć do lewego folderu."));
        if (_remoteNote.Length > 0) parts.Add(_remoteNote);
        _note.Text = string.Join("  ", parts);
        _note.IsVisible = _note.Text.Length > 0;
    }

    static bool PathUtilSame(string a, string b) => Explorer3000.Services.PathUtil.SamePath(a, b);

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
            : L.T($"Wersji: {_index.Count} ({Explorer3000.Services.Fmt.Size(_index.Bytes)}) w {_index.Files.Count} plikach · {store.Shown}");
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
                    var child = node.Children.FirstOrDefault(c => c.IsFolder == !last && c.Name == parts[i]);
                    if (child == null)
                    {
                        child = new Node { Name = parts[i], Relative = relHere, IsFolder = !last };
                        node.Children.Add(child);
                    }
                    child.Count += count;
                    node = child;
                }
            }
            Sort(root);
        }
        _tree.ItemsSource = new[] { root };
        Node? select = keep == null ? root : Find(root, keep) ?? root;
        _tree.SelectedItem = select;
        _selected = select;
        Dispatcher.UIThread.Post(() =>
        {
            if (_tree.ContainerFromItem(root) is TreeViewItem item) item.IsExpanded = true;
        }, DispatcherPriority.Background);
        ShowVersions();
    }

    static void Sort(Node n)
    {
        n.Children.Sort((a, b) => a.IsFolder != b.IsFolder ? (a.IsFolder ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        foreach (var c in n.Children) Sort(c);
    }

    static Node? Find(Node n, string rel)
    {
        if (n.Relative == rel) return n;
        foreach (var c in n.Children)
            if (Find(c, rel) is { } f) return f;
        return null;
    }

    void ShowVersions()
    {
        _rows.Clear();
        if (_index != null && _selected != null)
        {
            var filtered = new HashSet<string>(_index.Filter(_filter.Text), Explorer3000.Services.PathUtil.Comparer);
            IEnumerable<SyncVersion> list = _selected.IsFolder
                ? _index.VersionsUnder(_selected.Relative).Where(v => filtered.Contains(v.Relative))
                : _index.Files.TryGetValue(_selected.Relative, out var l) ? l : Enumerable.Empty<SyncVersion>();
            _rows.AddRange(list.Select(v => new Row { V = v }));
        }
        _grid.ItemsSource = null;
        _grid.ItemsSource = _rows.ToList();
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
        if (_grid.SelectedItem is Row r) _ = OpenWith.OpenAsync(r.V.Path);
    }

    async Task RestoreSelected(bool asCopy)
    {
        if (_grid.SelectedItem is not Row r || CurrentStore is not { } store || CurrentTarget is not { } target) return;
        var dst = Path.Combine(target, r.V.Relative);
        if (!asCopy && !await Dialogs.Confirm(this, L.T("Przywróć wersję"),
                L.T($"Przywrócić wersję z {r.StampText}?\n\n{dst}\n\nBieżący plik (jeśli jest i ma inną zawartość) trafi najpierw do folderu wersji - nic nie zginie."),
                L.T("Przywróć"), L.T("Anuluj")))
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
        var t = System.Text.RegularExpressions.Regex.Match((_time.Text ?? "").Trim(), @"^(\d{1,2})[:.](\d{2})$");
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
                await Dialogs.Info(this, L.T("Stan folderu"), L.T($"{where}\nna {when}: nic do przywrócenia (bez zmian: {plan.Same}, nowszych: {plan.NotYet})."));
                return;
            }
            var text = L.T($"Przywrócić stan folderu na {when}?\n\n{where}\n\n• do przywrócenia: {plan.ToRestore}\n• bez zmian: {plan.Same}\n• nowsze (powstały później - zostają bez zmian): {plan.NotYet}\n\nBieżące pliki o innej zawartości trafią najpierw do folderu wersji. Nic nie jest usuwane.");
            if (!await Dialogs.Confirm(this, L.T("Stan folderu"), text, L.T("Przywróć"), L.T("Anuluj"))) return;
            var progress = new Progress<(int Done, int Total, string Current)>(p => _status.Text = L.T($"Przywracanie {p.Done}/{p.Total}: {p.Current}"));
            var stop = _stop;
            var result = await Task.Run(() => SyncVersionsBrowser.RestoreFolder(plan, progress: progress, ct: stop));
            _status.Text = L.T($"Przywrócono plików: {result.Restored}") + (result.Errors.Count > 0 ? L.T($", błędów: {result.Errors.Count}") : "");
            if (result.Errors.Count > 0)
                await Dialogs.Info(this, L.T("Błędy przywracania"), string.Join("\n", result.Errors.Take(20)) + (result.Errors.Count > 20 ? "\n…" : ""));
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
            await Dialogs.Info(this, L.T("Wersje"), ex.Message);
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
