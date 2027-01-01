using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „Znajdź duplikaty”: jeden albo kilka folderów, grupy plików o identycznej treści (rozmiar → SHA-256 początku →
/// pełny SHA-256, Core <see cref="DuplicateFinder"/>), zaznaczanie regułą (domyślnie zostaje najstarszy - D7)
/// i przenoszenie zaznaczonych tylko do kosza. Okno na wzór analizy zajętości; każde okno to osobne szukanie.
/// </summary>
public sealed class DuplicatesWindow : Window
{
    static readonly IValueConverter Strike = new FuncValueConverter<bool, TextDecorationCollection?>(m => m ? TextDecorations.Strikethrough : null);
    static readonly IValueConverter MarkedOpacity = new FuncValueConverter<bool, double>(m => m ? 0.7 : 1.0);
    static readonly IValueConverter GroupWeight = new FuncValueConverter<bool, FontWeight>(g => g ? FontWeight.SemiBold : FontWeight.Normal);
    static readonly IValueConverter GroupMargin = new FuncValueConverter<bool, Thickness>(g => g ? new Thickness(0, 4, 0, 0) : new Thickness(18, 0, 0, 0));

    readonly ObservableCollection<string> _folders = new();
    readonly ListBox _folderList;
    readonly Button _start;
    readonly Button _removeFolder;
    readonly CheckBox _skipSmall;
    readonly CheckBox _includeHidden;
    readonly WorkState _work = new() { Margin = new Thickness(20, 0, 20, 6) };
    readonly DataGrid _grid;
    readonly ComboBox _rule;
    readonly TextBlock _summary = Steady.Line(Look.Text("", 12, muted: true));
    Button _clear = null!;
    readonly Button _delete;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer _summaryTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    List<DuplicateGroup> _groups = new();
    DuplicateFinder? _finder;
    CancellationTokenSource? _cts;
    bool _closed, _ruleBusy;
    int _lastRule;
    string? _keepFolder; // folder z reguły „Zostaw w wybranym folderze…”

    /// <summary>Otwiera okno z podanymi folderami i od razu zaczyna szukać (bez folderów - czeka na dodanie).</summary>
    public static void ShowFor(params string[] folders)
    {
        if (folders.Any(RemotePath.IsRemote))
        {
            App.Ops.Warn(L.T("Duplikaty można szukać na dyskach i udziałach sieciowych, nie na serwerach (trzeba by pobrać wszystkie pliki). Skopiuj najpierw folder z serwera na dysk i szukaj w nim."));
            return;
        }
        var missing = folders.FirstOrDefault(f => !Directory.Exists(f));
        if (missing != null)
        {
            App.Ops.Warn(L.T($"Folder nie istnieje:\n{missing}\nOdśwież listę plików (F5) i wybierz folder jeszcze raz."));
            return;
        }
        new DuplicatesWindow(folders).Show();
    }

    DuplicatesWindow(IEnumerable<string> folders)
    {
        Title = L.T("Duplikaty");
        Width = 1180;
        Height = 780;
        MinWidth = 760;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        foreach (var f in folders) AddFolder(f);

        // ---------------- góra: foldery i opcje
        _folderList = new ListBox { ItemsSource = _folders, ItemTemplate = Pieces.ShortText, Height = 78, SelectionMode = SelectionMode.Multiple };
        var add = new Button { Content = L.T("Dodaj folder…"), MinWidth = 130, Margin = new Thickness(0, 0, 0, 6), HorizontalContentAlignment = HorizontalAlignment.Center };
        add.Click += async (_, _) =>
        {
            if (await FolderPickerWindow.PickAsync(this, L.T("Folder do przeszukania"), _folders.LastOrDefault()) is { } p) AddFolder(p);
        };
        _removeFolder = new Button { Content = L.T("Usuń z listy"), MinWidth = 130, HorizontalContentAlignment = HorizontalAlignment.Center };
        _removeFolder.Click += (_, _) =>
        {
            foreach (var s in (_folderList.SelectedItems?.Cast<string>() ?? Enumerable.Empty<string>()).ToList()) _folders.Remove(s);
            UpdateButtons();
        };
        _folderList.SelectionChanged += (_, _) => EnableRemove();
        var folderButtons = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        folderButtons.Children.Add(add);
        folderButtons.Children.Add(_removeFolder);

        _skipSmall = new CheckBox { Content = L.T("Pomijaj małe pliki (poniżej 1 KB)"), IsChecked = true, Margin = new Thickness(0, 0, 0, 8) };
        // D17: niezależne od „Pokaż ukryte” listy plików; jak „Pomijaj małe pliki” - działa przy następnym szukaniu.
        _includeHidden = new CheckBox { Content = L.T("Uwzględnij pliki ukryte"), IsChecked = false, Margin = new Thickness(0, 0, 0, 8) };
        _start = Steady.Captions(new Button { Content = L.T("Szukaj"), MinWidth = 130 }, L.T("Szukaj"), L.T("Szukaj ponownie"), L.T("Zatrzymaj"));
        _start.Click += (_, _) =>
        {
            if (_finder?.Progress.Running == true) _cts?.Cancel();
            else _ = RunAsync();
        };
        var options = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        options.Children.Add(_skipSmall);
        options.Children.Add(_includeHidden);
        options.Children.Add(_start);

        var top = new DockPanel { Margin = new Thickness(20, 12, 20, 6) };
        DockPanel.SetDock(options, Dock.Right);
        DockPanel.SetDock(folderButtons, Dock.Right);
        top.Children.Add(options);
        top.Children.Add(folderButtons);
        top.Children.Add(_folderList);

        _work.Info(L.T("Dodaj foldery i kliknij „Szukaj”. Puste pliki są pomijane, dowiązania i inne systemy plików też (jak w analizie zajętości)."));

        // ---------------- lista grup
        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = false,
            CanUserResizeColumns = true,
            CanUserReorderColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Extended,
            RowHeight = 28,
            Margin = new Thickness(20, 0, 20, 0),
        };
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "",
            Width = new DataGridLength(40),
            CellTemplate = new FuncDataTemplate<DuplicateRow>((_, _) =>
            {
                var box = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Padding = new Thickness(0), Focusable = false };
                box.Bind(CheckBox.IsCheckedProperty, new Binding(nameof(DuplicateRow.IsMarked)) { Mode = BindingMode.TwoWay });
                box.Bind(IsVisibleProperty, new Binding(nameof(DuplicateRow.IsFile)) { Mode = BindingMode.OneWay });
                return box;
            }, supportsRecycling: true),
        });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = L.T("Plik"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            MinWidth = 220,
            CellTemplate = new FuncDataTemplate<DuplicateRow>((_, _) =>
            {
                var t = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(DuplicateRow.Name)) { Mode = BindingMode.OneWay });
                t.Bind(TextBlock.FontWeightProperty, new Binding(nameof(DuplicateRow.IsGroup)) { Converter = GroupWeight, Mode = BindingMode.OneWay });
                GridCells.Colored(t, nameof(DuplicateRow.IsGroup), g => g is true ? Look.AccentText : Look.TextColor);
                t.Bind(MarginProperty, new Binding(nameof(DuplicateRow.IsGroup)) { Converter = GroupMargin, Mode = BindingMode.OneWay });
                t.Bind(TextBlock.TextDecorationsProperty, new Binding(nameof(DuplicateRow.IsMarked)) { Converter = Strike, Mode = BindingMode.OneWay });
                t.Bind(OpacityProperty, new Binding(nameof(DuplicateRow.IsMarked)) { Converter = MarkedOpacity, Mode = BindingMode.OneWay });
                return t;
            }, supportsRecycling: true),
        });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Folder"), Binding = new Binding(nameof(DuplicateRow.FolderText)) { Mode = BindingMode.OneWay }, Width = new DataGridLength(1.6, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Zmodyfikowano"), Binding = new Binding(nameof(DuplicateRow.ModifiedText)) { Mode = BindingMode.OneWay }, Width = new DataGridLength(150) });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Rozmiar"), Binding = new Binding(nameof(DuplicateRow.SizeText)) { Mode = BindingMode.OneWay }, Width = new DataGridLength(100) });
        _grid.DoubleTapped += (_, e) =>
        {
            if (RowOf(e.Source) is { IsFile: true } r) MainWindow.Reveal(r.Path);
        };
        _grid.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(_grid).Properties.IsRightButtonPressed) return;
            if (RowOf(e.Source) is not { IsFile: true } r) return;
            e.Handled = true;
            if (_grid.SelectedItems == null || !_grid.SelectedItems.Contains(r)) _grid.SelectedItem = r;
            ShowMenu(r);
        }, RoutingStrategies.Tunnel);
        _grid.AddHandler(KeyDownEvent, Grid_KeyDown, RoutingStrategies.Tunnel);

        // ---------------- reguła i usuwanie
        _rule = Steady.Choice(new ComboBox
        {
            MinWidth = 260,
            Margin = new Thickness(8, 0, 0, 0),
            ItemsSource = new[] { L.T("Zostaw najstarszy, zaznacz kopie"), L.T("Zostaw najnowszy, zaznacz pozostałe"), L.T("Zostaw w wybranym folderze…") },
            SelectedIndex = 0,
        });
        _rule.SelectionChanged += (_, _) => _ = ApplyRuleAsync();
        var clear = _clear = new Button { Content = L.T("Odznacz wszystko"), Margin = new Thickness(8, 0, 0, 0) };
        clear.Click += (_, _) => DuplicateFinder.ClearMarks(_groups);
        var ruleLabel = Look.Text(L.T("Zaznacz:"), 13);
        ruleLabel.VerticalAlignment = VerticalAlignment.Center;
        var rules = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 8, 20, 0) };
        rules.Children.Add(ruleLabel);
        rules.Children.Add(_rule);
        rules.Children.Add(clear);
        var keys = Look.Text(L.T("Dwuklik pokazuje plik w panelu · spacja zaznacza i odznacza · prawy klik: więcej opcji"), 12, muted: true);
        keys.Margin = new Thickness(20, 4, 20, 0);
        var choosing = new StackPanel { Children = { rules, keys } };

        _summary.VerticalAlignment = VerticalAlignment.Center;
        Steady.SameWidthDigits(_summary);
        _delete = new Button { Content = L.T("Przenieś zaznaczone do kosza"), MinWidth = 200, Margin = new Thickness(0, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        _delete.Click += (_, _) => _ = DeleteMarkedAsync();
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        var footer = new DockPanel { Margin = new Thickness(20, 8, 20, 14) };
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_delete, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_delete);
        footer.Children.Add(_summary);

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto") };
        body.RowDefinitions[2].MinHeight = 120;
        Place(body, top, 0);
        Place(body, _work, 1);
        Place(body, _grid, 2);
        Place(body, choosing, 3);
        Place(body, footer, 4);
        Content = body;

        _timer.Tick += (_, _) => UpdateProgress();
        // Podsumowanie zaznaczenia: zbiorczo, nie przy każdym polu (reguła zmienia tysiące naraz).
        _summaryTimer.Tick += (_, _) =>
        {
            _summaryTimer.Stop();
            UpdateSummary();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _cts?.Cancel();
        };
        Opened += (_, _) =>
        {
            UpdateButtons();
            if (_folders.Count > 0) _ = RunAsync();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    static void Place(Grid grid, Control c, int row)
    {
        Grid.SetRow(c, row);
        grid.Children.Add(c);
    }

    void AddFolder(string path)
    {
        if (RemotePath.IsRemote(path) || !Directory.Exists(path)) return;
        var full = PathUtil.Normalize(path);
        if (_folders.Any(f => PathUtil.SamePath(f, full))) return;
        _folders.Add(full);
        if (_delete != null) UpdateButtons(); // w konstruktorze przycisków jeszcze nie ma
    }

    void EnableRemove() => Pieces.Enable(_removeFolder, _folderList.SelectedItems?.Count > 0, L.T("Zaznacz najpierw folder na liście."));

    void UpdateButtons()
    {
        bool running = _finder?.Progress.Running == true;
        _start.Content = running ? L.T("Zatrzymaj") : _groups.Count > 0 || _finder != null ? L.T("Szukaj ponownie") : L.T("Szukaj");
        Pieces.Enable(_start, running || _folders.Count > 0, L.T("Dodaj najpierw folder do przeszukania."));
        var wait = L.T("Zmiana zadziała przy następnym szukaniu. Poczekaj, aż to się skończy, albo je zatrzymaj.");
        Pieces.Enable(_skipSmall, !running, wait);
        Pieces.Enable(_includeHidden, !running, wait);
        var none = running ? L.T("Poczekaj, aż szukanie się skończy.") : L.T("Nie ma jeszcze znalezionych duplikatów.");
        Pieces.Enable(_rule, !running && _groups.Count > 0, none);
        bool marked = _groups.Any(g => g.MarkedCount > 0);
        Pieces.Enable(_clear, !running && marked, _groups.Count > 0 && !running ? L.T("Nic nie jest zaznaczone.") : none);
        Pieces.Enable(_delete, !running && marked, _groups.Count > 0 && !running ? L.T("Zaznacz najpierw pliki do usunięcia.") : none);
        EnableRemove();
    }

    // =====================================================================
    // Szukanie
    // =====================================================================

    async Task RunAsync()
    {
        if (_folders.Count == 0 || _finder?.Progress.Running == true) return;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        SetGroups(new List<DuplicateGroup>());
        _finder = new DuplicateFinder(_folders.ToList(), new DuplicateOptions
        {
            SkipSmall = _skipSmall.IsChecked == true,
            SkipHidden = _includeHidden.IsChecked != true,
        });
        Title = L.T($"Duplikaty: {string.Join(", ", _folders.Select(PathUtil.DisplayName))}");
        var task = _finder.RunAsync(_cts.Token);
        _timer.Start();
        UpdateProgress();
        UpdateButtons();
        List<DuplicateGroup> groups;
        string? error = null;
        try
        {
            groups = await task;
        }
        catch (Exception ex)
        {
            groups = new();
            error = ex.Message;
        }
        if (_closed) return;
        _timer.Stop();
        SetGroups(groups);
        await ApplyRuleAsync(ask: false);
        if (error == null) UpdateProgress();
        else SearchFailed(error);
        UpdateButtons();
    }

    void SearchFailed(string why) => _work.Error(L.T($"Szukanie się nie udało: {SystemMessages.Explain(why)}"), (L.T("Spróbuj ponownie"), () => _ = RunAsync()));

    void UpdateProgress()
    {
        if (_finder == null) return;
        var p = _finder.Progress;
        if (p.Running)
        {
            var stage = p.Stage switch
            {
                DuplicateStage.Listing => L.T($"Szukam plików… {p.Files:N0} · {p.Elapsed:m\\:ss}"),
                DuplicateStage.Prefix => L.T($"Porównuję początki plików o tym samym rozmiarze… {p.Hashed:N0} z {p.Candidates:N0} · {p.Elapsed:m\\:ss}"),
                _ => L.T($"Liczę SHA-256 całych plików… {Fmt.Size(p.BytesHashed)} z {Fmt.Size(p.BytesToHash)} · {p.Elapsed:m\\:ss}"),
            };
            _work.Progress(stage, p.CurrentPath, p.Fraction);
            return;
        }
        long wasted = _groups.Sum(g => g.Wasted);
        string errors = p.Errors > 0 ? L.T($" · nie dało się przeczytać {p.Errors:N0} (np. brak uprawnień), są pominięte") : "";
        var again = (L.T("Szukaj ponownie"), (Action)(() => _ = RunAsync()));
        if (p.Cancelled) _work.Warn(L.T("Zatrzymano - wyniki są niepełne."), again);
        else
        {
            var text = _groups.Count == 0
                ? L.T($"Brak duplikatów wśród {p.Files:N0} {L.Pl(p.Files, "pliku", "plików", "plików")} ({p.Elapsed.TotalSeconds:0.0} s){errors}")
                : L.T($"{_groups.Count:N0} {L.Pl(_groups.Count, "grupa", "grupy", "grup")} duplikatów, do odzyskania {Fmt.Size(wasted)} · przejrzano {p.Files:N0} {L.Pl(p.Files, "plik", "pliki", "plików")} w {p.Elapsed.TotalSeconds:0.0} s{errors}");
            if (p.Errors > 0) _work.Warn(text, again);
            else _work.Ok(text);
        }
    }

    void SetGroups(List<DuplicateGroup> groups)
    {
        foreach (var g in _groups) g.PropertyChanged -= Group_PropertyChanged;
        _groups = groups;
        foreach (var g in _groups) g.PropertyChanged += Group_PropertyChanged;
        _grid.ItemsSource = _groups.SelectMany(DuplicateRow.For).ToList();
        UpdateSummary();
    }

    void Group_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_summaryTimer.IsEnabled) _summaryTimer.Start();
    }

    void UpdateSummary()
    {
        var marked = _groups.SelectMany(g => g.Files).Where(f => f.IsMarked).ToList();
        _summary.Text = marked.Count == 0
            ? (_groups.Count > 0 ? L.T("Nic nie jest zaznaczone do usunięcia.") : "")
            : L.T($"Zaznaczone do usunięcia: {marked.Count:N0} {L.Pl(marked.Count, "plik", "pliki", "plików")}, {Fmt.Size(marked.Sum(f => f.Size))}");
        UpdateButtons();
    }

    // =====================================================================
    // Zaznaczanie
    // =====================================================================

    async Task ApplyRuleAsync(bool ask = true)
    {
        if (_ruleBusy || _groups.Count == 0)
        {
            if (!_ruleBusy) _lastRule = _rule.SelectedIndex;
            return;
        }
        switch (_rule.SelectedIndex)
        {
            case 1:
                DuplicateFinder.Mark(_groups, DuplicateKeep.Newest);
                break;
            case 2:
                if (!ask)
                {
                    // Po ponownym szukaniu bez pytania: ten sam folder. Bez niego najstarszy - i lista reguł ma to mówić,
                    // inaczej „Usuń” zabierał kopie z folderu, który według okna miał zostać.
                    if (_keepFolder != null) DuplicateFinder.Mark(_groups, DuplicateKeep.InFolder, _keepFolder);
                    else
                    {
                        _ruleBusy = true;
                        _rule.SelectedIndex = 0;
                        _ruleBusy = false;
                        DuplicateFinder.Mark(_groups, DuplicateKeep.Oldest);
                    }
                    break;
                }
                _ruleBusy = true;
                var folder = await FolderPickerWindow.PickAsync(this, L.T("Zostaw kopie leżące w folderze"), _folders.FirstOrDefault());
                if (folder == null)
                {
                    // Anulowano: wróć do poprzedniej reguły bez zmiany zaznaczeń.
                    _rule.SelectedIndex = _lastRule;
                    _ruleBusy = false;
                    return;
                }
                _ruleBusy = false;
                _keepFolder = folder;
                int touched = DuplicateFinder.Mark(_groups, DuplicateKeep.InFolder, folder);
                var said = L.T($"Zaznaczono kopie poza folderem {PathUtil.DisplayName(folder)} w {touched:N0} {L.Pl(touched, "grupie", "grupach", "grupach")}; grupy bez kopii w nim zostały bez zaznaczeń");
                _work.Info(said);
                App.Ops.Status(said);
                break;
            default:
                DuplicateFinder.Mark(_groups, DuplicateKeep.Oldest);
                break;
        }
        _lastRule = _rule.SelectedIndex;
    }

    static DuplicateRow? RowOf(object? source) =>
        (source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext as DuplicateRow;

    List<DuplicateRow> SelectedFiles() => (_grid.SelectedItems?.OfType<DuplicateRow>() ?? Enumerable.Empty<DuplicateRow>()).Where(r => r.IsFile).ToList();

    void Grid_KeyDown(object? sender, KeyEventArgs e)
    {
        var sel = SelectedFiles();
        switch (e.Key)
        {
            case Key.Space when sel.Count > 0:
                bool mark = !sel.All(r => r.IsMarked);
                foreach (var r in sel) r.IsMarked = mark;
                break;
            case Key.Enter when sel.Count == 1:
                MainWindow.Reveal(sel[0].Path);
                break;
            case Key.Delete when _delete.IsEnabled:
                _ = DeleteMarkedAsync();
                break;
            case Key.C when e.KeyModifiers.HasFlag(KeyModifiers.Control) && sel.Count > 0:
                _ = CopyText(string.Join("\n", sel.Select(r => r.Path)));
                break;
            case Key.Apps when sel.Count > 0:
                ShowMenu(sel[0]);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void ShowMenu(DuplicateRow row)
    {
        var cm = new ContextMenu();
        void Add(string header, Action action, string? gesture = null)
        {
            var mi = new MenuItem { Header = header };
            if (gesture != null)
            {
                try { mi.InputGesture = KeyGesture.Parse(gesture); } catch { }
            }
            mi.Click += (_, _) => action();
            cm.Items.Add(mi);
        }
        var path = row.Path;
        var file = row.File!;
        Add(L.T("Pokaż w panelu"), () => MainWindow.Reveal(path), "Enter");
        Add(L.T("Otwórz"), () => OpenPath(path));
        Add(L.T("Otwórz folder pliku"), () => OpenPath(file.Folder));
        Add(L.T("Kopiuj ścieżkę"), () => _ = CopyText(path), "Ctrl+C");
        cm.Items.Add(new Separator());
        Add(file.IsMarked ? L.T("Odznacz") : L.T("Zaznacz do usunięcia"), () => file.IsMarked = !file.IsMarked, "Space");
        Add(L.T("Zostaw tylko ten, zaznacz pozostałe w grupie"), () =>
        {
            foreach (var f in file.Group.Files) f.IsMarked = !ReferenceEquals(f, file);
        });
        Add(L.T("Odznacz całą grupę"), () =>
        {
            foreach (var f in file.Group.Files) f.IsMarked = false;
        });
        cm.Open(_grid);
    }

    // =====================================================================
    // Usuwanie (tylko do kosza)
    // =====================================================================

    async Task DeleteMarkedAsync()
    {
        var plan = DuplicateFinder.PlanDelete(_groups);
        var files = plan.Files;
        var notes = new List<string>();
        if (plan.GroupsAllMarked > 0)
            notes.Add(L.T($"Pominięte grupy, w których zaznaczono wszystkie kopie: {plan.GroupsAllMarked:N0} (zawsze zostaje co najmniej jedna kopia)."));
        if (plan.GroupsKeptMissing > 0)
            notes.Add(L.T($"Pominięte grupy, w których pliki zniknęły albo zmieniły się po wyszukaniu: {plan.GroupsKeptMissing:N0}."));
        string extra = notes.Count > 0 ? "\n\n" + string.Join("\n", notes) : "";
        if (files.Count == 0)
        {
            await Dialogs.Info(this, L.T("Duplikaty"), L.T("Nie ma nic do przeniesienia do kosza.") + extra);
            return;
        }
        long bytes = files.Sum(f => f.Size);
        if (!await Dialogs.Confirm(this, L.T("Duplikaty"),
                L.T($"Przenieść do kosza {files.Count:N0} {L.Pl(files.Count, "plik", "pliki", "plików")} ({Fmt.Size(bytes)})?") + extra,
                L.T("Przenieś do kosza"), L.T("Anuluj")))
            return;

        // Pytanie mogło stać długo, a zostawiana kopia w tym czasie zniknąć albo się zmienić: plan jeszcze raz,
        // z niego tylko to, na co użytkownik się zgodził.
        var still = DuplicateFinder.PlanDelete(_groups).Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var paths = files.Select(f => f.Path).Where(still.Contains).ToList();
        if (paths.Count == 0)
        {
            await Dialogs.Info(this, L.T("Duplikaty"), L.T("Nie ma nic do przeniesienia do kosza."));
            return;
        }
        Pieces.Enable(_delete, false, L.T("Pliki są właśnie przenoszone do kosza."));
        try
        {
            // Tylko kosz (D7): pliki, których nie da się przenieść do kosza, zostają (bez pytania o trwałe usunięcie).
            await App.Ops.DeleteAsync(paths, permanent: false, trashOnly: true);
        }
        finally
        {
            if (!_closed)
            {
                var removed = paths.Where(p => !File.Exists(p)).ToList();
                SetGroups(DuplicateFinder.Forget(_groups, removed));
                UpdateProgress();
                if (paths.FirstOrDefault(File.Exists) is { } left) TrashFailed(paths.Count - removed.Count, left);
                if (removed.Count > 0) App.Ops.Status(L.T($"Przeniesiono do kosza {removed.Count:N0} {L.Pl(removed.Count, "duplikat", "duplikaty", "duplikatów")} (Ctrl+Z w oknie głównym cofa)"));
            }
        }
    }

    void TrashFailed(int count, string first) => _work.Warn(
        L.T($"Nie trafiło do kosza i zostało na miejscu: {count:N0} (np. dysk bez kosza albo brak uprawnień). Usuń je w panelu plików."),
        (L.T("Pokaż w panelu"), () => MainWindow.Reveal(first)));

    // =====================================================================
    // Drobne
    // =====================================================================

    static void OpenPath(string path)
    {
        _ = OpenWith.OpenAsync(path);
    }

    async Task CopyText(string text)
    {
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clip == null) return;
        await clip.SetTextAsync(text);
        App.Ops.Status(L.T("Skopiowano ścieżkę"));
    }
}
