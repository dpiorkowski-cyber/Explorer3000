using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using Explorer3000.Services;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Historia synchronizacji: wszystkie uruchomienia wszystkich zadań (z panelu i z harmonogramu) jako lista
/// z sortowaniem. Każdy wiersz ma odnośnik do okna z podsumowaniem i do pełnego raportu w Markdownie.
/// Jedno okno na program, nie blokuje pracy.
/// </summary>
public sealed class SyncHistoryDialog : DialogBase
{
    static readonly Brush OkBrush = Look.Ok;
    static readonly Brush AlertBrush = Look.Alert;
    static SyncHistoryDialog? _open;

    readonly DataGrid _grid;
    readonly TextBlock _count;
    readonly ComboBox _period, _outcome, _job;
    readonly Button _prev, _next;
    readonly TextBlock _pageText;
    /// <summary>Wiersze bieżącej strony (źródło widoku z sortowaniem).</summary>
    readonly List<SyncHistoryEntry> _entries = new();
    List<SyncHistoryEntry> _all = new();
    (DateTime, long)? _stamp;
    int _page;
    ListCollectionView? _view;
    DataGridColumn _started = null!;

    /// <summary>
    /// Pokazuje okno historii (drugie kliknięcie tylko je wysuwa na wierzch). <paramref name="jobId"/> ustawia filtr
    /// na jedno zadanie (z okna zadania i z menu zadania w panelu); null zostawia wybrany filtr.
    /// </summary>
    public static void ShowSingle(string? jobId = null)
    {
        if (_open == null)
        {
            _open = new SyncHistoryDialog();
            _open.Closed += (_, _) => _open = null;
            _open.Show();
        }
        else if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
        if (jobId != null) _open.SelectJob(jobId);
        _open.Activate();
    }

    /// <summary>Pozycje filtru zadań (jak panel Synchronizacja: grupy i wcięte zadania; pozycja 0 = wszystkie / pasujące).</summary>
    List<SyncJobChoice> _choices = new();

    SyncJobChoice? SelectedChoice => _job.SelectedIndex >= 0 && _job.SelectedIndex < _choices.Count ? _choices[_job.SelectedIndex] : null;

    void SelectJob(string jobId)
    {
        if (_search.Text.Length > 0) _search.Text = ""; // zadanie z okna zadania mogło odpaść przez szukanie
        int i = _choices.FindIndex(c => !c.IsGroup && c.Ids != null && c.Ids.Count == 1 && c.Ids.Contains(jobId));
        if (i >= 0) _job.SelectedIndex = i;
    }

    /// <summary>Lista zadań filtru: obecne zadania (z grupami) i usunięte z historii; wybór zostaje, dopóki jest na liście.</summary>
    void RefreshJobs()
    {
        var keep = SelectedChoice;
        var choices = SyncHistoryFilter.JobTree(App.Config, _all, _search.Text);
        if (choices.Count == _choices.Count && choices.Zip(_choices).All(p => p.First.Same(p.Second))) return;
        _choices = choices;
        _refreshingJobs = true;
        _job.Items.Clear();
        foreach (var c in choices)
        {
            var item = new ComboBoxItem { Content = c.Display };
            if (c.IsGroup || c.Ids == null) item.FontWeight = FontWeights.SemiBold;
            _job.Items.Add(item);
        }
        int i = keep == null ? -1 : choices.FindIndex(c => c.Same(keep));
        _job.SelectedIndex = Math.Max(0, i);
        _refreshingJobs = false;
    }
    bool _refreshingJobs;
    readonly Wpf.Ui.Controls.TextBox _search = new() { Width = 200, Margin = new Thickness(0, 0, 8, 0) };

