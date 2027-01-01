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
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Wersje zadania (4.10): najpierw co przywrócić (drzewo po lewej), potem z kiedy (po prawej). „Jeden plik” pokazuje
/// historię pliku i różnicę od obecnego, „Cały folder z wybranego dnia” cofa folder do wybranej chwili, z podglądem
/// liczby plików. Jedno okno na zadanie, nie blokuje pracy.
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
        /// <summary>Czy folder jest rozwinięty (ustawia też użytkownik, kliknięciem strzałki).</summary>
        public bool Open { get; set; }
    }

    sealed class Row
    {
        public required SyncVersion V { get; init; }
        public required long? Now { get; init; }
        public string StampText => Fmt.When(V.Stamp, seconds: true);
        public string SizeText => Explorer3000.Services.Fmt.Size(V.Size);
        public string Against => V.Against(Now);
        public long Size => V.Size;
        public DateTime Stamp => V.Stamp;
    }

    sealed class DayRow
    {
        public required SyncChangeDay D { get; init; }
        public string Day => DayText.Day(D.First, DateTime.Now);
        public string Hour => D.First.ToString("HH:mm", CultureInfo.InvariantCulture);
        public string Files => $"{D.Files:N0} {L.Pl(D.Files, "plik", "pliki", "plików")}";
    }

    readonly SyncJob _job;
    readonly List<SyncVersionStore> _stores;
    readonly RadioButton _oneFile = new() { Content = L.T("Jeden plik"), IsChecked = true, Margin = new Thickness(0, 0, 20, 0) };
    readonly RadioButton _wholeFolder = new() { Content = L.T("Cały folder z wybranego dnia") };
    readonly ComboBox _store = new() { Width = 340, ItemTemplate = Pieces.ShortText };
    readonly ComboBox _target = new() { Width = 340, ItemTemplate = Pieces.ShortText };
    readonly TextBox _filter = new();
    readonly TextBlock _note = Steady.Lines(Look.Text("", 13, muted: true), 2);
    readonly TreeView _tree = new();
    readonly TextBlock _name = Pieces.Line("", 15, bold: true), _now = Pieces.Line("", 13, muted: true);
    readonly DataGrid _grid, _days;
    readonly Variants _right;
    readonly Control _filePane, _folderPane;
    /// <summary>Wynik i błędy, nad przyciskami.</summary>
    readonly Notice _status = new(2) { Margin = new Thickness(20, 8, 20, 0) };
    /// <summary>Zamiast prawej strony: dlaczego jest pusta i co dalej.</summary>
    readonly ListMessage _empty = new();
    readonly CalendarDatePicker _date = new() { SelectedDate = DateTime.Today.AddDays(-1), Width = 150 };
    readonly TextBox _time = new() { Text = "23:59", Width = 70 };
    readonly TextBlock _hint = Pieces.Line("", 13, muted: true);
    readonly Button _restore, _restoreCopy, _open, _close;
    readonly Slot _openSlot, _copySlot;
    SyncVersionIndex? _index;
    Node? _selected;
    bool _busy, _said, _closeAgreed, _loading;
    /// <summary>Przywracanie folderu da się przerwać w dowolnej chwili: „Zamknij” zmienia się wtedy w „Przerwij”.</summary>
    bool _canStop;
    /// <summary>Przerwanie trwającego przywracania (przycisk „Przerwij”, zamykanie okna i programu).</summary>
    CancellationToken _stop;
    CancellationTokenSource? _work;

    bool Whole => _oneFile.IsChecked != true;

    SyncVersionsWindow(SyncJob job)
    {
        _job = job;
        Title = L.T($"Wersje: {job.Name}");
        Width = 1100;
        Height = 650;
        MinWidth = 960;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = App.Config?.AlwaysOnTop == true;

        _stores = SyncVersionsBrowser.Stores(job, out var remote);

        // Co przywracać i z którego miejsca.
        _store.ItemsSource = _stores.Select(s => s.Label).ToList();
        ToolTip.SetTip(_store, L.T("Folder wersji (strona pary, z której pochodzą wersje)"));
        ToolTip.SetTip(_target, L.T("Folder pary, do którego trafią przywrócone pliki"));
        var storeLabel = Look.Text(L.T("Wersje z:"), 13);
        storeLabel.Margin = new Thickness(0, 0, 8, 0);
        Button more = null!;
        more = Look.Button(L.T("Więcej ▾"), () => OpenMore(more));
        more.Margin = new Thickness(8, 0, 0, 0);
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto"), Margin = new Thickness(20, 14, 20, 0) };
        void Put(Control c, int column)
        {
            c.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(c, column);
            bar.Children.Add(c);
        }
        Put(_oneFile, 0);
        Put(_wholeFolder, 1);
        Put(storeLabel, 3);
        Put(_store, 4);
        Put(more, 5);

        // Po lewej: co. Folder otwiera się strzałką, a szukanie rozwija to, co znalazło.
        _tree.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<TreeViewItem>(x))
        {
            Setters = { new Avalonia.Styling.Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(Node.Open)) { Mode = BindingMode.TwoWay }) },
        });
        _tree.ItemTemplate = new FuncTreeDataTemplate<Node>((n, _) =>
        {
            // Za długa nazwa skraca się, a liczba wersji zostaje widoczna.
            var icon = Look.Icon(n.IsFolder ? Look.FolderGeo : Look.FileGeo, n.IsFolder ? Look.FolderBrush : Look.Muted, 14);
            icon.Margin = new Thickness(0, 0, 6, 0);
            var name = new TextBlock { Text = n.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var count = new TextBlock { Text = $"  {n.Count:N0}", Foreground = Look.Muted, VerticalAlignment = VerticalAlignment.Center };
            return new ShrinkRow(name, icon, name, count);
        }, n => n.Children);
        _tree.SelectionChanged += (_, _) =>
        {
            _selected = _tree.SelectedItem as Node;
            ShowSelected();
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_tree, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _filter.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_filter, Dock.Top);
        var left = new DockPanel { Children = { _filter, Look.Framed(_tree, new Thickness(0)) } };

        // Po prawej: z kiedy.
        DataGrid Table(params DataGridColumn[] columns)
        {
            var grid = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                CanUserSortColumns = false,
                CanUserResizeColumns = true,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.None,
                SelectionMode = DataGridSelectionMode.Single,
                RowHeight = 28,
            };
            foreach (var c in columns) grid.Columns.Add(c);
            return grid;
        }
        DataGridColumn Column(string header, string property, double width, bool right = false) => new DataGridTemplateColumn
        {
            Header = header,
            Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star),
            CellTemplate = new FuncDataTemplate<object>((_, _) =>
            {
                var t = Pieces.Line("", 14);
                t.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                t.VerticalAlignment = VerticalAlignment.Center;
                t.Margin = new Thickness(12, 0, right ? 14 : 6, 0);
                t.Bind(TextBlock.TextProperty, new Binding(property));
                return t;
            }, supportsRecycling: true),
        };
        _grid = Table(Column(L.T("Z kiedy"), nameof(Row.StampText), 200), Column(L.T("Rozmiar"), nameof(Row.SizeText), 120, right: true), Column(L.T("Różnica od obecnego"), nameof(Row.Against), 0));
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.DoubleTapped += (_, _) => OpenSelected();
        _filePane = _grid;

        _days = Table(Column(L.T("Kiedy coś się tu zmieniło"), nameof(DayRow.Day), 0), Column(L.T("Godzina"), nameof(DayRow.Hour), 110), Column(L.T("Zmienione"), nameof(DayRow.Files), 160));
        _days.SelectionChanged += (_, _) =>
        {
            if (_days.SelectedItem is not DayRow r) return;
            _date.SelectedDate = r.D.Before.Date;
            _time.Text = r.D.Before.ToString("HH:mm", CultureInfo.InvariantCulture);
        };
        var stateLabel = Look.Text(L.T("Stan z dnia:"), 14);
        stateLabel.Margin = new Thickness(0, 0, 8, 0);
        var at = Look.Text(L.T("godz."), 14);
        at.Margin = new Thickness(12, 0, 8, 0);
        var pick = Look.Text(L.T("albo kliknij niżej zmianę, którą chcesz cofnąć"), 13, muted: true);
        pick.Margin = new Thickness(16, 0, 0, 0);
        foreach (var c in new Control[] { stateLabel, _date, at, _time, pick }) c.VerticalAlignment = VerticalAlignment.Center;
        var chosen = new StackPanel { Orientation = Orientation.Horizontal, Children = { stateLabel, _date, at, _time, pick } };
        var what = Look.Text(L.T("Każdy plik z tego folderu wróci do zawartości z wybranej chwili. Pliki, które powstały później, zostają. Nic nie jest usuwane."), 13, muted: true);
        what.TextWrapping = TextWrapping.Wrap;
        what.Margin = new Thickness(0, 8, 0, 8);
        DockPanel.SetDock(chosen, Dock.Top);
        DockPanel.SetDock(what, Dock.Top);
        _folderPane = new DockPanel { Children = { chosen, what, _days } };

        _right = new Variants(_filePane, _folderPane, _empty);
        var about = new HelpMark(L.T("Skąd są te daty"), L.T("To chwila, w której synchronizacja odłożyła tę wersję, bo plik się zmienił albo zniknął. Do tej chwili wyglądał właśnie tak."));
        var titles = new StackPanel { Spacing = 2, Children = { _name, _now } };
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8), Children = { titles, about } };
        about.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(about, 1);
        DockPanel.SetDock(heading, Dock.Top);
        var right = new DockPanel { Children = { heading, _right } };

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("320,20,*"), Margin = new Thickness(20, 12, 20, 0) };
        var splitter = new GridSplitter { Width = 20, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(right, 2);
        split.Children.Add(left);
        split.Children.Add(splitter);
        split.Children.Add(right);

        // Dokąd, i czym to grozi.
        var targetLabel = Look.Text(L.T("Przywracaj do:"), 13);
        targetLabel.Margin = new Thickness(0, 0, 8, 0);
        _note.Margin = new Thickness(16, 0, 0, 0);
        var where = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Margin = new Thickness(20, 12, 20, 0) };
        foreach (var c in new Control[] { targetLabel, _target, _note })
        {
            c.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(c, where.Children.Count);
            where.Children.Add(c);
        }

        _open = Look.Button(L.T("Otwórz"), OpenSelected, L.T("Otwiera wybraną wersję, żeby sprawdzić, co w niej jest."));
        _restoreCopy = Look.Button(L.T("Zapisz obok jako kopię"), () => _ = RestoreSelected(asCopy: true), L.T("Obok oryginału, np. plan (wersja 2026-12-17 1530).xlsx - nic nie jest nadpisywane"));
        _restore = Look.Button(L.T("Przywróć"), () => _ = Whole ? RestoreFolder() : RestoreSelected(asCopy: false));
        _restore.Classes.Add("accent");
        var sample = new DateTime(2000, 12, 30, 20, 0, 0);
        Steady.Captions(_restore, Caption(sample, whole: false), Caption(sample, whole: true));
        _close = new Button { MinWidth = 90, Content = L.T("Zamknij") };
        Steady.Captions(_close, L.T("Zamknij"), L.T("Przerwij"));
        _close.Click += (_, _) =>
        {
            if (_canStop) _work?.Cancel();
            else Close();
        };
        _openSlot = new Slot(_open, shown: true);
        _copySlot = new Slot(_restoreCopy, shown: true);
        _hint.VerticalAlignment = VerticalAlignment.Center;
        _hint.Margin = new Thickness(0, 0, 12, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _openSlot, _copySlot, _restore, _close } };
        DockPanel.SetDock(buttons, Dock.Right);
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 16), Children = { buttons, _hint } };

        var root = new DockPanel();
        foreach (var (part, dock) in new (Control, Dock)[] { (footer, Dock.Bottom), (_status, Dock.Bottom), (where, Dock.Bottom), (bar, Dock.Top) })
        {
            DockPanel.SetDock(part, dock);
            root.Children.Add(part);
        }
        root.Children.Add(split);
        Content = root;

        _store.SelectionChanged += (_, _) =>
        {
            FillTargets();
            _ = Load();
        };
        _target.SelectionChanged += (_, _) =>
        {
            UpdateNote();
            ShowSelected(); // różnica liczy się od pliku w tym folderze
        };
        _oneFile.IsCheckedChanged += (_, _) => ShowMode();
        _filter.TextChanged += (_, _) => BuildTree();
        _time.TextChanged += (_, _) => UpdateButtons();
        _date.SelectedDateChanged += (_, _) => UpdateButtons();
        Closing += (_, e) =>
        {
            if (!_busy || _closeAgreed) return;
            e.Cancel = true;
            _ = StopAndClose();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };

        _remoteNote = remote.Count > 0 ? L.T("Tu widać tylko wersje z folderów na dysku. Na serwerze usunięte i zastąpione pliki są w koszu synchronizacji, w folderze pary: ") + string.Join(", ", remote) : "";
        ShowModeTexts();
        if (_stores.Count > 0) _store.SelectedIndex = 0;
        else
        {
            _note.Text = _remoteNote;
            Tell(L.T("To zadanie nie ma folderów na dysku"), L.T("Wersje da się przeglądać tylko dla folderów na tym komputerze albo na podłączonym dysku."),
                Look.Button(L.T("Zamknij"), Close));
            UpdateButtons();
        }
    }

    readonly string _remoteNote;

    SyncVersionStore? CurrentStore => _store.SelectedIndex >= 0 && _store.SelectedIndex < _stores.Count ? _stores[_store.SelectedIndex] : null;

    string? CurrentTarget => CurrentStore is { } s && _target.SelectedIndex >= 0 && _target.SelectedIndex < s.Targets.Count ? s.Targets[_target.SelectedIndex] : null;

    static string Caption(DateTime time, bool whole) =>
        whole ? L.T($"Przywróć folder z {DayText.Short(time, DateTime.Now)}…") : L.T($"Przywróć z {DayText.Short(time, DateTime.Now)}");

    void OpenMore(Control anchor)
    {
        var cm = new ContextMenu();
        void Add(string text, Action run, string? why = null)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => run();
            Pieces.Enable(item, why == null, why ?? "");
            cm.Items.Add(item);
        }
        Add(L.T("Odśwież"), () => _ = Load(), _busy ? L.T("Poczekaj, aż skończy się przywracanie.") : null);
        Add(L.T("Pokaż wybraną wersję w folderze"), () =>
        {
            if (Version is { } v) MainWindow.Reveal(v.Path);
        }, Version == null ? L.T("Najpierw wybierz wersję na liście.") : null);
        Add(L.T("Otwórz folder wersji"), () =>
        {
            if (CurrentStore is not { } s) return;
            // Sam podfolder zadania, gdy już jest; inaczej folder wersji.
            var folder = Directory.Exists(s.Folder) ? s.Folder : s.Shown;
            if (Directory.Exists(folder)) MainWindow.Reveal(folder);
            else _status.Warn(L.T($"Tego folderu jeszcze nie ma: {folder}. Powstanie przy pierwszej wersji; jeśli leży na innym dysku, podłącz go."), (L.T("Odśwież"), () => _ = Load()));
        }, CurrentStore == null ? L.T("To zadanie nie ma folderów na dysku") : null);
        cm.Open(anchor);
    }

    void FillTargets()
    {
        if (CurrentStore is not { } s) return;
        _target.ItemsSource = s.Targets.ToList();
        _target.SelectedIndex = Math.Max(0, s.Targets.ToList().FindIndex(t => t == s.DefaultTarget));
    }

    void UpdateNote()
    {
        var parts = new List<string>();
        bool lost = CurrentStore is { } s && CurrentTarget is { } t && _job.Mode is SyncMode.Mirror or SyncMode.Update && PathUtilSame(t, s.Root);
        if (lost) parts.Add(L.T("Uwaga: plik przywrócony w folderze celu następna synchronizacja zastąpi plikiem ze źródła. Żeby go zachować, przywróć do lewego folderu."));
        if (!_job.Versioning) parts.Add(L.T("To zadanie nie zapisuje już nowych wersji, widać tylko wcześniejsze."));
        if (_remoteNote.Length > 0) parts.Add(_remoteNote);
        _note.Text = string.Join("  ", parts);
        _note.Foreground = lost ? Look.Warning : Look.Muted;
    }

    static bool PathUtilSame(string a, string b) => Explorer3000.Services.PathUtil.SamePath(a, b);

    /// <summary>„Jeden plik” albo „Cały folder”: inne drzewo, inna prawa strona i inny główny przycisk, w tych samych miejscach.</summary>
    void ShowMode()
    {
        _status.Clear(); // poprzedni wynik dotyczył czego innego
        ShowModeTexts();
        // Folder wybranego pliku jest pod ręką, gdy ktoś przechodzi od pliku do całości.
        if (Whole && _selected is { IsFolder: false } file) _selected = new Node { Name = "", Relative = Path.GetDirectoryName(file.Relative) ?? "", IsFolder = true };
        BuildTree();
    }

    void ShowModeTexts()
    {
        _openSlot.Shown = _copySlot.Shown = !Whole;
        _filter.PlaceholderText = Whole ? L.T("Szukaj folderu…") : L.T("Szukaj pliku…");
        _hint.Text = Whole ? L.T("Obecne pliki trafią najpierw do wersji, nic nie zginie.") : L.T("Obecny plik trafi najpierw do wersji, nic nie zginie."); // układ: jeden wiersz, dłuższy tekst się skraca
    }

    /// <summary>Komunikat zamiast prawej strony.</summary>
    void Tell(string title, string text = "", params Button[] actions)
    {
        _name.Text = _now.Text = ""; // układ: jeden wiersz, dłuższy tekst się skraca
        _empty.Show(title, text, actions);
        _right.Show(_empty);
    }

    async Task Load()
    {
        if (CurrentStore is not { } store) return;
        UpdateNote();
        _loading = true;
        _status.Clear();
        Tell(L.T("Wczytywanie wersji…"));
        UpdateButtons();
        try
        {
            _index = await Task.Run(() => SyncVersionsBrowser.Scan(store));
        }
        catch (Exception ex)
        {
            if (CurrentStore != store) return;
            _loading = false;
            _index = null;
            BuildTree();
            Tell(L.T("Nie udało się odczytać wersji"), SystemMessages.Explain(ex) + "\n" + L.T("Sprawdź, czy dysk z folderem jest podłączony i czy możesz go otworzyć."),
                Look.Button(L.T("Spróbuj ponownie"), () => _ = Load()));
            return;
        }
        if (CurrentStore != store) return;
        _loading = false;
        BuildTree();
    }

    /// <summary>Gdy nie ma czego pokazać, prawa strona mówi dlaczego i co z tym zrobić.</summary>
    void ShowEmpty(SyncVersionStore store, SyncVersionIndex index)
    {
        if (index.Count > 0 && _roots.Count > 0)
            Tell(L.T("Wybierz plik"), L.T("Po lewej są pliki, które mają starsze wersje. Liczba obok nazwy mówi, ile ich jest."));
        else if (index.Count > 0)
            Tell(L.T("Nic takiego tu nie ma"), Whole ? L.T("Żaden folder z wersjami nie ma tego w nazwie. Sprawdź pisownię albo wyczyść szukanie.") : L.T("Żaden plik z wersjami nie ma tego w nazwie. Sprawdź pisownię albo wyczyść szukanie."),
                Look.Button(L.T("Wyczyść szukanie"), () => _filter.Text = ""));
        else if (!Directory.Exists(store.Root) && !Directory.Exists(store.Folder))
            Tell(L.T("Folder jest teraz niedostępny"), L.T($"Nie ma folderu {store.Root}. Podłącz dysk, na którym leży, i spróbuj ponownie."), Look.Button(L.T("Spróbuj ponownie"), () => _ = Load()));
        else
            Tell(L.T("Nie ma jeszcze żadnej wersji"), _job.Versioning
                    ? L.T("Wersja powstaje, gdy synchronizacja zastępuje albo usuwa plik. Po takim przebiegu kliknij „Odśwież”.")
                    : L.T("To zadanie nie zapisuje wersji. Włączysz je w edycji zadania, wybierając dla usuwanych plików „Do folderu wersji (z datą w nazwie)”."),
                Look.Button(L.T("Odśwież"), () => _ = Load()));
    }

    /// <summary>Tyle wyników szukania rozwija się od razu; przy większej liczbie drzewo byłoby ścianą nazw.</summary>
    const int OpenResults = 200;

    List<Node> _roots = new();
    /// <summary>Foldery rozwinięte, zanim ktoś zaczął szukać.</summary>
    HashSet<string> _opened = new(PathUtil.Comparer);
    bool _searching;

    /// <summary>
    /// Drzewo z tym, co pasuje do szukania. Zaznaczenie wraca na ten sam plik albo folder, gdy jeszcze jest, a przy pierwszym
    /// razie trafia na plik, który zmienił się ostatnio.
    /// </summary>
    void BuildTree()
    {
        if (!_searching) _opened = All(_roots).Where(n => n.Open).Select(n => n.Relative).ToHashSet(PathUtil.Comparer);
        _searching = !string.IsNullOrWhiteSpace(_filter.Text);
        // Folder pary ma w drzewie wiersz tylko tam, gdzie można go wybrać w całości.
        var root = new Node { Name = L.T("Wszystkie foldery"), Relative = "", IsFolder = true, Open = true };
        if (_index is { } index)
        {
            var found = (Whole ? index.Folders(_filter.Text) : index.Filter(_filter.Text)).OrderBy(r => r, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var rel in found)
            {
                int count = Whole ? 0 : index.Files[rel].Count;
                var node = root;
                node.Count += count;
                if (rel.Length == 0) continue;
                var parts = rel.Split(Path.DirectorySeparatorChar);
                for (int i = 0; i < parts.Length; i++)
                {
                    bool folder = Whole || i < parts.Length - 1;
                    var relHere = string.Join(Path.DirectorySeparatorChar, parts.Take(i + 1));
                    var child = node.Children.FirstOrDefault(c => c.IsFolder == folder && c.Name == parts[i]);
                    if (child == null)
                    {
                        child = new Node { Name = parts[i], Relative = relHere, IsFolder = folder, Open = _searching ? found.Count <= OpenResults : _opened.Contains(relHere) };
                        node.Children.Add(child);
                    }
                    child.Count += count;
                    node = child;
                }
            }
            if (Whole)
                foreach (var n in All([root])) n.Count = index.VersionsUnder(n.Relative).Count();
            Sort(root);
            _roots = !Whole ? root.Children : found.Count > 0 ? [root] : [];
        }
        else _roots = [];
        var want = _selected?.Relative ?? (_searching ? null : Newest());
        var select = want == null ? null : All(_roots).FirstOrDefault(n => n.Relative == want);
        if (select == null && Whole) select = _roots.FirstOrDefault();
        for (var up = select; up is { Relative.Length: > 0 };)
        {
            var parent = Path.GetDirectoryName(up.Relative) ?? "";
            up = All(_roots).FirstOrDefault(n => n.IsFolder && n.Relative == parent);
            if (up != null) up.Open = true;
        }
        _tree.ItemsSource = _roots;
        _tree.SelectedItem = select;
        _selected = select;
        ShowSelected();
    }

    /// <summary>Plik (albo jego folder), którego wersja jest najświeższa: po nią przychodzi się najczęściej.</summary>
    string? Newest() => _index is { Count: > 0 } index && index.Files.Values.MaxBy(v => v[0].Stamp) is [var v, ..] ? Whole ? Path.GetDirectoryName(v.Relative) ?? "" : v.Relative : null;

    static IEnumerable<Node> All(IEnumerable<Node> nodes) => nodes.SelectMany(n => All(n.Children).Prepend(n));

    static void Sort(Node n)
    {
        n.Children.Sort((a, b) => a.IsFolder != b.IsFolder ? (a.IsFolder ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        foreach (var c in n.Children) Sort(c);
    }

    SyncVersion? Version => Whole ? null : (_grid.SelectedItem as Row)?.V;

    /// <summary>Prawa strona: historia wybranego pliku albo zmiany w wybranym folderze.</summary>
    void ShowSelected()
    {
        if (_loading || CurrentStore is not { } store || _index is not { } index) return;
        if (Whole && _selected is { } folder)
        {
            int files = index.FilesUnder(folder.Relative).Count();
            _name.Text = folder.Relative.Length == 0 ? CurrentTarget ?? folder.Name : folder.Relative; // układ: jeden wiersz, dłuższy tekst się skraca
            _now.Text = L.T($"{folder.Count:N0} {L.Pl(folder.Count, "wersja", "wersje", "wersji")} w {files:N0} {L.Pl(files, "pliku", "plikach", "plikach")}"); // układ: jeden wiersz, dłuższy tekst się skraca
            _days.ItemsSource = index.Changes(folder.Relative).Select(d => new DayRow { D = d }).ToList();
            _right.Show(_folderPane);
        }
        else if (_selected is { IsFolder: false } file && index.Files.TryGetValue(file.Relative, out var versions))
        {
            var now = CurrentTarget is { } target ? new FileInfo(Path.Combine(target, file.Relative)) : null;
            bool there = now is { Exists: true };
            _name.Text = file.Relative; // układ: jeden wiersz, dłuższy tekst się skraca
            _now.Text = there ? L.T($"Teraz: zmieniony {Fmt.When(FileDate.Local(now!), seconds: true)}, {Fmt.Size(now!.Length)}") : L.T("Tego pliku już tu nie ma."); // układ: jeden wiersz, dłuższy tekst się skraca
            _grid.ItemsSource = versions.Select(v => new Row { V = v, Now = there ? now!.Length : null }).ToList();
            _grid.SelectedIndex = 0;
            _right.Show(_filePane);
        }
        else ShowEmpty(store, index);
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var wait = _busy ? L.T("Poczekaj, aż skończy się przywracanie.") : _loading ? L.T("Poczekaj, aż wczyta się lista wersji.") : null;
        bool shown = _right.Current != _empty;
        var pick = shown && Version != null ? null : L.T("Najpierw wybierz wersję na liście.");
        var target = CurrentTarget != null ? null : L.T("Nie ma folderu, do którego można przywrócić.");
        var time = ChosenTime();
        var main = wait ?? (!Whole ? pick : !shown ? L.T("Nie ma wersji, z których można odtworzyć stan folderu.")
            : time == null ? L.T("Wybierz dzień i wpisz godzinę w formacie GG:MM, np. 14:30.") : null) ?? target;
        _restore.Content = Whole ? time is { } t ? Caption(t, whole: true) : L.T("Przywróć folder") : shown && Version is { } v ? Caption(v.Stamp, whole: false) : L.T("Przywróć");
        Pieces.Enable(_restore, main == null, main ?? "");
        Pieces.Enable(_restoreCopy, (wait ?? pick ?? target) == null, wait ?? pick ?? target ?? "");
        Pieces.Enable(_open, (wait ?? pick) == null, wait ?? pick ?? "");
        _close.Content = _canStop ? L.T("Przerwij") : L.T("Zamknij");
        foreach (var c in new Control[] { _oneFile, _wholeFolder, _store, _target, _filter, _tree, _date, _time, _days }) Pieces.Enable(c, !_busy, L.T("Poczekaj, aż skończy się przywracanie."));
    }

    /// <summary>Chwila z pól „Stan z dnia” i „godz.”; null = nie da się jej odczytać.</summary>
    DateTime? ChosenTime()
    {
        var t = System.Text.RegularExpressions.Regex.Match((_time.Text ?? "").Trim(), @"^(\d{1,2})[:.](\d{2})$");
        if (_date.SelectedDate is not { } day || !t.Success) return null;
        int hour = int.Parse(t.Groups[1].Value), minute = int.Parse(t.Groups[2].Value);
        return hour > 23 || minute > 59 ? null : day.Date.AddHours(hour).AddMinutes(minute).AddSeconds(59);
    }

    void OpenSelected()
    {
        if (Version is { } v) _ = OpenWith.OpenAsync(v.Path);
    }

    /// <summary>Bez pytania: obecny plik trafia do wersji, więc można do niego wrócić w tym samym oknie.</summary>
    async Task RestoreSelected(bool asCopy)
    {
        if (Version is not { } version || CurrentStore is not { } store || CurrentTarget is not { } target) return;
        var dst = Path.Combine(target, version.Relative);
        await Busy(async () =>
        {
            bool there = File.Exists(dst);
            var done = await Task.Run(() => asCopy ? SyncVersionsBrowser.RestoreAsCopy(store, version, target) : SyncVersionsBrowser.Restore(store, version, target));
            if (done == null) Say(() => _status.Info(L.T($"Bez zmian: {dst} ma już tę zawartość.")));
            else
                Say(() => _status.Ok(asCopy ? L.T($"Zapisano kopię: {done}") : there ? L.T($"Przywrócono: {done}. Poprzedni plik jest teraz w wersjach.") : L.T($"Przywrócono: {done}"),
                    (L.T("Pokaż w folderze"), () => MainWindow.Reveal(done))));
        });
    }

    /// <summary>Wynik operacji: zostaje na widoku także po ponownym wczytaniu listy.</summary>
    void Say(Action show)
    {
        _said = true;
        show();
    }

    async Task RestoreFolder()
    {
        if (_index is not { } index || CurrentTarget is not { } target || _selected is not { IsFolder: true, Relative: var folder } || ChosenTime() is not { } at) return;
        await Busy(async () =>
        {
            _status.Info(L.T("Liczenie plików do przywrócenia…"));
            var plan = await Task.Run(() => SyncVersionsBrowser.PlanFolder(index, folder, at, target));
            _status.Clear();
            var where = folder.Length == 0 ? target : Path.Combine(target, folder);
            var when = Fmt.When(at);
            if (plan.ToRestore == 0)
            {
                Say(() => _status.Info(L.T($"Nie ma czego przywracać: folder jest już taki jak {when}. Pliki bez zmian: {plan.Same}, nowsze: {plan.NotYet}.")));
                return;
            }
            var text = L.T($"Przywrócić stan folderu na {when}?\n\n{where}\n\n• do przywrócenia: {plan.ToRestore}\n• bez zmian: {plan.Same}\n• nowsze (powstały później - zostają bez zmian): {plan.NotYet}\n\nBieżące pliki o innej zawartości trafią najpierw do folderu wersji. Nic nie jest usuwane.");
            if (!await Dialogs.Confirm(this, L.T("Stan folderu"), text, L.T("Przywróć"), L.T("Anuluj"))) return;
            var progress = new Progress<(int Done, int Total, string Current)>(p =>
            {
                if (_canStop) _status.Info(L.T($"Przywracanie {p.Done}/{p.Total}: {p.Current}"));
            });
            var stop = _stop;
            _canStop = true;
            UpdateButtons();
            var result = await Task.Run(() => SyncVersionsBrowser.RestoreFolder(plan, progress: progress, ct: stop));
            _canStop = false;
            var errors = string.Join("\n", result.Errors.Take(20)) + (result.Errors.Count > 20 ? "\n…" : "");
            if (result.Errors.Count == 0)
                Say(() => _status.Ok(L.T($"Przywrócono plików: {result.Restored}"), (L.T("Pokaż w folderze"), () => MainWindow.Reveal(where))));
            else
                Say(() => _status.Warn(L.T($"Przywrócono plików: {result.Restored}, nie udało się: {result.Errors.Count}. Popraw przyczynę i przywróć stan jeszcze raz."),
                    (L.T("Pokaż błędy"), () => _ = Dialogs.Info(this, L.T("Błędy przywracania"), errors))));
        });
    }

    async Task StopAndClose()
    {
        if (!await Dialogs.Confirm(this, L.T("Trwa przywracanie"),
                L.T("Przerwać przywracanie i zamknąć okno? Pliki już przywrócone zostaną, a ich poprzednie wersje są w folderze wersji."), L.T("Przerwij i zamknij"), L.T("Wróć"))) return;
        _work?.Cancel();
        _closeAgreed = true;
        Close();
    }

    /// <summary>Operacja na plikach: przyciski wyłączone, błąd w oknie, potem odświeżenie listy wersji.</summary>
    async Task Busy(Func<Task> work)
    {
        _busy = true;
        _said = false;
        UpdateButtons();
        using var cts = new CancellationTokenSource();
        _work = cts;
        _stop = cts.Token;
        using var guard = App.Ops.Busy(cts.Cancel); // zamknięcie programu pyta
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
            Say(() => _status.Warn(L.T("Przerwano przywracanie. Pliki już przywrócone zostają, a ich poprzednie wersje są w folderze wersji.")));
        }
        catch (Exception ex)
        {
            Say(() => _status.Error(L.T($"Nie udało się przywrócić. Usuń przyczynę i spróbuj jeszcze raz. Szczegóły: {SystemMessages.Explain(ex)}")));
        }
        finally
        {
            _busy = false;
            _work = null;
            _canStop = false;
        }
        var said = _said ? _status.Remember() : null;
        await Load();
        said?.Invoke();
    }
}
