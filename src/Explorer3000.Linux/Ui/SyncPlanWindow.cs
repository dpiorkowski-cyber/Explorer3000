using System.ComponentModel;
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
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Panel synchronizacji: wszystkie zadania z automatycznym harmonogramem w jednym miejscu, z terminami,
/// ostatnim wynikiem i najbliższym uruchomieniem. Pola wyboru do „Synchronizuj zaznaczone”.
/// Jedno okno na program, nie blokuje pracy.
/// </summary>
public sealed class SyncPlanWindow : Window
{
    static readonly IBrush OkBrush = Look.Ok;
    static IBrush StatusBrush(string? s) => s == "OK" ? OkBrush : s == "ERR" ? Look.Alert : s == "HELD" ? Look.Held : Look.TextColor;
    static SyncPlanWindow? _open;

    readonly Func<IEnumerable<SyncJob>> _jobs;
    readonly Action<IReadOnlyList<SyncJob>, string> _run;
    readonly Action<SyncJob> _edit;
    readonly DataGrid _grid;
    readonly GridSort _sort;
    readonly TextBlock _count = Steady.Lines(Look.Text("", 12, muted: true), 2);
    /// <summary>Pusta lista: dlaczego jest pusta i co kliknąć.</summary>
    readonly ListMessage _empty = new() { Margin = new Thickness(20, 44, 20, 0) };
    readonly Action<Control> _addMenu;
    readonly Button _runAll = new() { Content = L.T("Synchronizuj wszystko"), Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _runChecked = new() { Content = L.T("Synchronizuj zaznaczone"), Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _editButton = new() { Content = L.T("Edytuj…"), Margin = new Thickness(0, 0, 8, 0) };
    readonly CheckBox _all = new() { HorizontalAlignment = HorizontalAlignment.Center };
    readonly List<SyncPlanRow> _rows = new();
    /// <summary>Zaznaczone zadania (po id) - lista jest odtwarzana co 30 s, a zaznaczenie ma zostać.</summary>
    readonly HashSet<string> _checked = new();
    DataGridCollectionView? _view;
    bool _syncingAll;

    /// <param name="run">Uruchamia zadania po kolei (jedno: z podglądem zmian); drugi argument to opis do pytania.</param>
    /// <param name="addMenu">Menu „+”: nowe zadanie, import z FreeFileSync, nowa grupa - to samo co w panelu.</param>
    public static void ShowSingle(Func<IEnumerable<SyncJob>> jobs, Action<IReadOnlyList<SyncJob>, string> run, Action<SyncJob> edit, Action<Control> addMenu)
    {
        if (_open != null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
            return;
        }
        _open = new SyncPlanWindow(jobs, run, edit, addMenu);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    /// <summary>Panel zadań się zmienił (edycja, usunięcie, uruchomienie) - otwarte okno odświeża listę.</summary>
    public static void RefreshOpen() => _open?.Reload();

    SyncPlanWindow(Func<IEnumerable<SyncJob>> jobs, Action<IReadOnlyList<SyncJob>, string> run, Action<SyncJob> edit, Action<Control> addMenu)
    {
        _jobs = jobs;
        _run = run;
        _edit = edit;
        _addMenu = addMenu;
        Title = L.T("Panel synchronizacji");
        Width = 1500;
        // Węższy ekran: okno na jego szerokość, lista przewija się w bok.
        Opened += (_, _) =>
        {
            if (Screens.ScreenFromWindow(this) is { Scaling: > 0 } screen) Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling - 20);
        };
        Height = 480;
        MinHeight = 260;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = App.Config?.AlwaysOnTop == true;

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
            RowHeight = 30,
            Margin = new Thickness(20, 12, 20, 0),
        };
        _sort = new GridSort(_grid, () => _view);

        // Pole wyboru: kliknięcie zmienia zaznaczenie od razu (bez wcześniejszego wybierania wiersza).
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = _all,
            Width = new DataGridLength(44),
            CanUserSort = false,
            CanUserResize = false,
            CellTemplate = new FuncDataTemplate<SyncPlanRow>((_, _) =>
            {
                var c = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
                c.Bind(ToggleButtonChecked, new Binding(nameof(SyncPlanRow.Checked)) { Mode = BindingMode.TwoWay });
                return c;
            }, supportsRecycling: true),
        });

