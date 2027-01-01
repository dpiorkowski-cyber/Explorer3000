using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Historia synchronizacji: wszystkie uruchomienia wszystkich zadań (z panelu i z harmonogramu) jako lista
/// z sortowaniem. Każdy wiersz ma odnośnik do okna z podsumowaniem i do pełnego raportu w Markdownie.
/// Jedno okno na program, nie blokuje pracy.
/// </summary>
public sealed class SyncHistoryWindow : Window
{
    static readonly IBrush OkBrush = Look.Ok;
    static IBrush StatusBrush(string? s) => s == "OK" ? OkBrush : s == SyncReport.Held ? Look.Held : Look.Alert;
    static SyncHistoryWindow? _open;

    readonly DataGrid _grid;
    readonly GridSort _sort;
    /// <summary>Na środku pustej listy: dlaczego jest pusta i co dalej.</summary>
    readonly ListMessage _empty = new();
    readonly TextBlock _count = Look.Text("", 12, muted: true);
    readonly ComboBox _period, _outcome, _job;
    readonly Button _prev, _next;
    readonly TextBlock _pageText = Look.Text("", 12, muted: true);
    /// <summary>Wiersze bieżącej strony (źródło widoku z sortowaniem).</summary>
    readonly List<SyncHistoryEntry> _entries = new();
    List<SyncHistoryEntry> _all = new();
    (DateTime, long)? _stamp;
    int _page;
    DataGridCollectionView? _view;

    /// <summary>
    /// Pokazuje okno historii (drugie kliknięcie tylko je wysuwa na wierzch). <paramref name="jobId"/> ustawia filtr
    /// na jedno zadanie (z okna zadania i z menu zadania w panelu); null zostawia wybrany filtr.
    /// </summary>
    public static void ShowSingle(string? jobId = null)
    {
        if (_open == null)
        {
            _open = new SyncHistoryWindow();
            _open.Closed += (_, _) => _open = null;
            _open.Show();
        }
        else if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
        if (jobId != null) _open.SelectJob(jobId);
        _open.Activate();
    }

    /// <summary>Pozycje filtru zadań (jak panel Synchronizacja: grupy i wcięte zadania; pozycja 0 = wszystkie / pasujące).</summary>
    List<SyncJobChoice> _choices = new();
    bool _refreshingJobs;
    readonly TextBox _search = new() { Width = 200, Margin = new Thickness(0, 0, 8, 0), PlaceholderText = L.T("Szukaj zadania…") };

    SyncJobChoice? SelectedChoice => _job.SelectedIndex >= 0 && _job.SelectedIndex < _choices.Count ? _choices[_job.SelectedIndex] : null;

    void SelectJob(string jobId)
    {
        if (!string.IsNullOrEmpty(_search.Text)) _search.Text = ""; // zadanie z okna zadania mogło odpaść przez szukanie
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
        _job.ItemsSource = choices.Select(c => new ComboBoxItem
        {
            Content = c.Display,
            ContentTemplate = Pieces.ShortText,
            FontWeight = c.IsGroup || c.Ids == null ? FontWeight.SemiBold : FontWeight.Normal,
        }).ToList();
        int i = keep == null ? -1 : choices.FindIndex(c => c.Same(keep));
        _job.SelectedIndex = Math.Max(0, i);
        _refreshingJobs = false;
    }

    SyncHistoryWindow()
    {
        Title = L.T("Historia synchronizacji");
        Width = 1200;
        Height = 600;
        MinWidth = 1100; // węższe ucinało filtry i nazwy zadań
        MinHeight = 300;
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
            RowHeight = 28,
            Margin = new Thickness(20, 12, 20, 0),
        };
        _sort = new GridSort(_grid, () => _view);

