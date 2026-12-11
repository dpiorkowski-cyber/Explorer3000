using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Panel synchronizacji: wszystkie zadania z automatycznym harmonogramem w jednym miejscu, z terminami,
/// ostatnim wynikiem i najbliższym uruchomieniem. Jedno okno na program, nie blokuje pracy.
/// </summary>
public sealed class SyncPlanWindow : Window
{
    static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3CA55C"));
    static readonly IValueConverter StatusBrush = new FuncValueConverter<string, IBrush?>(s => s == "OK" ? OkBrush : s == "ERR" ? Look.Alert : null);
    static SyncPlanWindow? _open;

    readonly Func<IEnumerable<SyncJob>> _jobs;
    readonly Action<SyncJob> _run;
    readonly Action<SyncJob> _edit;
    readonly DataGrid _grid;
    readonly GridSort _sort;
    readonly TextBlock _count = Look.Text("", 12, muted: true);
    readonly Button _runButton = new() { Content = "Synchronizuj teraz", Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _editButton = new() { Content = "Edytuj…", Margin = new Thickness(0, 0, 8, 0) };
    readonly List<SyncPlanRow> _rows = new();
    DataGridCollectionView? _view;

    public static void ShowSingle(Func<IEnumerable<SyncJob>> jobs, Action<SyncJob> run, Action<SyncJob> edit)
    {
        if (_open != null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
            return;
        }
        _open = new SyncPlanWindow(jobs, run, edit);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    /// <summary>Panel zadań się zmienił (edycja, usunięcie, uruchomienie) - otwarte okno odświeża listę.</summary>
    public static void RefreshOpen() => _open?.Reload();

    SyncPlanWindow(Func<IEnumerable<SyncJob>> jobs, Action<SyncJob> run, Action<SyncJob> edit)
    {
        _jobs = jobs;
        _run = run;
        _edit = edit;
        Title = "Panel synchronizacji";
        Width = 1080;
        Height = 480;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = true,
            CanUserResizeColumns = true,
            CanUserReorderColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Single,
            RowHeight = 28,
            Margin = new Thickness(20, 12, 20, 0),
        };
        _sort = new GridSort(_grid, () => _view);

        DataGridColumn Col(string header, string binding, string sort, DataGridLength width)
        {
            var col = new DataGridTextColumn { Binding = new Binding(binding), Width = width };
            _sort.Add(col, header, sort);
            _grid.Columns.Add(col);
            return col;
        }
        Col("Zadanie", nameof(SyncPlanRow.Name), nameof(SyncPlanRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star));
        Col("Grupa", nameof(SyncPlanRow.GroupText), nameof(SyncPlanRow.GroupText), new DataGridLength(130));
        Col("Rodzaj", nameof(SyncPlanRow.ModeText), nameof(SyncPlanRow.ModeText), new DataGridLength(110));
        Col("Harmonogram", nameof(SyncPlanRow.ScheduleText), nameof(SyncPlanRow.ScheduleText), new DataGridLength(220));
        Col("Ostatnio", nameof(SyncPlanRow.LastRunText), nameof(SyncPlanRow.LastRunSort), new DataGridLength(130));
        var status = new DataGridTemplateColumn
        {
            Width = new DataGridLength(80),
            CellTemplate = new FuncDataTemplate<SyncPlanRow>((_, _) =>
            {
                var t = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(SyncPlanRow.StatusText)));
                t.Bind(TextBlock.ForegroundProperty, new Binding(nameof(SyncPlanRow.StatusKey)) { Converter = StatusBrush });
                return t;
            }, supportsRecycling: true),
        };
        _sort.Add(status, "Wynik", nameof(SyncPlanRow.StatusKey));
        _grid.Columns.Add(status);
        var next = Col("Następne", nameof(SyncPlanRow.NextRunText), nameof(SyncPlanRow.NextRunSort), new DataGridLength(130));

        _grid.DoubleTapped += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPlanRow r) _edit(r.Job);
        };
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _runButton.Click += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPlanRow r) _run(r.Job);
        };
        _editButton.Click += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPlanRow r) _edit(r.Job);
        };

        var close = new Button { Content = "Zamknij", MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_editButton, Dock.Right);
        DockPanel.SetDock(_runButton, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_editButton);
        footer.Children.Add(_runButton);
        _count.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_count);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(_grid);
        Content = root;

        Reload();
        _sort.Set(next, descending: false); // domyślnie najbliższe uruchomienie na górze
        UpdateButtons();

        // Terminy „dziś / jutro” i wyniki z harmonogramu (osobny proces) zmieniają się z czasem.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => Reload();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Activated += (_, _) => Reload();
        Action changed = () => Dispatcher.UIThread.Post(Reload);
        SyncHistory.Changed += changed;
        Closed += (_, _) => SyncHistory.Changed -= changed;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    void UpdateButtons() => _runButton.IsEnabled = _editButton.IsEnabled = _grid.SelectedItem is SyncPlanRow;

    /// <summary>Ta sama lista, odświeżany widok - zostaje sortowanie wybrane w nagłówku.</summary>
    void Reload()
    {
        var rows = SyncPlanRow.For(_jobs(), DateTime.Now);
        var selected = (_grid.SelectedItem as SyncPlanRow)?.Job.Id;
        _rows.Clear();
        _rows.AddRange(rows);
        if (_view == null)
        {
            _view = new DataGridCollectionView(_rows);
            _grid.ItemsSource = _view;
        }
        else _view.Refresh();
        if (selected != null) _grid.SelectedItem = _rows.FirstOrDefault(r => r.Job.Id == selected);
        int total = _jobs().Count();
        _count.Text = rows.Count == 0
            ? "Żadne zadanie nie ma harmonogramu. Termin ustawisz w edycji zadania (kliknięcie w zadanie w panelu Synchronizacja)."
            : $"{rows.Count} z {total} {SyncPreview.Pl(total, "zadania", "zadań", "zadań")} ma harmonogram · dwuklik: edycja";
    }
}
