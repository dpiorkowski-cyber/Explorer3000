using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Porządki w starym folderze albo na obrazie dysku: co masz już gdzie indziej, co jest śmieciem po systemie, a o czym
/// trzeba zdecydować. Najpierw decyzje, które można robić na raty, potem jeden plan do wykonania.
/// </summary>
public sealed partial class TidyWindow : Window
{
    static readonly List<TidyWindow> Open = new();
    static string HomeFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    string _source;
    readonly List<string> _places = new();
    readonly List<string> _lists = new();
    /// <summary>Podpowiedziane listy usunięte z ekranu: nie wracają przy zmianie folderu.</summary>
    readonly HashSet<string> _rejectedLists = new(PathUtil.Comparer);

    readonly TextBlock _heading = Steady.Line(Look.Text("", 17, bold: true));
    readonly Button _change = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly Button _quarantine = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly Slot _changeSlot, _quarantineSlot;
    readonly Control _setup, _working, _result;
    readonly Variants _pages;
    readonly TextBox _sourceBox = new() { IsReadOnly = true };
    readonly ListBox _placeRows = Pieces.Rows(120), _listRows = Pieces.Rows(80);
    readonly TextBlock _noPlaces = Pieces.Empty(L.T("Nie ma jeszcze żadnego. Dodaj folder przyciskiem pod spodem.")),
        _noLists = Pieces.Empty(L.T("Żadnej listy. Bez nich program sam policzy sumy."));
    Variants _placeArea = null!, _listArea = null!;
    readonly Button _scan = new() { MinWidth = 140, HorizontalContentAlignment = HorizontalAlignment.Center };
    readonly Notice _setupNote = new(2);
    readonly TextBlock _stage = Steady.Line(Look.Text("", 15, bold: true));
    readonly TextBlock _counts = Steady.Line(Look.Text("", 13)), _current = Steady.Line(Look.Text("", 12, muted: true));
    readonly ProgressBar _bar = new() { Height = 4, MinHeight = 4, Margin = new Thickness(0, 12) };
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly QuickLook _quickLook = new();
    CancellationTokenSource? _cts;
    TidyScan? _scanning;
    IReadOnlyList<TidyBatch> _batches = [];
    bool _closed;

    /// <summary>Otwiera Porządki dla folderu; drugie okno tego samego folderu miałoby osobny plan, więc wraca to otwarte.</summary>
    public static void ShowFor(string path)
    {
        path = PathUtil.Normalize(path);
        if (!Directory.Exists(path))
        {
            App.Ops.Warn(L.T($"Folder nie istnieje:\n{path}\nOdśwież listę plików (F5) i wybierz folder jeszcze raz."));
            return;
        }
        if (Open.FirstOrDefault(w => PathUtil.SamePath(w._source, path)) is { } open)
        {
            open.Activate();
            return;
        }
        new TidyWindow(path).Show();
    }

    TidyWindow(string source)
    {
        _source = source;
        Title = L.T("Porządki");
        Width = 1300;
        Height = 800;
        MinWidth = 940;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        Steady.Captions(_quarantine, L.T($"Kwarantanna: {Fmt.Size(999_900_000_000)}"), L.T($"Kwarantanna: {Fmt.Size(1_023_900_000)}"));
        _changeSlot = new Slot(_change);
        _quarantineSlot = new Slot(_quarantine);
        _change.Content = L.T("Zmień miejsca…");
        _change.Click += (_, _) => ShowOnly(_setup!);
        _quarantine.Click += (_, _) => ShowQuarantine();
        var top = new DockPanel { Margin = new Thickness(20, 14, 20, 10) };
        DockPanel.SetDock(_changeSlot, Dock.Right);
        DockPanel.SetDock(_quarantineSlot, Dock.Right);
        top.Children.Add(_changeSlot);
        top.Children.Add(_quarantineSlot);
        top.Children.Add(_heading);

        _setup = BuildSetup();
        _working = BuildWorking();
        _result = BuildResult();
        var pages = _pages = new Variants(_setup, _working, _result);
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        body.Children.Add(pages);
        var all = new Panel();
        all.Children.Add(body);
        all.Children.Add(_quickLook);
        Content = all;

        _tick.Tick += (_, _) => ShowProgress();
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        Open.Add(this);
        Closed += (_, _) =>
        {
            _closed = true;
            Open.Remove(this);
            _tick.Stop();
            _cts?.Cancel();
            _asking?.Cancel();
            _placing?.Cancel();
            SaveNow();
        };
        SetSource(source);
        ShowOnly(_setup);
    }

    void ShowOnly(Control page)
    {
        _pages.Show(page);
        _changeSlot.Shown = page == _result;
        if (page == _setup) Dispatcher.UIThread.Post(() => _scan.Focus(), DispatcherPriority.Input);
    }

