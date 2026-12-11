using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Models;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Panel synchronizacji: wszystkie zadania z automatycznym harmonogramem w jednym miejscu, z terminami,
/// ostatnim wynikiem i najbliższym uruchomieniem. Jedno okno na program, nie blokuje pracy.
/// </summary>
public sealed class SyncPlanDialog : DialogBase
{
    static readonly Brush OkBrush = new SolidColorBrush(Color.FromRgb(0x3C, 0xA5, 0x5C));
    static readonly Brush AlertBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x82, 0x2B));
    static SyncPlanDialog? _open;

    readonly Func<IEnumerable<SyncJob>> _jobs;
    readonly Action<SyncJob> _run;
    readonly Action<SyncJob> _edit;
    readonly DataGrid _grid;
    readonly TextBlock _count;
    readonly Button _runButton;
    readonly Button _editButton;
    readonly List<SyncPlanRow> _rows = new();
    ListCollectionView? _view;
    DataGridColumn _next = null!;

    public static void ShowSingle(Func<IEnumerable<SyncJob>> jobs, Action<SyncJob> run, Action<SyncJob> edit)
    {
        if (_open != null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
            return;
        }
        _open = new SyncPlanDialog(jobs, run, edit);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    /// <summary>Panel zadań się zmienił (edycja, usunięcie, uruchomienie) - otwarte okno odświeża listę.</summary>
    public static void RefreshOpen() => _open?.Reload();

    SyncPlanDialog(Func<IEnumerable<SyncJob>> jobs, Action<SyncJob> run, Action<SyncJob> edit) : base("Panel synchronizacji", 1080)
    {
        _jobs = jobs;
        _run = run;
        _edit = edit;
        Height = 480;
        MinHeight = 260;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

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
            Margin = new Thickness(20, 4, 20, 0),
        };

        var plain = TextStyle();
        var status = TextStyle();
        status.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        var ok = new DataTrigger { Binding = new Binding(nameof(SyncPlanRow.StatusKey)), Value = "OK" };
        ok.Setters.Add(new Setter(TextBlock.ForegroundProperty, OkBrush));
        var err = new DataTrigger { Binding = new Binding(nameof(SyncPlanRow.StatusKey)), Value = "ERR" };
        err.Setters.Add(new Setter(TextBlock.ForegroundProperty, AlertBrush));
        status.Triggers.Add(ok);
        status.Triggers.Add(err);

        DataGridTextColumn Col(string header, string binding, string sort, DataGridLength width, Style style) => new()
        {
            Header = header,
            Binding = new Binding(binding),
            SortMemberPath = sort,
            Width = width,
            ElementStyle = style,
        };
        var star = new DataGridLength(1, DataGridLengthUnitType.Star);
        _grid.Columns.Add(Col("Zadanie", nameof(SyncPlanRow.Name), nameof(SyncPlanRow.Name), star, plain));
        _grid.Columns.Add(Col("Grupa", nameof(SyncPlanRow.GroupText), nameof(SyncPlanRow.GroupText), new DataGridLength(130), plain));
        _grid.Columns.Add(Col("Rodzaj", nameof(SyncPlanRow.ModeText), nameof(SyncPlanRow.ModeText), new DataGridLength(110), plain));
        _grid.Columns.Add(Col("Harmonogram", nameof(SyncPlanRow.ScheduleText), nameof(SyncPlanRow.ScheduleText), new DataGridLength(220), plain));
        _grid.Columns.Add(Col("Ostatnio", nameof(SyncPlanRow.LastRunText), nameof(SyncPlanRow.LastRunSort), new DataGridLength(130), plain));
        _grid.Columns.Add(Col("Wynik", nameof(SyncPlanRow.StatusText), nameof(SyncPlanRow.StatusKey), new DataGridLength(70), status));
        _next = Col("Następne", nameof(SyncPlanRow.NextRunText), nameof(SyncPlanRow.NextRunSort), new DataGridLength(130), plain);
        _grid.Columns.Add(_next);

        var headerTemplate = (DataTemplate)Application.Current.FindResource("SortHeaderTemplate");
        foreach (var col in _grid.Columns) col.HeaderTemplate = headerTemplate;

        _grid.LoadingRow += (_, e) =>
        {
            if (e.Row.Item is SyncPlanRow r)
                e.Row.ToolTip = string.Join("\n", new[] { $"{r.Name} - {r.ModeText}" }
                    .Concat(r.Job.Pairs.Select(p => $"{p.Left}  {SyncRunner.PairArrow(r.Job.Mode)}  {p.Right}"))
                    .Concat(r.LastSummary.Length > 0 ? new[] { "Ostatnio: " + r.LastSummary } : Array.Empty<string>()));
        };
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && Services.Visuals.FindAncestor<DataGridRow>(src)?.Item is SyncPlanRow row)
                _edit(row.Job);
        };
        _grid.SelectionChanged += (_, _) => UpdateButtons();

        _count = Label("", secondary: true, size: 12);
        _count.VerticalAlignment = VerticalAlignment.Center;
        _runButton = new Button { Content = "Synchronizuj teraz", MinWidth = 140, Margin = new Thickness(0, 0, 8, 0) };
        _runButton.Click += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPlanRow r) _run(r.Job);
        };
        _editButton = new Button { Content = "Edytuj…", MinWidth = 100, Margin = new Thickness(0, 0, 8, 0) };
        _editButton.Click += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPlanRow r) _edit(r.Job);
        };
        var close = new Button { Content = "Zamknij", MinWidth = 100, IsCancel = true };
        close.Click += (_, _) => Close();

        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16), LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_editButton, Dock.Right);
        DockPanel.SetDock(_runButton, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_editButton);
        footer.Children.Add(_runButton);
        footer.Children.Add(_count);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(_grid);
        SetBody(root);

        Reload();
        UpdateButtons();

        // Terminy „dziś / jutro” i wyniki z harmonogramu (osobny proces) zmieniają się z czasem.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => Reload();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Activated += (_, _) => Reload();
        Action changed = () => Dispatcher.BeginInvoke(Reload);
        SyncHistory.Changed += changed;
        Closed += (_, _) => SyncHistory.Changed -= changed;
    }

    static Style TextStyle()
    {
        var s = new Style(typeof(TextBlock));
        s.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        s.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        return s;
    }

    void UpdateButtons() => _runButton.IsEnabled = _editButton.IsEnabled = _grid.SelectedItem is SyncPlanRow;

    /// <summary>Ta sama lista, odświeżany widok - zmiana ItemsSource skasowałaby sortowanie z nagłówka.</summary>
    void Reload()
    {
        var rows = SyncPlanRow.For(_jobs(), DateTime.Now);
        var selected = (_grid.SelectedItem as SyncPlanRow)?.Job.Id;
        _rows.Clear();
        _rows.AddRange(rows);
        if (_view == null)
        {
            _view = new ListCollectionView(_rows);
            _grid.ItemsSource = _view;
            // Domyślnie najbliższe uruchomienie na górze.
            _view.SortDescriptions.Add(new SortDescription(nameof(SyncPlanRow.NextRunSort), ListSortDirection.Ascending));
            _next.SortDirection = ListSortDirection.Ascending;
        }
        else _view.Refresh();
        if (selected != null) _grid.SelectedItem = _rows.FirstOrDefault(r => r.Job.Id == selected);
        int total = _jobs().Count();
        _count.Text = rows.Count == 0
            ? "Żadne zadanie nie ma harmonogramu. Termin ustawisz w edycji zadania (kliknięcie w zadanie w panelu Synchronizacja)."
            : $"{rows.Count} z {total} {SyncPreview.Pl(total, "zadania", "zadań", "zadań")} ma harmonogram · dwuklik: edycja";
    }
}
