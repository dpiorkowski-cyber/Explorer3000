using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using Explorer3000.Services;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Panel synchronizacji: wszystkie zadania z automatycznym harmonogramem w jednym miejscu, z terminami,
/// ostatnim wynikiem i najbliższym uruchomieniem. Pola wyboru do „Synchronizuj zaznaczone”.
/// Jedno okno na program, nie blokuje pracy.
/// </summary>
public sealed class SyncPlanDialog : DialogBase
{
    static readonly Brush OkBrush = Look.Ok;
    static readonly Brush AlertBrush = Look.Alert;
    static SyncPlanDialog? _open;

    readonly Func<IEnumerable<SyncJob>> _jobs;
    readonly Action<IReadOnlyList<SyncJob>, string> _run;
    readonly Action<SyncJob> _edit;
    readonly DataGrid _grid;
    readonly TextBlock _count;
    /// <summary>Pusta lista: dlaczego jest pusta i co kliknąć.</summary>
    readonly ListMessage _empty = new() { Margin = new Thickness(20, 44, 20, 0) };
    readonly Action<FrameworkElement> _addMenu;
    readonly Button _runAll;
    readonly Button _runChecked;
    readonly Button _editButton;
    readonly CheckBox _all = new() { ToolTip = L.T("Zaznacz wszystkie / żadne"), Margin = new Thickness(2, 0, 0, 0) };
    readonly List<SyncPlanRow> _rows = new();
    /// <summary>Zaznaczone zadania (po id) - lista jest odtwarzana co 30 s, a zaznaczenie ma zostać.</summary>
    readonly HashSet<string> _checked = new();
    ListCollectionView? _view;
    DataGridColumn _next = null!;
    bool _syncingAll;