        DataGridColumn Col(string header, string binding, string sort, DataGridLength width)
        {
            var col = new DataGridTextColumn { Binding = new Binding(binding), Width = width };
            _sort.Add(col, header, sort);
            _grid.Columns.Add(col);
            return col;
        }
        Col(L.T("Zadanie"), nameof(SyncPlanRow.Name), nameof(SyncPlanRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star))
            .MinWidth = 180; // stałe kolumny zajmują ok. 1300 px: bez tego z nazwy zadania zostawała sama kropka
        Col(L.T("Grupa"), nameof(SyncPlanRow.GroupText), nameof(SyncPlanRow.GroupText), new DataGridLength(110));
        Col(L.T("Rodzaj"), nameof(SyncPlanRow.ModeText), nameof(SyncPlanRow.ModeText), new DataGridLength(100));
        Col(L.T("Harmonogram"), nameof(SyncPlanRow.ScheduleText), nameof(SyncPlanRow.ScheduleText), new DataGridLength(180));
        // Nagłówki w dwóch wierszach, żeby kolumny z datami zostały wąskie.
        Col(L.T("Ostatnio\nręcznie"), nameof(SyncPlanRow.LastManualText), nameof(SyncPlanRow.LastManualSort), new DataGridLength(154));
        Col(L.T("Ostatnio\nautomatycznie"), nameof(SyncPlanRow.LastScheduledText), nameof(SyncPlanRow.LastScheduledSort), new DataGridLength(154));
        var status = new DataGridTemplateColumn
        {
            Width = new DataGridLength(100),
            CellTemplate = new FuncDataTemplate<SyncPlanRow>((_, _) =>
            {
                var t = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(SyncPlanRow.StatusText)));
                GridCells.Colored(t, nameof(SyncPlanRow.StatusKey), s => StatusBrush(s as string));
                return t;
            }, supportsRecycling: true),
        };
        _sort.Add(status, L.T("Wynik"), nameof(SyncPlanRow.StatusKey));
        _grid.Columns.Add(status);
        Col(L.T("Ostatni\nsukces"), nameof(SyncPlanRow.LastSuccessText), nameof(SyncPlanRow.LastSuccessSort), new DataGridLength(176)); // „⚠” = kopia nieaktualna
        var next = Col(L.T("Następne\nautomatycznie"), nameof(SyncPlanRow.NextRunText), nameof(SyncPlanRow.NextRunSort), new DataGridLength(154));
        // Historia synchronizacji z filtrem na to jedno zadanie.
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Historia"),
            Width = new DataGridLength(90),
            CanUserSort = false,
            CellTemplate = new FuncDataTemplate<SyncPlanRow>((_, _) =>
            {
                var b = new Button
                {
                    Content = L.T("Pokaż"), Padding = new Thickness(6, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center,
                };
                GridCells.Colored(b, Look.AccentText);
                b.Click += (_, _) =>
                {
                    if (b.DataContext is SyncPlanRow r) SyncHistoryWindow.ShowSingle(r.Job.Id);
                };
                return b;
            }, supportsRecycling: true),
        });

        ToolTip.SetTip(_all, L.T("Zaznacz wszystkie / żadne"));
        _all.IsCheckedChanged += (_, _) =>
        {
            if (_syncingAll || _all.IsChecked == null) return;
            bool on = _all.IsChecked == true;
            _syncingAll = true;
            foreach (var r in _rows) r.Checked = on;
            _syncingAll = false;
            CheckedChanged();
        };

        _grid.DoubleTapped += (_, e) =>
        {
            if (e.Source is CheckBox) return;
            if (_grid.SelectedItem is SyncPlanRow r) _edit(r.Job);
        };
        // Spacja zaznacza i odznacza wybrany wiersz.
        _grid.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Space && _grid.SelectedItem is SyncPlanRow r)
            {
                e.Handled = true;
                r.Checked = !r.Checked;
            }
        };
        _grid.SelectionChanged += (_, _) => UpdateButtons();

        var add = new Button { Content = "+", FontSize = 15, Padding = new Thickness(12, 2), Margin = new Thickness(0, 0, 12, 0), Background = Look.Accent, Foreground = Look.OnAccent };
        ToolTip.SetTip(add, L.T("Nowe zadanie albo import z FreeFileSync"));
        add.Click += (_, _) => addMenu(add);
        ToolTip.SetTip(_runAll, L.T("Wszystkie zadania z listy, po kolei"));
        _runAll.Click += (_, _) => _run(Ordered(_rows).Select(r => r.Job).ToList(), L.T("wszystkie zadania z harmonogramem"));
        _runChecked.Classes.Add("accent");
        _runChecked.Click += (_, _) =>
        {
            var list = CheckedOrSelected();
            if (list.Count > 0) _run(list, L.T("zaznaczone zadania"));
        };
        _editButton.Click += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPlanRow r) _edit(r.Job);
        };

        var report = new Button { Content = L.T("Raport zadań"), Margin = new Thickness(0, 0, 12, 0) };
        ToolTip.SetTip(report, L.T("Wszystkie zadania (także bez harmonogramu): ustawienia i stan, w Markdown - do dokumentacji"));
        report.Click += (_, _) => ShowJobsReport();
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        close.Click += (_, _) => Close();
        Steady.Captions(_runChecked, L.T("Synchronizuj zaznaczone"), L.T($"Synchronizuj zaznaczone ({999})"));
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        DockPanel.SetDock(add, Dock.Left);
        DockPanel.SetDock(report, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_runChecked, Dock.Right);
        DockPanel.SetDock(_runAll, Dock.Right);
        DockPanel.SetDock(_editButton, Dock.Right);
        footer.Children.Add(add);
        footer.Children.Add(report);
        footer.Children.Add(close);
        footer.Children.Add(_runChecked);
        footer.Children.Add(_runAll);
        footer.Children.Add(_editButton);
        _count.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_count);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new Panel { Children = { _grid, _empty } });
        Content = root;

        Reload();
        _sort.Set(next, descending: false); // domyślnie najbliższe uruchomienie na górze

        // Terminy „dziś / jutro” i wyniki z harmonogramu (osobny proces) zmieniają się z czasem.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => Reload();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Activated += async (_, _) =>
        {
            await Task.Delay(FavoritesPanel.ActivationClickMs); // nie w chwili kliknięcia, które aktywowało okno
            Reload();
        };
        Action changed = () => Dispatcher.UIThread.Post(Reload);
        SyncHistory.Changed += changed;
        Closed += (_, _) => SyncHistory.Changed -= changed;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    static readonly AvaloniaProperty ToggleButtonChecked = Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty;

    /// <summary>Wiersze w kolejności widocznej na liście (po wybranym sortowaniu).</summary>
    IEnumerable<SyncPlanRow> Ordered(IEnumerable<SyncPlanRow> rows)
    {
        var set = rows.ToHashSet();
        return _view == null ? set : _view.Cast<SyncPlanRow>().Where(set.Contains);
    }

    /// <summary>Zaznaczone polami wyboru; bez zaznaczonych - wybrany wiersz.</summary>
    List<SyncJob> CheckedOrSelected()
    {
        var list = Ordered(_rows.Where(r => r.Checked)).Select(r => r.Job).ToList();
        if (list.Count == 0 && _grid.SelectedItem is SyncPlanRow r) list.Add(r.Job);
        return list;
    }

    void CheckedChanged()
    {
        if (_syncingAll) return;
        _checked.Clear();
        foreach (var r in _rows.Where(r => r.Checked)) _checked.Add(r.Job.Id);
        int n = _checked.Count;
        _syncingAll = true;
        _all.IsChecked = n == 0 ? false : n == _rows.Count ? true : null;
        _syncingAll = false;
        UpdateButtons();
    }

    /// <summary>Raport wszystkich zadań (E2): zapis do pliku i okno raportu z „Otwórz w Markdown” / „Pokaż plik raportu”.</summary>
    void ShowJobsReport()
    {
        try
        {
            var (path, md) = SyncJobsReport.Write(_jobs());
            new ReportWindow(L.T("Raport zadań"), md, path, guide: true).Show();
        }
        catch (Exception ex)
        {
            _ = ReportFailedAsync(ex.Message);
        }
    }

    async Task ReportFailedAsync(string error)
    {
        if (await Dialogs.Retry(this, L.T("Raport zadań"), L.F("Nie udało się zapisać raportu: {0}", SystemMessages.Explain(error))))
            ShowJobsReport();
    }

    void UpdateButtons()
    {
        int n = _rows.Count(r => r.Checked);
        _runChecked.Content = n > 0 ? L.T($"Synchronizuj zaznaczone ({n})") : L.T("Synchronizuj zaznaczone");
        bool selected = _grid.SelectedItem is SyncPlanRow;
        ToolTip.SetTip(_runChecked, L.T("Zaznaczone zadania, po kolei"));
        Pieces.Enable(_runChecked, n > 0 || selected, L.T("Zaznacz zadania polami wyboru albo wybierz jedno na liście."));
        Pieces.Enable(_runAll, _rows.Count > 0, L.T("Na liście nie ma żadnego zadania."));
        Pieces.Enable(_editButton, selected, L.T("Najpierw wybierz zadanie na liście."));
    }

    /// <summary>Ta sama lista, odświeżany widok - zostaje sortowanie wybrane w nagłówku.</summary>
    void Reload()
    {
        var rows = SyncPlanRow.For(_jobs(), DateTime.Now);
        if (_view != null && SyncPlanRow.Same(_rows, rows))
        {
            ShowCount(rows.Count);
            return;
        }
        var selected = (_grid.SelectedItem as SyncPlanRow)?.Job.Id;
        foreach (var r in _rows) r.PropertyChanged -= OnRowChanged;
        _rows.Clear();
        _rows.AddRange(rows);
        foreach (var r in _rows)
        {
            r.Checked = _checked.Contains(r.Job.Id);
            r.PropertyChanged += OnRowChanged;
        }
        if (_view == null)
        {
            _view = new DataGridCollectionView(_rows);
            _grid.ItemsSource = _view;
        }
        else _view.Refresh();
        if (selected != null) _grid.SelectedItem = _rows.FirstOrDefault(r => r.Job.Id == selected);
        ShowCount(rows.Count);
        CheckedChanged();
    }

    void ShowCount(int count)
    {
        int total = _jobs().Count();
        _count.Text = count == 0 ? "" : L.T($"{count} z {total} {SyncPreview.Pl(total, "zadania", "zadań", "zadań")} ma harmonogram · dwuklik: edycja · spacja: zaznacz");
        ShowEmpty(count, total);
    }

    /// <summary>Lista pokazuje tylko zadania z harmonogramem: pusta mówi, skąd wziąć pierwsze, i ma do tego przycisk.</summary>
    void ShowEmpty(int count, int total)
    {
        if (count > 0)
        {
            _empty.Hide();
            return;
        }
        if (total == 0)
        {
            var add = new Button { Content = L.T("Dodaj zadanie…") };
            add.Click += (_, _) => _addMenu(add);
            _empty.Show(L.T("Nie ma jeszcze żadnego zadania"), L.T("Po dodaniu zadania ustaw mu termin, a pojawi się na tej liście."), add);
            return;
        }
        var schedule = new Button { Content = L.T("Ustaw termin…") };
        schedule.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            foreach (var job in _jobs())
            {
                var item = new MenuItem { Header = new TextBlock { Text = job.Name, MaxWidth = 480, TextTrimming = TextTrimming.CharacterEllipsis } };
                item.Click += (_, _) => _edit(job);
                menu.Items.Add(item);
            }
            menu.Open(schedule);
        };
        _empty.Show(L.T("Żadne zadanie nie ma harmonogramu"), L.T("Wybierz zadanie i w oknie, które się otworzy, kliknij „+ Dodaj termin”."), schedule);
    }

    void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SyncPlanRow.Checked)) CheckedChanged();
    }
}