        DataGridColumn Col(string header, string binding, string sort, DataGridLength width, bool right = false, bool desc = false)
        {
            DataGridColumn col = right
                ? new DataGridTemplateColumn
                {
                    CellTemplate = new FuncDataTemplate<SyncHistoryEntry>((_, _) =>
                    {
                        var t = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 14, 0) };
                        t.Bind(TextBlock.TextProperty, new Binding(binding));
                        return t;
                    }, supportsRecycling: true),
                }
                : new DataGridTextColumn { Binding = new Binding(binding) };
            col.Width = width;
            _sort.Add(col, header, sort, desc);
            _grid.Columns.Add(col);
            return col;
        }

        Col(L.T("Zadanie"), nameof(SyncHistoryEntry.JobName), nameof(SyncHistoryEntry.JobName), new DataGridLength(1, DataGridLengthUnitType.Star));
        var status = new DataGridTemplateColumn
        {
            Width = new DataGridLength(250),
            CellTemplate = new FuncDataTemplate<SyncHistoryEntry>((_, _) =>
            {
                var t = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(SyncHistoryEntry.StatusText)));
                GridCells.Colored(t, nameof(SyncHistoryEntry.Status), s => StatusBrush(s as string));
                return t;
            }, supportsRecycling: true),
        };
        _sort.Add(status, L.T("Status"), nameof(SyncHistoryEntry.Status));
        _grid.Columns.Add(status);
        var started = Col(L.T("Czas wykonania"), nameof(SyncHistoryEntry.StartedText), nameof(SyncHistoryEntry.Started), new DataGridLength(180), desc: true);
        Col(L.T("Trwało"), nameof(SyncHistoryEntry.DurationText), nameof(SyncHistoryEntry.Seconds), new DataGridLength(95), right: true, desc: true);
        Col(L.T("Pliki"), nameof(SyncHistoryEntry.FilesText), nameof(SyncHistoryEntry.Files), new DataGridLength(100), right: true, desc: true);
        Col(L.T("Rozmiar"), nameof(SyncHistoryEntry.SizeText), nameof(SyncHistoryEntry.Bytes), new DataGridLength(100), right: true, desc: true);
        _grid.Columns.Add(LinkColumn(L.T("Podsumowanie"), L.T("Pokaż"), e => ShowSummary(e, this), 115, L.T("Co zrobiło to uruchomienie, w oknie programu")));
        _grid.Columns.Add(LinkColumn(L.T("Raport"), L.T("Otwórz"), OpenReport, 75, L.T("Pełny raport z dziennikiem jako plik tekstowy (Markdown)")));

        _grid.DoubleTapped += (_, _) =>
        {
            if (_grid.SelectedItem is SyncHistoryEntry e) ShowSummary(e, this);
        };

        var folder = new Button { Content = L.T("Folder raportów"), Margin = new Thickness(0, 0, 8, 0) };
        ToolTip.SetTip(folder, SyncHistory.ReportsDir);
        folder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(SyncHistory.ReportsDir);
                MainWindow.Reveal(SyncHistory.ReportsDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ = Dialogs.Info(this, L.T("Folder raportów"), L.T($"Nie udało się otworzyć folderu raportów. {SystemMessages.Explain(ex)}\n\nSprawdź, czy dysk z danymi programu ma wolne miejsce i czy możesz w nim zapisywać."));
            }
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        close.Click += (_, _) => Close();
        _prev = new Button { Content = "‹", MinWidth = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
        _next = new Button { Content = "›", MinWidth = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(_prev, L.T("Poprzednia strona (nowsze)"));
        ToolTip.SetTip(_next, L.T("Następna strona (starsze)"));
        _pageText.VerticalAlignment = VerticalAlignment.Center;
        _pageText.Margin = new Thickness(10, 0);
        _prev.Click += (_, _) => { _page--; Apply(); };
        _next.Click += (_, _) => { _page++; Apply(); };
        var pager = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0) };
        pager.Children.Add(_prev);
        pager.Children.Add(_pageText);
        pager.Children.Add(_next);

        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(folder, Dock.Right);
        DockPanel.SetDock(pager, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(folder);
        footer.Children.Add(pager);
        _count.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(Steady.Line(_count));
        Steady.Room(_pageText, L.T($"Strona {LastPage} z {LastPage}"));

        _period = Steady.Choice(new ComboBox { ItemsSource = SyncHistoryFilter.Periods, SelectedIndex = 0, MinWidth = 170, Margin = new Thickness(0, 0, 8, 0) });
        _outcome = Steady.Choice(new ComboBox { ItemsSource = SyncHistoryFilter.Outcomes, SelectedIndex = 0, MinWidth = 170 });
        _job = new ComboBox { Width = 320, MaxDropDownHeight = 520, Margin = new Thickness(0, 0, 8, 0), ItemTemplate = Pieces.ShortText };
        ToolTip.SetTip(_job, L.T("Tylko uruchomienia wybranego zadania albo całej grupy (układ jak w panelu Synchronizacja)"));
        // Szukanie po nazwie zadania albo grupy: zawęża listę zadań i od razu historię (pierwsza pozycja = wszystkie pasujące).
        ToolTip.SetTip(_search, L.T("Nazwa zadania albo grupy"));
        _search.TextChanged += (_, _) =>
        {
            RefreshJobs();
            _page = 0;
            Apply();
        };
        _period.SelectionChanged += (_, _) => { _page = 0; Apply(); };
        _outcome.SelectionChanged += (_, _) => { _page = 0; Apply(); };
        _job.SelectionChanged += (_, _) =>
        {
            if (_refreshingJobs) return;
            _page = 0;
            Apply();
        };
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 12, 20, 0) };
        filters.Children.Add(_search);
        filters.Children.Add(_job);
        filters.Children.Add(_period);
        filters.Children.Add(_outcome);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(filters, Dock.Top);
        root.Children.Add(footer);
        root.Children.Add(filters);
        root.Children.Add(new Panel { Children = { _grid, _empty } });
        Content = root;

        Reload();
        _sort.Set(started, descending: true); // domyślnie od najnowszych

        Action changed = () => Avalonia.Threading.Dispatcher.UIThread.Post(Reload);
        SyncHistory.Changed += changed;
        Closed += (_, _) => SyncHistory.Changed -= changed;
        // Uruchomienia z harmonogramu idą w osobnym procesie - po powrocie do okna lista się odświeża.
        Activated += async (_, _) =>
        {
            await Task.Delay(FavoritesPanel.ActivationClickMs); // nie w chwili kliknięcia, które aktywowało okno
            Reload();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    static int LastPage => SyncHistory.MaxEntries / SyncHistory.PageSize;

    /// <summary>Kolumna z odnośnikiem; nieaktywny, gdy plik raportu został już usunięty (przycinanie starych raportów).</summary>
    static DataGridTemplateColumn LinkColumn(string header, string text, Action<SyncHistoryEntry> click, double width, string tip) => new()
    {
        Header = header,
        Width = new DataGridLength(width),
        CanUserSort = false,
        CellTemplate = new FuncDataTemplate<SyncHistoryEntry>((_, _) =>
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(6, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
            };
            GridCells.Colored(b, Look.AccentText);
            ToolTip.SetTip(b, tip);
            // Wiersze są używane ponownie: stan i powód idą za wierszem, który pokazują.
            b.DataContextChanged += (_, _) =>
            {
                if (b.DataContext is SyncHistoryEntry e) Pieces.Enable(b, e.HasReport, L.T("Raport tego uruchomienia jest już usunięty: program trzyma tylko najnowsze."));
            };
            b.Click += (_, _) =>
            {
                if (b.DataContext is SyncHistoryEntry e) click(e);
            };
            return b;
        }, supportsRecycling: true),
    };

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
    /// Filtruje, wybiera stronę (od najnowszych) i podmienia wiersze w tej samej liście, żeby zostało wybrane
    /// sortowanie. Sortowanie kolumną działa w obrębie strony.
    /// </summary>
    void Apply()
    {
        var filtered = SyncHistoryFilter.Apply(_all, _period.SelectedIndex, _outcome.SelectedIndex, DateTime.Now, SelectedChoice?.Ids);
        int pages = SyncHistoryFilter.Pages(filtered.Count);
        _page = Math.Clamp(_page, 0, pages - 1);
        var rows = filtered.Skip(_page * SyncHistory.PageSize).Take(SyncHistory.PageSize).ToList();

        var selected = (_grid.SelectedItem as SyncHistoryEntry)?.Report;
        _entries.Clear();
        _entries.AddRange(rows);
        if (_view == null)
        {
            _view = new DataGridCollectionView(_entries);
            _grid.ItemsSource = _view;
        }
        else _view.Refresh();
        if (selected != null) _grid.SelectedItem = _entries.FirstOrDefault(e => e.Report == selected);
        _count.Text = filtered.Count == 0 ? "" : SyncHistoryFilter.Footer(_page, filtered.Count, _all.Count);
        _pageText.Text = L.T($"Strona {_page + 1} z {pages}");
        Pieces.Enable(_prev, _page > 0, L.T("To najnowsze uruchomienia."));
        Pieces.Enable(_next, _page < pages - 1, L.T("Starszych uruchomień nie ma."));
        ShowEmpty(filtered.Count);
    }

    void ShowEmpty(int filtered)
    {
        if (filtered > 0)
        {
            _empty.Hide();
            return;
        }
        if (_all.Count == 0)
            _empty.Show(L.T("Nie było jeszcze żadnej synchronizacji"), L.T("Uruchom zadanie z panelu „Synchronizacja” albo ustaw mu harmonogram, a tutaj pojawi się wynik."),
                Look.Button(L.T("Jak działa synchronizacja"), () => new HelpWindow(L.T("Synchronizacja folderów")).Show(this)));
        else
            _empty.Show(L.T("Nic nie pasuje do filtrów"), L.T($"Uruchomień w historii: {_all.Count:N0}. Zmień filtry u góry albo pokaż wszystkie."),
                Look.Button(L.T("Pokaż wszystkie"), ShowAll));
    }

    void ShowAll()
    {
        _search.Text = "";
        _job.SelectedIndex = 0;
        _period.SelectedIndex = 0;
        _outcome.SelectedIndex = 0;
    }

    /// <param name="owner">Nad nim komunikat, gdy raportu nie da się odczytać.</param>
    internal static void ShowSummary(SyncHistoryEntry entry, Window? owner = null)
    {
        if (entry.ReportPath is not { } path || !File.Exists(path))
        {
            if (owner != null) _ = Dialogs.Info(owner, L.T("Raport"), L.T("Raport tego uruchomienia jest już usunięty: program trzyma tylko najnowsze."));
            return;
        }
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (owner != null) _ = Dialogs.Info(owner, L.T("Raport"), L.T($"Nie udało się odczytać raportu. {SystemMessages.Explain(ex)}\n\nSpróbuj otworzyć go jeszcze raz albo zajrzyj do folderu raportów."));
            return;
        }
        new ReportWindow(L.T($"Raport: {entry.JobName} ({entry.StartedText})"), text, path).Show();
    }

    internal static void OpenReport(SyncHistoryEntry entry)
    {
        if (entry.ReportPath is { } path && File.Exists(path)) _ = OpenWith.OpenAsync(path);
    }
}