    /// <param name="run">Uruchamia zadania po kolei (jedno: z podglądem zmian); drugi argument to opis do pytania.</param>
    /// <param name="addMenu">Menu „+”: nowe zadanie, import z FreeFileSync, nowa grupa - to samo co w panelu.</param>
    public static void ShowSingle(Func<IEnumerable<SyncJob>> jobs, Action<IReadOnlyList<SyncJob>, string> run, Action<SyncJob> edit, Action<FrameworkElement> addMenu)
    {
        if (_open != null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
            return;
        }
        _open = new SyncPlanDialog(jobs, run, edit, addMenu);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    /// <summary>Panel zadań się zmienił (edycja, usunięcie, uruchomienie) - otwarte okno odświeża listę.</summary>
    public static void RefreshOpen() => _open?.Reload();

    SyncPlanDialog(Func<IEnumerable<SyncJob>> jobs, Action<IReadOnlyList<SyncJob>, string> run, Action<SyncJob> edit, Action<FrameworkElement> addMenu)
        : base(L.T("Panel synchronizacji"), Math.Min(1460, SystemParameters.WorkArea.Width - 20))
    {
        _jobs = jobs;
        _run = run;
        _edit = edit;
        _addMenu = addMenu;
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
            SelectionUnit = DataGridSelectionUnit.FullRow,
            RowHeight = 28,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible, // pojawiający się pasek zwężałby kolumny
            Background = Brushes.Transparent,
            Margin = new Thickness(20, 4, 20, 0),
            RowStyle = (Style)Application.Current.FindResource("E3GridRowStyle"),
            CellStyle = (Style)Application.Current.FindResource("E3GridCellStyle"),
        };

        var plain = TextStyle();
        var status = TextStyle();
        status.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        var ok = new DataTrigger { Binding = new Binding(nameof(SyncPlanRow.StatusKey)), Value = "OK" };
        ok.Setters.Add(Look.Setter(TextBlock.ForegroundProperty, OkBrush));
        var err = new DataTrigger { Binding = new Binding(nameof(SyncPlanRow.StatusKey)), Value = "ERR" };
        err.Setters.Add(Look.Setter(TextBlock.ForegroundProperty, AlertBrush));
        var held = new DataTrigger { Binding = new Binding(nameof(SyncPlanRow.StatusKey)), Value = "HELD" };
        held.Setters.Add(Look.Setter(TextBlock.ForegroundProperty, SyncJobDialog.HeldBrush));
        status.Triggers.Add(ok);
        status.Triggers.Add(err);
        status.Triggers.Add(held);

        DataGridTextColumn Col(string header, string binding, string sort, DataGridLength width, Style style) => new()
        {
            Header = header,
            Binding = new Binding(binding),
            SortMemberPath = sort,
            Width = width,
            ElementStyle = style,
        };

        // Pole wyboru: kliknięcie zmienia zaznaczenie od razu (bez wcześniejszego wybierania wiersza).
        var check = new DataGridTemplateColumn
        {
            Header = _all,
            Width = new DataGridLength(36),
            CanUserSort = false,
            CanUserResize = false,
            CellTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <CheckBox IsChecked=""{Binding Checked, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"" Focusable=""False"" />
</DataTemplate>"),
        };
        _grid.Columns.Add(check);

        var star = new DataGridLength(1, DataGridLengthUnitType.Star);
        var name = Col(L.T("Zadanie"), nameof(SyncPlanRow.Name), nameof(SyncPlanRow.Name), star, plain);
        name.MinWidth = 180; // stałe kolumny zajmują ok. 1250 px: bez tego z nazwy zadania zostawała sama kropka
        _grid.Columns.Add(name);
        _grid.Columns.Add(Col(L.T("Grupa"), nameof(SyncPlanRow.GroupText), nameof(SyncPlanRow.GroupText), new DataGridLength(130), plain));
        _grid.Columns.Add(Col(L.T("Rodzaj"), nameof(SyncPlanRow.ModeText), nameof(SyncPlanRow.ModeText), new DataGridLength(110), plain));
        _grid.Columns.Add(Col(L.T("Harmonogram"), nameof(SyncPlanRow.ScheduleText), nameof(SyncPlanRow.ScheduleText), new DataGridLength(220), plain));
        // Nagłówki w dwóch wierszach, żeby kolumny z datami zostały wąskie.
        _grid.Columns.Add(Col(L.T("Ostatnio\nręcznie"), nameof(SyncPlanRow.LastManualText), nameof(SyncPlanRow.LastManualSort), new DataGridLength(140), plain));
        _grid.Columns.Add(Col(L.T("Ostatnio\nautomatycznie"), nameof(SyncPlanRow.LastScheduledText), nameof(SyncPlanRow.LastScheduledSort), new DataGridLength(140), plain));
        _grid.Columns.Add(Col(L.T("Wynik"), nameof(SyncPlanRow.StatusText), nameof(SyncPlanRow.StatusKey), new DataGridLength(100), status));
        _grid.Columns.Add(Col(L.T("Ostatni\nsukces"), nameof(SyncPlanRow.LastSuccessText), nameof(SyncPlanRow.LastSuccessSort), new DataGridLength(160), plain)); // „⚠” = kopia nieaktualna
        _next = Col(L.T("Następne\nautomatycznie"), nameof(SyncPlanRow.NextRunText), nameof(SyncPlanRow.NextRunSort), new DataGridLength(145), plain);
        _grid.Columns.Add(_next);
        // Historia synchronizacji z filtrem na to jedno zadanie.
        var history = new DataGridTemplateColumn
        {
            Header = L.T("Historia"),
            Width = new DataGridLength(80),
            CanUserSort = false,
            CellTemplate = (DataTemplate)XamlReader.Parse($@"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <TextBlock VerticalAlignment=""Center""><Hyperlink Tag=""history"" Foreground=""{{DynamicResource E3AccentTextBrush}}"">{System.Security.SecurityElement.Escape(L.T("Pokaż"))}</Hyperlink></TextBlock>
</DataTemplate>"),
        };
        _grid.Columns.Add(history);
        _grid.AddHandler(System.Windows.Documents.Hyperlink.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is System.Windows.Documents.Hyperlink { DataContext: SyncPlanRow row, Tag: "history" })
            {
                e.Handled = true;
                SyncHistoryDialog.ShowSingle(row.Job.Id);
            }
        }));