    void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_quickLook.IsOpen)
        {
            DecisionKey(e); // zdjęcie po zdjęciu: decyzja w podglądzie pokazuje od razu następne
            return;
        }
        if (e.Key != Key.Escape || _pages.Current != _working) return;
        _cts?.Cancel();
        e.Handled = true;
    }

    // =====================================================================
    // Co i z czym
    // =====================================================================

    Control BuildSetup()
    {
        var rows = new StackPanel { Margin = new Thickness(20, 4, 20, 20), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left, Spacing = 6 };
        rows.Children.Add(Look.Text(L.T("Program przejrzy folder i napisze raport: co masz już gdzie indziej, co jest śmieciem po systemie, a o czym warto zdecydować. Nic nie zmienia się samo: wykonasz dopiero gotowy plan, a usuwane pliki trafią najpierw do kwarantanny.")));

        rows.Children.Add(Caption(L.T("Porządkowany folder")));
        var pick = new Button { Content = L.T("Zmień…"), Margin = new Thickness(8, 0, 0, 0) };
        pick.Click += (_, _) => _ = PickSourceAsync();
        var source = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        source.Children.Add(pick);
        source.Children.Add(_sourceBox);
        rows.Children.Add(source);

        rows.Children.Add(Caption(L.T("Porównaj z")));
        rows.Children.Add(Look.Text(L.T("Miejsca, w których masz pliki uporządkowane, np. folder domowy albo dysk z archiwum. Bez nich program znajdzie tylko powtórki w samym folderze."), 13, muted: true));
        _placeArea = new Variants(_placeRows, _noPlaces);
        rows.Children.Add(_placeArea);
        var addPlace = new Button { Content = L.T("Dodaj folder…") };
        addPlace.Click += async (_, _) =>
        {
            if (await FolderPickerWindow.PickAsync(this, L.T("Folder do porównania"), _places.LastOrDefault() ?? HomeFolder) is not { } p) return;
            p = PathUtil.Normalize(p);
            if (PathUtil.IsSameOrInside(p, _source))
            {
                _setupNote.Info(L.T("Ten folder jest częścią porządkowanego, więc jest już porównywany. Możesz dodać inny."));
                return;
            }
            if (!_places.Any(x => PathUtil.SamePath(x, p))) _places.Add(p);
            FillRows();
        };
        rows.Children.Add(addPlace);

        rows.Children.Add(Caption(L.T("Gotowe listy sum SHA-256")));
        rows.Children.Add(Look.Text(L.T("Niekonieczne. Plików z listy nie trzeba czytać od nowa, a przy dużym obrazie dysku to oszczędza godziny."), 13, muted: true));
        _listArea = new Variants(_listRows, _noLists);
        rows.Children.Add(_listArea);
        var addList = new Button { Content = L.T("Dodaj listę…") };
        addList.Click += async (_, _) =>
        {
            foreach (var f in await StorageProvider.OpenAsync(new FilePickerOpenOptions { Title = L.T("Lista sum SHA-256"), AllowMultiple = true }))
                if (f.TryGetLocalPath() is { } p && !_lists.Any(x => PathUtil.SamePath(x, p))) _lists.Add(p);
            FillRows();
        };
        rows.Children.Add(addList);

        _scan.Content = L.T("Przejrzyj"); // układ: raz, przy budowaniu okna
        _scan.Classes.Add("accent");
        _scan.Click += (_, _) => _ = ScanAsync();
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        return Page(new ScrollViewer { Content = rows }, _setupNote, _scan, close);
    }

    /// <summary>Strona z przyciskami w prawym dolnym rogu, poza przewijaną treścią, jak w innych oknach.</summary>
    static DockPanel Page(Control content, Control? note, params Button[] actions)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 0, 0) };
        foreach (var b in actions) buttons.Children.Add(b);
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 16) };
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(note ?? new Control());
        var page = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        page.Children.Add(footer);
        page.Children.Add(content);
        return page;
    }

    async Task PickSourceAsync()
    {
        if (await FolderPickerWindow.PickAsync(this, L.T("Porządkowany folder"), _source) is { } p) SetSource(PathUtil.Normalize(p));
    }

    static TextBlock Caption(string text)
    {
        var t = Look.Text(text, 14, bold: true);
        t.Margin = new Thickness(0, 14, 0, 0);
        return t;
    }

    void SetSource(string source)
    {
        _source = source;
        _heading.Text = L.T($"Porządki: {PathUtil.Printable(PathUtil.DisplayName(source))}");
        _sourceBox.Text = PathUtil.Printable(source);
        if (TidyDecisions.LastRequest(source) is { } last)
        {
            _places.Clear();
            _places.AddRange(last.Places);
            _lists.Clear();
            _lists.AddRange(last.Lists.Where(File.Exists));
            _setupNote.Info(L.T("Decyzje z poprzedniego razu są zapisane i wrócą po przejrzeniu."));
        }
        else
        {
            _places.RemoveAll(p => PathUtil.IsSameOrInside(p, source));
            _setupNote.Clear();
        }
        FillRows();
        _ = SuggestListsAsync(source);
        _ = RefreshQuarantineAsync();
    }

    async Task SuggestListsAsync(string source)
    {
        var near = await Task.Run(() => TidyLists.Near(source));
        if (_closed || source != _source) return;
        foreach (var l in near)
            if (!_rejectedLists.Contains(l) && !_lists.Any(x => PathUtil.SamePath(x, l))) _lists.Add(l);
        FillRows();
    }

    void FillRows()
    {
        Fill(_placeRows, _places, _ => { });
        Fill(_listRows, _lists, p => _rejectedLists.Add(p));
        _placeArea.Show(_places.Count > 0 ? _placeRows : _noPlaces);
        _listArea.Show(_lists.Count > 0 ? _listRows : _noLists);

        void Fill(ListBox into, List<string> paths, Action<string> removed)
        {
            // układ: lista ma stałą wysokość i przewija się w środku
            into.Items.Clear();
            foreach (var path in paths)
            {
                var remove = new Button { Content = Look.Symbol(Look.Sym.Dismiss, 12), Padding = new Thickness(6, 4), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
                ToolTip.SetTip(remove, L.T("Usuń z listy"));
                remove.Click += (_, _) =>
                {
                    paths.Remove(path);
                    removed(path);
                    FillRows();
                };
                var row = new DockPanel();
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(Pieces.Line(PathUtil.Printable(path), 14));
                into.Items.Add(row);
            }
        }
    }

    // =====================================================================
    // Przegląd
    // =====================================================================

    Control BuildWorking()
    {
        Steady.SameWidthDigits(_counts);
        var stop = new Button { Content = L.T("Zatrzymaj"), MinWidth = 120, HorizontalContentAlignment = HorizontalAlignment.Center };
        stop.Click += (_, _) => _cts?.Cancel();
        var rows = new StackPanel { Margin = new Thickness(20, 20, 20, 20), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Stretch };
        rows.Children.Add(_stage);
        rows.Children.Add(_bar);
        rows.Children.Add(_counts);
        rows.Children.Add(_current);
        return Page(rows, null, stop);
    }

    /// <summary>Przegląd od nowa. Decyzje zostają, sumy policzone poprzednio też, więc drugi raz trwa krótko.</summary>
    async Task ScanAsync()
    {
        if (_cts != null) return;
        if (!Directory.Exists(_source))
        {
            ShowOnly(_setup);
            _setupNote.Error(L.T($"Folder nie istnieje: {PathUtil.Printable(_source)}"), (L.T("Wybierz inny folder…"), () => _ = PickSourceAsync()));
            return;
        }
        if (_places.FirstOrDefault(p => !Directory.Exists(p)) is { } missing)
        {
            // Odłączony dysk: bez niego „masz tę samą kopię” znaczyłoby co innego, niż użytkownik myśli.
            ShowOnly(_setup);
            _setupNote.Warn(L.T($"Nie ma folderu, z którym porównujesz. Podłącz dysk albo usuń go z listy: {PathUtil.Printable(missing)}"),
                (L.T("Usuń z listy"), () =>
                {
                    _places.Remove(missing);
                    FillRows();
                    _setupNote.Clear();
                }), (L.T("Spróbuj ponownie"), () => _ = ScanAsync()));
            return;
        }
        SaveNow();
        using var cts = _cts = new CancellationTokenSource();
        var scan = _scanning = new TidyScan(new TidyRequest(_source, _places.ToList(), _lists.ToList()));
        _setupNote.Clear();
        ShowOnly(_working);
        ShowProgress();
        _tick.Start();
        try
        {
            var index = await scan.RunAsync(cts.Token);
            var (decisions, report) = await Task.Run(() => (TidyDecisions.For(index), TidyReport.Build(index, TidyPlan.IsReadOnly(index.Request.Source), cts.Token)));
            if (_closed) return;
            ShowResult(report, decisions);
            await RefreshQuarantineAsync();
        }
        catch (OperationCanceledException)
        {
            if (!_closed) ShowOnly(_setup);
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex, "przegląd porządków"); // i18n: bez tłumaczenia
            if (_closed) return;
            ShowOnly(_setup);
            ScanFailed(ex.Message);
        }
        finally
        {
            _tick.Stop();
            _cts = null;
            _scanning = null;
        }
    }

    void ScanFailed(string why)
    {
        var text = L.T($"Nie udało się przejrzeć folderu: {SystemMessages.Explain(why)}");
        ErrorLog.WriteShown(text);
        _setupNote.Error(text, (L.T("Spróbuj ponownie"), () => _ = ScanAsync()));
    }

    void ShowProgress()
    {
        if (_scanning?.Progress is not { } p) return;
        _stage.Text = p.Stage switch
        {
            TidyStage.Source => L.T("Przeglądam porządkowany folder…"),
            TidyStage.Places => L.T("Przeglądam miejsca do porównania…"),
            TidyStage.Starts => L.T("Porównuję początki plików o tym samym rozmiarze…"),
            TidyStage.Contents => L.T("Liczę sumy plików, które mogą być takie same…"),
            _ => L.T("Kończę…"),
        };
        _bar.IsIndeterminate = p.Fraction == null;
        _bar.Value = (p.Fraction ?? 0) * 100;
        var text = L.T($"Znalezione pliki: {p.Files:N0}");
        if (p.ToRead > 0) text += L.T($" · do sprawdzenia: {p.ToRead - p.Read:N0} ({Fmt.Size(Math.Max(0, p.BytesToRead - p.BytesRead))})");
        if (p.Known > 0) text += L.T($" · sumy znane bez czytania: {p.Known:N0}");
        _counts.Text = text;
        _current.Text = PathUtil.Printable(p.Current);
    }

    // =====================================================================
    // Kwarantanna
    // =====================================================================

    async Task RefreshQuarantineAsync()
    {
        var source = _source;
        IReadOnlyList<TidyBatch> found;
        try { found = await Task.Run(() => TidyQuarantine.FindAsync(source, CancellationToken.None)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { found = []; }
        if (_closed || source != _source) return;
        _batches = found;
        _quarantineSlot.Shown = found.Count > 0;
        _quarantine.Content = L.T($"Kwarantanna: {Fmt.Size(found.Sum(b => b.Size))}");
    }

    void ShowQuarantine()
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var rows = new StackPanel { Spacing = 8, Width = 400, Margin = new Thickness(4) };
        rows.Children.Add(Look.Text(L.T("Usunięte w Porządkach pliki leżą na tym samym dysku i nadal zajmują miejsce. Przywrócone wracają tam, gdzie były."), 13));
        foreach (var batch in _batches)
        {
            var restore = Look.Button(L.T("Przywróć"), () =>
            {
                flyout.Hide();
                _ = QuarantineAsync(() => App.Ops.RestoreQuarantineAsync(batch, _source));
            });
            var line = new DockPanel();
            DockPanel.SetDock(restore, Dock.Right);
            line.Children.Add(restore);
            line.Children.Add(Look.Text(L.T($"{batch.When:dd.MM.yyyy HH:mm}: {batch.Files:N0} {L.Pl(batch.Files, "plik", "pliki", "plików")}, {Fmt.Size(batch.Size)}")));
            rows.Children.Add(line);
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(Look.Button(L.T("Opróżnij kwarantannę…"), () =>
        {
            flyout.Hide();
            _ = EmptyQuarantineAsync();
        }));
        buttons.Children.Add(Look.Button(L.T("Pokaż w folderze"), () =>
        {
            flyout.Hide();
            MainWindow.Reveal(TidyQuarantine.FolderIn(_source));
        }));
        rows.Children.Add(buttons);
        flyout.Content = new ScrollViewer { Content = rows, MaxHeight = 420, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        flyout.ShowAt(_quarantine);
    }

    async Task EmptyQuarantineAsync()
    {
        var batches = _batches;
        int files = batches.Sum(b => b.Files);
        if (!await Dialogs.Confirm(this, L.T("Opróżnianie kwarantanny"),
                L.T($"Trwale usunąć {files:N0} {L.Pl(files, "plik", "pliki", "plików")} ({Fmt.Size(batches.Sum(b => b.Size))}) z kwarantanny?\n\nTej operacji nie da się cofnąć."),
                L.T("Usuń trwale"), L.T("Anuluj"), danger: true))
            return;
        await QuarantineAsync(() => App.Ops.EmptyQuarantineAsync(batches, _source), rescan: false);
    }

    async Task QuarantineAsync(Func<Task> work, bool rescan = true)
    {
        if (_busy) return;
        SetBusy(true);
        try { await work(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var text = L.T($"Kwarantanna: nie udało się. {SystemMessages.Explain(ex.Message)}");
            if (_closed) App.Ops.Warn(text);
            else _state.Error(text, (L.T("Spróbuj ponownie"), () => _ = QuarantineAsync(work, rescan)));
        }
        finally { SetBusy(false); }
        if (_closed) return;
        if (rescan && _tree != null) await ScanAsync();
        else await RefreshQuarantineAsync();
    }
}
