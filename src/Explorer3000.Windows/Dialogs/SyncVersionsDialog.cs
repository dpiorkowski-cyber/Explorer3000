using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Wersje zadania (4.10): najpierw co przywrócić (drzewo po lewej), potem z kiedy (po prawej). „Jeden plik” pokazuje
/// historię pliku i różnicę od obecnego, „Cały folder z wybranego dnia” cofa folder do wybranej chwili, z podglądem
/// liczby plików. Jedno okno na zadanie, nie blokuje pracy. Linux: <c>SyncVersionsWindow</c>.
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
        /// <summary>Czy folder jest rozwinięty (ustawia też użytkownik, kliknięciem strzałki).</summary>
        public bool Open { get; set; }
    }

    public sealed class Row
    {
        public required SyncVersion V { get; init; }
        public required long? Now { get; init; }
        public string StampText => Fmt.When(V.Stamp, seconds: true);
        public string SizeText => Fmt.Size(V.Size);
        public string Against => V.Against(Now);
        public long Size => V.Size;
        public DateTime Stamp => V.Stamp;
    }

    public sealed class DayRow
    {
        public required SyncChangeDay D { get; init; }
        public string Day => DayText.Day(D.First, DateTime.Now);
        public string Hour => D.First.ToString("HH:mm", CultureInfo.InvariantCulture);
        public string Files => $"{D.Files:N0} {L.Pl(D.Files, "plik", "pliki", "plików")}";
    }

    readonly SyncJob _job;
    readonly List<SyncVersionStore> _stores;
    readonly RadioButton _oneFile = new() { Content = L.T("Jeden plik"), IsChecked = true, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
    readonly RadioButton _wholeFolder = new() { Content = L.T("Cały folder z wybranego dnia"), VerticalContentAlignment = VerticalAlignment.Center };
    readonly ComboBox _store = new() { Width = 340, ItemTemplate = Pieces.ShortText() };
    readonly ComboBox _target = new() { Width = 340, ItemTemplate = Pieces.ShortText() };
    readonly Wpf.Ui.Controls.TextBox _filter = new();
    readonly TextBlock _note = Steady.Lines(Pieces.Text("", 13, muted: true), 2);
    readonly TreeView _tree = new();
    readonly TextBlock _name = Pieces.Line("", 15, bold: true), _now = Pieces.Line("", 13, muted: true);
    readonly DataGrid _grid, _days;
    readonly Variants _right;
    readonly FrameworkElement _filePane, _folderPane;
    /// <summary>Wynik i błędy, nad przyciskami.</summary>
    readonly Notice _status = new(2) { Margin = new Thickness(20, 8, 20, 0) };
    /// <summary>Zamiast prawej strony: dlaczego jest pusta i co dalej.</summary>
    readonly ListMessage _empty = new();
    readonly DatePicker _date = new() { SelectedDate = DateTime.Today.AddDays(-1), Width = 150, SelectedDateFormat = DatePickerFormat.Short }; // długa data („wtorek, 22 grudnia…”) się nie mieści
    readonly System.Windows.Controls.TextBox _time = new() { Text = "23:59", Width = 70, VerticalContentAlignment = VerticalAlignment.Center };
    readonly TextBlock _hint = Pieces.Line("", 13, muted: true);
    readonly Button _restore, _restoreCopy, _open, _close;
    readonly Slot _openSlot, _copySlot;
    readonly string _remoteNote;
    SyncVersionIndex? _index;
    Node? _selected;
    bool _busy, _said, _closeAgreed, _loading;
    /// <summary>Przywracanie folderu da się przerwać w dowolnej chwili: „Zamknij” zmienia się wtedy w „Przerwij”.</summary>
    bool _canStop;
    /// <summary>Przerwanie trwającego przywracania (przycisk „Przerwij”, zamykanie okna i programu).</summary>
    CancellationToken _stop;
    CancellationTokenSource? _work;

    bool Whole => _oneFile.IsChecked != true;

    SyncVersionsDialog(SyncJob job) : base(L.T($"Wersje: {job.Name}"), 1100)
    {
        _job = job;
        Height = 650;
        MinWidth = 960;
        MinHeight = 500; // niżej komunikat pustej listy chował swój przycisk
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _stores = SyncVersionsBrowser.Stores(job, out var remote);
        _remoteNote = remote.Count > 0 ? L.T("Tu widać tylko wersje z folderów na dysku. Na serwerze usunięte i zastąpione pliki są w koszu synchronizacji, w folderze pary: ") + string.Join(", ", remote) : "";

        // Co przywracać i z którego miejsca.
        _store.ItemsSource = _stores.Select(s => s.Label).ToList();
        _store.ToolTip = L.T("Folder wersji (strona pary, z której pochodzą wersje)");
        _target.ToolTip = L.T("Folder pary, do którego trafią przywrócone pliki");
        var storeLabel = Label(L.T("Wersje z:"), size: 13);
        storeLabel.Margin = new Thickness(0, 0, 8, 0);
        Button more = null!;
        more = new Button { Content = L.T("Więcej ▾"), Margin = new Thickness(8, 0, 0, 0) };
        more.Click += (_, _) => OpenMore(more);
        var choice = new StackPanel { Orientation = Orientation.Horizontal, Children = { _oneFile, _wholeFolder } };
        var bar = new DockPanel { Margin = new Thickness(20, 8, 20, 0), LastChildFill = false };
        foreach (var (part, dock) in new (FrameworkElement, Dock)[] { (choice, Dock.Left), (more, Dock.Right), (_store, Dock.Right), (storeLabel, Dock.Right) })
        {
            part.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(part, dock);
            bar.Children.Add(part);
        }

        // Po lewej: co. Folder otwiera się strzałką, a szukanie rozwija to, co znalazło.
        ScrollViewer.SetHorizontalScrollBarVisibility(_tree, ScrollBarVisibility.Disabled);
        _tree.SelectedItemChanged += (_, _) =>
        {
            if (_building) return;
            _selected = (_tree.SelectedItem as TreeViewItem)?.Tag as Node;
            ShowSelected();
        };
        _filter.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_filter, Dock.Top);
        var left = new DockPanel { Children = { _filter, Card(_tree, new Thickness(4)) } };

        // Po prawej: z kiedy.
        DataGrid Table(params DataGridColumn[] columns)
        {
            var grid = new DataGrid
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
                RowHeight = 28,
                Background = Brushes.Transparent,
                RowStyle = (Style)Application.Current.FindResource("E3GridRowStyle"),
                CellStyle = (Style)Application.Current.FindResource("E3GridCellStyle"),
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible, // pojawiający się pasek zwężałby kolumny
            };
            foreach (var c in columns) grid.Columns.Add(c);
            return grid;
        }
        DataGridTextColumn Column(string header, string property, double width, bool right = false)
        {
            var style = TextStyle(right ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            if (right) style.Setters.Add(new Setter(MarginProperty, new Thickness(0, 0, 14, 0)));
            return new() { Header = header, Binding = new Binding(property) { Mode = BindingMode.OneWay }, Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = style };
        }
        _grid = Table(Column(L.T("Z kiedy"), nameof(Row.StampText), 200), Column(L.T("Rozmiar"), nameof(Row.SizeText), 120, right: true), Column(L.T("Różnica od obecnego"), nameof(Row.Against), 0));
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.MouseDoubleClick += (_, _) => OpenSelected();
        _filePane = _grid;

        _days = Table(Column(L.T("Kiedy coś się tu zmieniło"), nameof(DayRow.Day), 0), Column(L.T("Godzina"), nameof(DayRow.Hour), 110), Column(L.T("Zmienione"), nameof(DayRow.Files), 160));
        _days.SelectionChanged += (_, _) =>
        {
            if (_days.SelectedItem is not DayRow r) return;
            _date.SelectedDate = r.D.Before.Date;
            _time.Text = r.D.Before.ToString("HH:mm", CultureInfo.InvariantCulture);
        };
        var stateLabel = Label(L.T("Stan z dnia:"));
        stateLabel.Margin = new Thickness(0, 0, 8, 0);
        var at = Label(L.T("godz."));
        at.Margin = new Thickness(12, 0, 8, 0);
        var pick = Label(L.T("albo kliknij niżej zmianę, którą chcesz cofnąć"), secondary: true, size: 13);
        pick.Margin = new Thickness(16, 0, 0, 0);
        foreach (var c in new FrameworkElement[] { stateLabel, _date, at, _time, pick }) c.VerticalAlignment = VerticalAlignment.Center;
        var chosen = new StackPanel { Orientation = Orientation.Horizontal, Children = { stateLabel, _date, at, _time, pick } };
        var what = Label(L.T("Każdy plik z tego folderu wróci do zawartości z wybranej chwili. Pliki, które powstały później, zostają. Nic nie jest usuwane."), secondary: true, size: 13);
        what.Margin = new Thickness(0, 8, 0, 8);
        DockPanel.SetDock(chosen, Dock.Top);
        DockPanel.SetDock(what, Dock.Top);
        _folderPane = new DockPanel { Children = { chosen, what, _days } };

        _right = new Variants(_filePane, _folderPane, _empty);
        var about = new HelpMark(L.T("Skąd są te daty"), L.T("To chwila, w której synchronizacja odłożyła tę wersję, bo plik się zmienił albo zniknął. Do tej chwili wyglądał właśnie tak.")) { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(about, Dock.Right);
        _now.Margin = new Thickness(0, 2, 0, 0);
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { about, new StackPanel { Children = { _name, _now } } } };
        DockPanel.SetDock(heading, Dock.Top);
        var right = new DockPanel { Children = { heading, _right } };

        var split = new Grid { Margin = new Thickness(20, 12, 20, 0) };
        foreach (var width in new[] { new GridLength(320), new GridLength(20), new GridLength(1, GridUnitType.Star) }) split.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var splitter = new GridSplitter { Width = 20, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(right, 2);
        split.Children.Add(left);
        split.Children.Add(splitter);
        split.Children.Add(right);

        // Dokąd, i czym to grozi.
        var targetLabel = Label(L.T("Przywracaj do:"), size: 13);
        targetLabel.Margin = new Thickness(0, 0, 8, 0);
        _note.Margin = new Thickness(16, 0, 0, 0);
        var where = new DockPanel { Margin = new Thickness(20, 12, 20, 0) };
        foreach (var c in new FrameworkElement[] { targetLabel, _target, _note })
        {
            c.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(c, Dock.Left);
            where.Children.Add(c);
        }

        _open = Button(L.T("Otwórz"), OpenSelected);
        _open.ToolTip = L.T("Otwiera wybraną wersję, żeby sprawdzić, co w niej jest.");
        _restoreCopy = Button(L.T("Zapisz obok jako kopię"), () => _ = RestoreSelected(asCopy: true));
        _restoreCopy.ToolTip = L.T("Obok oryginału, np. plan (wersja 2026-12-17 1530).xlsx - nic nie jest nadpisywane");
        _restore = Primary(L.T("Przywróć"), () => _ = Whole ? RestoreFolder() : RestoreSelected(asCopy: false));
        _restore.IsDefault = false; // Enter na liście nie może od razu przywracać
        var sample = new DateTime(2000, 12, 30, 20, 0, 0);
        Steady.Captions(_restore, Caption(sample, whole: false), Caption(sample, whole: true));
        _close = Steady.Captions(Button(L.T("Zamknij"), () =>
        {
            if (_canStop) _work?.Cancel();
            else Close();
        }), L.T("Zamknij"), L.T("Przerwij"));
        _close.IsCancel = true;
        _openSlot = new Slot(_open, shown: true);
        _copySlot = new Slot(_restoreCopy, shown: true);
        _hint.VerticalAlignment = VerticalAlignment.Center;
        _hint.Margin = new Thickness(0, 0, 12, 0);
        var buttons = Buttons(_openSlot, _copySlot, _restore, _close);
        buttons.Margin = new Thickness(0);
        DockPanel.SetDock(buttons, Dock.Right);
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 16), Children = { buttons, _hint } };

        var root = new DockPanel();
        foreach (var (part, dock) in new (FrameworkElement, Dock)[] { (footer, Dock.Bottom), (_status, Dock.Bottom), (where, Dock.Bottom), (bar, Dock.Top) })
        {
            DockPanel.SetDock(part, dock);
            root.Children.Add(part);
        }
        root.Children.Add(split);
        SetBody(root);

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
        _oneFile.Checked += (_, _) => ShowMode();
        _oneFile.Unchecked += (_, _) => ShowMode();
        _filter.TextChanged += (_, _) => BuildTree();
        _time.TextChanged += (_, _) => UpdateButtons();
        _date.SelectedDateChanged += (_, _) => UpdateButtons();
        Closing += (_, e) =>
        {
            if (!_busy || _closeAgreed) return;
            e.Cancel = true;
            Dispatcher.BeginInvoke(StopAndClose);
        };

        ShowModeTexts();
        if (_stores.Count > 0) _store.SelectedIndex = 0;
        else
        {
            _note.Text = _remoteNote;
            Tell(L.T("To zadanie nie ma folderów na dysku"), L.T("Wersje da się przeglądać tylko dla folderów na tym komputerze albo na podłączonym dysku."), Button(L.T("Zamknij"), Close));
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

    static string Caption(DateTime time, bool whole) =>
        whole ? L.T($"Przywróć folder z {DayText.Short(time, DateTime.Now)}…") : L.T($"Przywróć z {DayText.Short(time, DateTime.Now)}");

    void OpenMore(Button anchor)
    {
        var cm = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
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
        cm.IsOpen = true;
    }

    void FillTargets()
    {
        if (CurrentStore is not { } s) return;
        _target.ItemsSource = s.Targets.ToList();
        _target.SelectedIndex = Math.Max(0, s.Targets.ToList().FindIndex(t => PathUtil.SamePath(t, s.DefaultTarget)));
    }

    void UpdateNote()
    {
        var parts = new List<string>();
        bool lost = CurrentStore is { } s && CurrentTarget is { } t && _job.Mode is SyncMode.Mirror or SyncMode.Update && PathUtil.SamePath(t, s.Root);
        if (lost) parts.Add(L.T("Uwaga: plik przywrócony w folderze celu następna synchronizacja zastąpi plikiem ze źródła. Żeby go zachować, przywróć do lewego folderu."));
        if (!_job.Versioning) parts.Add(L.T("To zadanie nie zapisuje już nowych wersji, widać tylko wcześniejsze."));
        if (_remoteNote.Length > 0) parts.Add(_remoteNote);
        _note.Text = string.Join("  ", parts);
        if (lost) _note.Foreground = Look.Warning;
        else _note.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
    }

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
            Tell(L.T("Nie udało się odczytać wersji"), SystemMessages.Explain(ex.Message) + "\n" + L.T("Sprawdź, czy dysk z folderem jest podłączony i czy możesz go otworzyć."),
                Button(L.T("Spróbuj ponownie"), () => _ = Load()));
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
                Button(L.T("Wyczyść szukanie"), () => _filter.Text = ""));
        else if (!Directory.Exists(store.Root) && !Directory.Exists(store.Folder))
            Tell(L.T("Folder jest teraz niedostępny"), L.T($"Nie ma folderu {store.Root}. Podłącz dysk, na którym leży, i spróbuj ponownie."), Button(L.T("Spróbuj ponownie"), () => _ = Load()));
        else
            Tell(L.T("Nie ma jeszcze żadnej wersji"), _job.Versioning
                    ? L.T("Wersja powstaje, gdy synchronizacja zastępuje albo usuwa plik. Po takim przebiegu kliknij „Odśwież”.")
                    : L.T("To zadanie nie zapisuje wersji. Włączysz je w edycji zadania, wybierając dla usuwanych plików „Do folderu wersji (z datą w nazwie)”."),
                Button(L.T("Odśwież"), () => _ = Load()));
    }

    /// <summary>Tyle wyników szukania rozwija się od razu; przy większej liczbie drzewo byłoby ścianą nazw.</summary>
    const int OpenResults = 200;

    List<Node> _roots = new();
    /// <summary>Foldery rozwinięte, zanim ktoś zaczął szukać.</summary>
    HashSet<string> _opened = new(PathUtil.Comparer);
    bool _searching, _building;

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
                    var child = node.Children.FirstOrDefault(c => c.IsFolder == folder && string.Equals(c.Name, parts[i], StringComparison.OrdinalIgnoreCase));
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
        var select = want == null ? null : All(_roots).FirstOrDefault(n => PathUtil.Comparer.Equals(n.Relative, want));
        if (select == null && Whole) select = _roots.FirstOrDefault();
        for (var up = select; up is { Relative.Length: > 0 };)
        {
            var parent = Path.GetDirectoryName(up.Relative) ?? "";
            up = All(_roots).FirstOrDefault(n => n.IsFolder && PathUtil.Comparer.Equals(n.Relative, parent));
            if (up != null) up.Open = true;
        }
        _building = true;
        _tree.Items.Clear(); // układ: drzewo ma stałe miejsce
        foreach (var n in _roots) _tree.Items.Add(Item(n, 0, select)); // układ: drzewo przewija się w swoim polu
        _building = false;
        _selected = select;
        ShowSelected();
    }

    static TreeViewItem Item(Node n, int depth, Node? select)
    {
        // Za długa nazwa skraca się, a liczba wersji zostaje widoczna.
        var icon = new TextBlock { Text = n.IsFolder ? "\uE8B7" : "\uE8A5", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        // Drzewo daje nagłówkowi dowolną szerokość, więc granicę ma sama nazwa.
        var name = new TextBlock { Text = n.Name, MaxWidth = Math.Max(80, 200 - depth * 20), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var count = Pieces.Text($"  {n.Count:N0}", 14, muted: true);
        count.VerticalAlignment = VerticalAlignment.Center;
        var item = new TreeViewItem { Header = new ShrinkRow(name, icon, name, count), Tag = n, IsExpanded = n.Open, IsSelected = n == select };
        item.Expanded += (_, _) => n.Open = item.IsExpanded;
        item.Collapsed += (_, _) => n.Open = item.IsExpanded;
        foreach (var c in n.Children) item.Items.Add(Item(c, depth + 1, select));
        return item;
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
        foreach (var c in new FrameworkElement[] { _oneFile, _wholeFolder, _store, _target, _filter, _tree, _date, _time, _days }) Pieces.Enable(c, !_busy, L.T("Poczekaj, aż skończy się przywracanie."));
    }

    /// <summary>Chwila z pól „Stan z dnia” i „godz.”; null = nie da się jej odczytać.</summary>
    DateTime? ChosenTime()
    {
        var t = Regex.Match(_time.Text.Trim(), @"^(\d{1,2})[:.](\d{2})$");
        if (_date.SelectedDate is not { } day || !t.Success) return null;
        int hour = int.Parse(t.Groups[1].Value), minute = int.Parse(t.Groups[2].Value);
        return hour > 23 || minute > 59 ? null : day.Date.AddHours(hour).AddMinutes(minute).AddSeconds(59);
    }

    void OpenSelected()
    {
        if (Version is not { } v) return;
        try { Process.Start(new ProcessStartInfo(v.Path) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            _status.Error(L.F("Nie udało się otworzyć pliku. {0}", SystemMessages.Explain(ex.Message)), (L.T("Pokaż w folderze"), () => MainWindow.Reveal(v.Path)));
        }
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
            if (!Pieces.Confirm(this, L.T("Stan folderu"), text, L.T("Przywróć"))) return;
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
                    (L.T("Pokaż błędy"), () => MessageBox.Show(this, errors, L.T("Błędy przywracania"), MessageBoxButton.OK, MessageBoxImage.Warning))));
        });
    }

    void StopAndClose()
    {
        if (!Pieces.Confirm(this, L.T("Trwa przywracanie"),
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
            Say(() => _status.Error(L.T($"Nie udało się przywrócić. Usuń przyczynę i spróbuj jeszcze raz. Szczegóły: {SystemMessages.Explain(ex.Message)}")));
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