        var headerTemplate = (DataTemplate)Application.Current.FindResource("SortHeaderTemplate");
        foreach (var col in _grid.Columns.Skip(1)) col.HeaderTemplate = headerTemplate;

        _all.Click += (_, _) =>
        {
            bool on = _all.IsChecked == true;
            _syncingAll = true;
            foreach (var r in _rows) r.Checked = on;
            _syncingAll = false;
            CheckedChanged();
        };

        _grid.LoadingRow += (_, e) =>
        {
            if (e.Row.Item is SyncPlanRow r)
                e.Row.ToolTip = string.Join("\n", new[] { $"{r.Name} - {r.ModeText}" }
                    .Concat(r.Job.IsFolders ? r.Job.Pairs.Select(p => $"{p.Left}  {SyncRunner.PairArrow(r.Job.Mode)}  {p.Right}") : new[] { SyncBackups.Describe(r.Job) })
                    .Concat(r.LastSummary.Length > 0 ? new[] { L.T($"Ostatnio: {r.LastSummary}") } : Array.Empty<string>()));
        };
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && src is not System.Windows.Controls.Primitives.ToggleButton &&
                Services.Visuals.FindAncestor<DataGridRow>(src)?.Item is SyncPlanRow row)
                _edit(row.Job);
        };
        // Spacja zaznacza i odznacza wybrany wiersz, jak na listach plików z polami wyboru.
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space && _grid.SelectedItem is SyncPlanRow r)
            {
                e.Handled = true;
                r.Checked = !r.Checked;
            }
        };
        _grid.SelectionChanged += (_, _) => UpdateButtons();

        _count = Steady.Lines(Label("", secondary: true, size: 12), 2);
        _count.VerticalAlignment = VerticalAlignment.Center;

        var add = new Button
        {
            Content = "+",
            FontSize = 15,
            Padding = new Thickness(10, 0, 10, 2),
            Margin = new Thickness(0, 0, 12, 0),
            ToolTip = L.T("Nowe zadanie albo import z FreeFileSync"),
            Foreground = Look.OnAccent,
        };
        add.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        add.Click += (_, _) => addMenu(add);

        _runAll = new Button { Content = L.T("Synchronizuj wszystko"), MinWidth = 150, Margin = new Thickness(0, 0, 8, 0), ToolTip = L.T("Wszystkie zadania z listy, po kolei") };
        _runAll.Click += (_, _) =>
        {
            var all = Ordered(_rows).Select(r => r.Job).ToList();
            _run(all, L.T("wszystkie zadania z harmonogramem"));
        };
        _runChecked = new Button { Content = L.T("Synchronizuj zaznaczone"), MinWidth = 170, Margin = new Thickness(0, 0, 8, 0) };
        _runChecked.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _runChecked.Foreground = Look.OnAccent;
        _runChecked.Click += (_, _) =>
        {
            var list = CheckedOrSelected();
            if (list.Count > 0) _run(list, L.T("zaznaczone zadania"));
        };
        _editButton = new Button { Content = L.T("Edytuj…"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        _editButton.Click += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPlanRow r) _edit(r.Job);
        };
        var report = new Button { Content = L.T("Raport zadań"), MinWidth = 110, Margin = new Thickness(0, 0, 12, 0), ToolTip = L.T("Wszystkie zadania (także bez harmonogramu): ustawienia i stan, w Markdown - do dokumentacji") };
        report.Click += (_, _) => ShowJobsReport();
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true };
        close.Click += (_, _) => Close();

        Steady.Captions(_runChecked, L.T("Synchronizuj zaznaczone"), L.T($"Synchronizuj zaznaczone ({999})"));
        foreach (var b in new[] { _runAll, _runChecked, _editButton }) ToolTipService.SetShowOnDisabled(b, true);
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16), LastChildFill = true };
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
        footer.Children.Add(_count);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new Grid { Children = { _grid, _empty } });
        SetBody(root);

        Reload();

        // Terminy „dziś / jutro” i wyniki z harmonogramu (osobny proces) zmieniają się z czasem.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => Reload();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Activated += async (_, _) =>
        {
            await Task.Delay(Controls.FavoritesPanel.ActivationClickMs); // nie w chwili kliknięcia, które aktywowało okno
            Reload();
        };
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

    /// <summary>Wiersze w kolejności widocznej na liście (po wybranym sortowaniu).</summary>
    IEnumerable<SyncPlanRow> Ordered(IEnumerable<SyncPlanRow> rows) =>
        _view == null ? rows : _view.Cast<SyncPlanRow>().Where(rows.Contains);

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
        _all.IsChecked = n == 0 ? false : n == _rows.Count ? true : null;
        UpdateButtons();
    }

    void UpdateButtons()
    {
        int n = _rows.Count(r => r.Checked);
        _runChecked.Content = n > 0 ? L.T($"Synchronizuj zaznaczone ({n})") : L.T("Synchronizuj zaznaczone");
        bool selected = _grid.SelectedItem is SyncPlanRow;
        _runChecked.IsEnabled = n > 0 || selected;
        _runChecked.ToolTip = n > 0 || selected ? L.T("Zaznaczone zadania, po kolei") : L.T("Zaznacz zadania polami wyboru albo wybierz jedno na liście.");
        _runAll.IsEnabled = _rows.Count > 0;
        _runAll.ToolTip = _rows.Count > 0 ? L.T("Wszystkie zadania z listy, po kolei") : L.T("Na liście nie ma żadnego zadania.");
        _editButton.IsEnabled = selected;
        _editButton.ToolTip = selected ? null : L.T("Najpierw wybierz zadanie na liście.");
    }

    /// <summary>Ta sama lista, odświeżany widok - zmiana ItemsSource skasowałaby sortowanie z nagłówka.</summary>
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
            _view = new ListCollectionView(_rows);
            _grid.ItemsSource = _view;
            // Domyślnie najbliższe uruchomienie na górze.
            _view.SortDescriptions.Add(new SortDescription(nameof(SyncPlanRow.NextRunSort), ListSortDirection.Ascending));
            _next.SortDirection = ListSortDirection.Ascending;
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
            var menu = new ContextMenu { PlacementTarget = schedule, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var job in _jobs())
            {
                var item = new MenuItem { Header = new TextBlock { Text = job.Name, MaxWidth = 480, TextTrimming = TextTrimming.CharacterEllipsis } };
                item.Click += (_, _) => _edit(job);
                menu.Items.Add(item); // układ: nowe menu, jeszcze nie jest otwarte
            }
            menu.IsOpen = true;
        };
        _empty.Show(L.T("Żadne zadanie nie ma harmonogramu"), L.T("Wybierz zadanie i w oknie, które się otworzy, kliknij „+ Dodaj termin”."), schedule);
    }

    void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SyncPlanRow.Checked)) CheckedChanged();
    }

    /// <summary>Raport wszystkich zadań (E2): zapis do pliku i okno raportu z „Otwórz w Markdown” / „Pokaż plik raportu”.</summary>
    void ShowJobsReport()
    {
        try
        {
            var (path, md) = SyncJobsReport.Write(_jobs());
            new ReportDialog(L.T("Raport zadań"), md, path, guide: true).Show();
        }
        catch (Exception ex)
        {
            if (ChoiceDialog.Retry(this, L.T("Raport zadań"), L.F("Nie udało się zapisać raportu: {0}", SystemMessages.Explain(ex.Message))))
                ShowJobsReport();
        }
    }
}