    SyncHistoryDialog() : base(L.T("Historia synchronizacji"), 1040)
    {
        Height = 600;
        MinHeight = 300;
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
            Background = Brushes.Transparent,
            RowStyle = (Style)Application.Current.FindResource("E3GridRowStyle"),
            CellStyle = (Style)Application.Current.FindResource("E3GridCellStyle"),
            EnableRowVirtualization = true,
            Margin = new Thickness(20, 4, 20, 0),
        };
        VirtualizingPanel.SetIsVirtualizing(_grid, true);
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);

        var plain = TextStyle(HorizontalAlignment.Left);
        var right = TextStyle(HorizontalAlignment.Right);
        right.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(0, 0, 14, 0)));
        var status = TextStyle(HorizontalAlignment.Left);
        status.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        status.Setters.Add(new Setter(TextBlock.ForegroundProperty, AlertBrush));
        var ok = new DataTrigger { Binding = new Binding(nameof(SyncHistoryEntry.Status)), Value = "OK" };
        ok.Setters.Add(new Setter(TextBlock.ForegroundProperty, OkBrush));
        status.Triggers.Add(ok);
        var held = new DataTrigger { Binding = new Binding(nameof(SyncHistoryEntry.Status)), Value = SyncReport.Held };
        held.Setters.Add(new Setter(TextBlock.ForegroundProperty, SyncJobDialog.HeldBrush));
        status.Triggers.Add(held);

        DataGridTextColumn Col(string header, string binding, string sort, DataGridLength width, Style style) => new()
        {
            Header = header,
            Binding = new Binding(binding),
            SortMemberPath = sort,
            Width = width,
            ElementStyle = style,
        };
        var started = Col(L.T("Czas wykonania"), nameof(SyncHistoryEntry.StartedText), nameof(SyncHistoryEntry.Started), new DataGridLength(150), plain);
        _grid.Columns.Add(Col(L.T("Zadanie"), nameof(SyncHistoryEntry.JobName), nameof(SyncHistoryEntry.JobName), new DataGridLength(1, DataGridLengthUnitType.Star), plain));
        _grid.Columns.Add(Col(L.T("Status"), nameof(SyncHistoryEntry.StatusText), nameof(SyncHistoryEntry.Status), new DataGridLength(240), status));
        _grid.Columns.Add(started);
        _grid.Columns.Add(Col(L.T("Trwało"), nameof(SyncHistoryEntry.DurationText), nameof(SyncHistoryEntry.Seconds), new DataGridLength(85), right));
        _grid.Columns.Add(Col(L.T("Pliki"), nameof(SyncHistoryEntry.FilesText), nameof(SyncHistoryEntry.Files), new DataGridLength(80), right));
        _grid.Columns.Add(Col(L.T("Rozmiar"), nameof(SyncHistoryEntry.SizeText), nameof(SyncHistoryEntry.Bytes), new DataGridLength(95), right));
        _grid.Columns.Add(LinkColumn(L.T("Podsumowanie"), L.T("Pokaż"), "summary", 110));
        _grid.Columns.Add(LinkColumn(L.T("Raport"), "Markdown", "report", 95));

        var headerTemplate = (DataTemplate)Application.Current.FindResource("SortHeaderTemplate");
        foreach (var col in _grid.Columns) col.HeaderTemplate = headerTemplate;

        _grid.AddHandler(Hyperlink.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Hyperlink { DataContext: SyncHistoryEntry entry, Tag: string what })
            {
                e.Handled = true;
                if (what == "summary") ShowSummary(entry);
                else OpenReport(entry);
            }
        }));
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && Services.Visuals.FindAncestor<DataGridRow>(src)?.Item is SyncHistoryEntry entry)
                ShowSummary(entry);
        };

        _count = Label("", secondary: true, size: 12);
        _count.VerticalAlignment = VerticalAlignment.Center;
        var folder = new Button { Content = L.T("Folder raportów"), MinWidth = 120, Margin = new Thickness(0, 0, 8, 0), ToolTip = SyncHistory.ReportsDir };
        folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(SyncHistory.ReportsDir);
            MainWindow.Reveal(SyncHistory.ReportsDir);
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 100, IsCancel = true };
        close.Click += (_, _) => Close();

        _prev = new Button { Content = "‹", MinWidth = 36, ToolTip = L.T("Poprzednia strona (nowsze)") };
        _next = new Button { Content = "›", MinWidth = 36, ToolTip = L.T("Następna strona (starsze)") };
        _pageText = Label("", secondary: true, size: 12);
        _pageText.VerticalAlignment = VerticalAlignment.Center;
        _pageText.Margin = new Thickness(10, 0, 10, 0);
        _prev.Click += (_, _) => { _page--; Apply(); };
        _next.Click += (_, _) => { _page++; Apply(); };
        var pager = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0) };
        pager.Children.Add(_prev);
        pager.Children.Add(_pageText);
        pager.Children.Add(_next);

        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16), LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(folder, Dock.Right);
        DockPanel.SetDock(pager, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(folder);
        footer.Children.Add(pager);
        footer.Children.Add(_count);

        _period = new ComboBox { ItemsSource = SyncHistoryFilter.Periods, SelectedIndex = 0, MinWidth = 170, Margin = new Thickness(0, 0, 8, 0) };
        _outcome = new ComboBox { ItemsSource = SyncHistoryFilter.Outcomes, SelectedIndex = 0, MinWidth = 170 };
        _job = new ComboBox { MinWidth = 260, MaxWidth = 380, MaxDropDownHeight = 520, Margin = new Thickness(0, 0, 8, 0), ToolTip = L.T("Tylko uruchomienia wybranego zadania albo całej grupy (układ jak w panelu Synchronizacja)") };
        SelectionChangedEventHandler filter = (_, _) =>
        {
            if (_refreshingJobs) return;
            _page = 0;
            Apply();
        };
        _period.SelectionChanged += filter;
        _outcome.SelectionChanged += filter;
        _job.SelectionChanged += filter;
        // Szukanie po nazwie zadania albo grupy: zawęża listę zadań i od razu historię (pierwsza pozycja = wszystkie pasujące).
        _search.PlaceholderText = L.T("Szukaj zadania…");
        _search.ToolTip = L.T("Nazwa zadania albo grupy");
        _search.TextChanged += (_, _) =>
        {
            RefreshJobs();
            _page = 0;
            Apply();
        };
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 8, 20, 6) };
        filters.Children.Add(_search);
        filters.Children.Add(_job);
        filters.Children.Add(_period);
        filters.Children.Add(_outcome);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(filters, Dock.Top);
        root.Children.Add(footer);
        root.Children.Add(filters);
        root.Children.Add(_grid);
        SetBody(root);

        _started = started;
        Reload();

        Action changed = () => Dispatcher.BeginInvoke(() => Reload());
        SyncHistory.Changed += changed;
        Closed += (_, _) => SyncHistory.Changed -= changed;
        // Uruchomienia z harmonogramu idą w osobnym procesie - po powrocie do okna lista się odświeża.
        Activated += async (_, _) =>
        {
            await Task.Delay(Controls.FavoritesPanel.ActivationClickMs); // nie w chwili kliknięcia, które aktywowało okno
            Reload();
        };
    }

    static Style TextStyle(HorizontalAlignment align)
    {
        var s = new Style(typeof(TextBlock));
        s.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        s.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, align));
        s.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        return s;
    }

    /// <summary>Kolumna z odnośnikiem; nieaktywny, gdy plik raportu został już usunięty (przycinanie starych raportów).</summary>
    static DataGridTemplateColumn LinkColumn(string header, string text, string tag, double width)
    {
        var xaml = $@"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <TextBlock VerticalAlignment=""Center"">
    <Hyperlink Tag=""{tag}"" IsEnabled=""{{Binding HasReport, Mode=OneTime}}"" Foreground=""{{DynamicResource E3AccentBrush}}"">{text}</Hyperlink>
  </TextBlock>
</DataTemplate>";
        return new DataGridTemplateColumn
        {
            Header = header,
            Width = new DataGridLength(width),
            CanUserSort = false,
            CellTemplate = (DataTemplate)XamlReader.Parse(xaml),
        };
    }

    /// <summary>Wczytuje historię, gdy plik się zmienił, i pokazuje bieżącą stronę.</summary>
    void Reload()
    {
        var stamp = SyncHistory.Stamp();
        if (_stamp == stamp) return;
        _stamp = stamp;
        _all = SyncHistory.Load();
        RefreshJobs();
        Apply();
    }

    /// <summary>
    /// Filtruje, wybiera stronę (od najnowszych) i podmienia wiersze w tej samej liście - zmiana ItemsSource
    /// skasowałaby sortowanie wybrane w nagłówku. Sortowanie kolumną działa w obrębie strony.
    /// </summary>
    void Apply()
    {
        var filtered = SyncHistoryFilter.Apply(_all, _period.SelectedIndex, _outcome.SelectedIndex, DateTime.Now, SelectedChoice?.Ids);
        int pages = SyncHistoryFilter.Pages(filtered.Count);
        _page = Math.Clamp(_page, 0, pages - 1);
        var rows = filtered.Skip(_page * SyncHistory.PageSize).Take(SyncHistory.PageSize).ToList();

        if (_view == null)
        {
            _entries.AddRange(rows);
            _view = new ListCollectionView(_entries);
            _grid.ItemsSource = _view;
            // Domyślnie od najnowszych (po podpięciu - DataGrid czyści sortowanie przy zmianie źródła).
            _view.SortDescriptions.Add(new SortDescription(nameof(SyncHistoryEntry.Started), ListSortDirection.Descending));
            _started.SortDirection = ListSortDirection.Descending;
        }
        else
        {
            var selected = (_grid.SelectedItem as SyncHistoryEntry)?.Report;
            _entries.Clear();
            _entries.AddRange(rows);
            _view.Refresh();
            if (selected != null) _grid.SelectedItem = _entries.FirstOrDefault(e => e.Report == selected);
        }
        _count.Text = SyncHistoryFilter.Footer(_page, filtered.Count, _all.Count);
        _pageText.Text = L.T($"Strona {_page + 1} z {pages}");
        _prev.IsEnabled = _page > 0;
        _next.IsEnabled = _page < pages - 1;
    }

    internal static void ShowSummary(SyncHistoryEntry entry)
    {
        if (entry.ReportPath is not { } path || !File.Exists(path))
        {
            MessageBox.Show(L.T("Raport tego uruchomienia został już usunięty (program trzyma najnowsze raporty)."), L.T("Historia synchronizacji"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex)
        {
            MessageBox.Show(L.T("Nie udało się odczytać raportu:\n") + ex.Message, L.T("Historia synchronizacji"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        new ReportDialog(L.T($"Raport: {entry.JobName} ({entry.StartedText})"), text, path).Show();
    }

    internal static void OpenReport(SyncHistoryEntry entry)
    {
        if (entry.ReportPath is not { } path || !File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageBox.Show(L.T("Nie udało się otworzyć raportu:\n") + ex.Message, L.T("Historia synchronizacji"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
