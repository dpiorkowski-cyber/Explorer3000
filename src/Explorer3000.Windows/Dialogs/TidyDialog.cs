using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Porządki w starym folderze albo na dysku: co masz już gdzie indziej, co jest śmieciem po systemie, a o czym trzeba
/// zdecydować. Najpierw decyzje, które można robić na raty, potem jeden plan do wykonania.
/// </summary>
public sealed partial class TidyDialog : DialogBase
{
    static readonly List<TidyDialog> Open = new();
    static string HomeFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    string _source;
    readonly List<string> _places = new();
    readonly List<string> _lists = new();
    /// <summary>Podpowiedziane listy usunięte z ekranu: nie wracają przy zmianie folderu.</summary>
    readonly HashSet<string> _rejectedLists = new(PathUtil.Comparer);

    readonly TextBlock _heading = Bold("", 17);
    readonly Button _change = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly Button _quarantine = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    readonly FrameworkElement _setup, _working, _result;
    readonly TextBox _sourceBox = new() { IsReadOnly = true };
    readonly StackPanel _placeRows = new(), _listRows = new();
    readonly Wpf.Ui.Controls.Button _scan = new() { MinWidth = 140, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
    readonly TextBlock _setupNote = Label("", size: 13);
    readonly TextBlock _stage = Bold("", 15);
    readonly TextBlock _counts = Label("", size: 13), _current = Label("", secondary: true, size: 12);
    readonly ProgressBar _bar = new() { Height = 4, Margin = new Thickness(0, 12, 0, 12) };
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly Controls.QuickLook _quickLook = new();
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
            App.Ops.Warn(L.T($"Folder nie istnieje:\n{path}"));
            return;
        }
        if (Open.FirstOrDefault(w => PathUtil.SamePath(w._source, path)) is { } open)
        {
            open.Activate();
            return;
        }
        new TidyDialog(path).Show();
    }

    TidyDialog(string source) : base(L.T("Porządki"), 1300)
    {
        _source = source;
        Width = Math.Min(1300, SystemParameters.WorkArea.Width - 20);
        Height = Math.Min(800, SystemParameters.WorkArea.Height - 20);
        MinWidth = 820;
        MinHeight = 480;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _heading.TextWrapping = TextWrapping.NoWrap;
        _heading.TextTrimming = TextTrimming.CharacterEllipsis;
        _change.Content = L.T("Zmień miejsca…");
        _change.Click += (_, _) => ShowOnly(_setup!);
        _quarantine.Click += (_, _) => ShowQuarantine();
        var top = new DockPanel { Margin = new Thickness(20, 4, 20, 10) };
        DockPanel.SetDock(_change, Dock.Right);
        DockPanel.SetDock(_quarantine, Dock.Right);
        top.Children.Add(_change);
        top.Children.Add(_quarantine);
        top.Children.Add(_heading);

        _setup = BuildSetup();
        _working = BuildWorking();
        _result = BuildResult();
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        body.Children.Add(new Grid { Children = { _setup, _working, _result } });
        SetBody(new Grid { Children = { body, _quickLook } });

        _tick.Tick += (_, _) => ShowProgress();
        PreviewKeyDown += (_, e) =>
        {
            if (_quickLook.IsOpen && DecisionKey(e) || e.Key != Key.Escape || !_working.IsVisible) return;
            _cts?.Cancel();
            e.Handled = true;
        };
        Open.Add(this);
        Closed += (_, _) =>
        {
            _closed = true;
            Open.Remove(this);
            _tick.Stop();
            _cts?.Cancel();
            _asking?.Cancel();
            SaveNow();
        };
        SetSource(source);
        ShowOnly(_setup);
    }

    static TextBlock Bold(string text, double size)
    {
        var t = Label(text, size: size);
        t.FontWeight = FontWeights.SemiBold;
        return t;
    }

    static Visibility If(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    void Info(string text, string? title = null) => MessageBox.Show(this, text, title ?? L.T("Porządki"), MessageBoxButton.OK, MessageBoxImage.Information);

    void ShowOnly(FrameworkElement page)
    {
        foreach (var p in new[] { _setup, _working, _result }) p.Visibility = If(p == page);
        _change.Visibility = If(page == _result);
        if (page == _setup) Dispatcher.BeginInvoke(() => _scan.Focus(), DispatcherPriority.Input);
    }

    // =====================================================================
    // Co i z czym
    // =====================================================================

    ScrollViewer BuildSetup()
    {
        var rows = new StackPanel { Margin = new Thickness(20, 4, 20, 20), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        void Row(FrameworkElement e, double above = 6)
        {
            e.Margin = new Thickness(0, above, 0, 0);
            rows.Children.Add(e);
        }
        void Caption(string text) => Row(Bold(text, 14), 20);
        Button Add(string text, Action click)
        {
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => click();
            return b;
        }
        Row(Label(L.T("Program przejrzy folder i podzieli pliki na grupy: te, które masz już gdzie indziej, śmieci po systemie i takie, o których warto zdecydować. Nic nie zmienia się samo: wykonasz dopiero gotowy plan, a usuwane pliki trafią najpierw do kwarantanny.")), 0);

        Caption(L.T("Porządkowany folder"));
        var pick = Add(L.T("Zmień…"), () =>
        {
            if (FolderPickerDialog.Pick(this, L.T("Porządkowany folder"), _source) is { } p) SetSource(PathUtil.Normalize(p));
        });
        pick.Margin = new Thickness(8, 0, 0, 0);
        var source = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        source.Children.Add(pick);
        source.Children.Add(_sourceBox);
        Row(source);

        Caption(L.T("Porównaj z"));
        Row(Label(L.T("Miejsca, w których masz pliki uporządkowane, np. folder domowy albo dysk z archiwum. Bez nich program znajdzie tylko powtórki w samym folderze."), secondary: true, size: 13));
        Row(_placeRows);
        Row(Add(L.T("Dodaj folder…"), () =>
        {
            if (FolderPickerDialog.Pick(this, L.T("Folder do porównania"), _places.LastOrDefault() ?? HomeFolder) is not { } p) return;
            p = PathUtil.Normalize(p);
            if (PathUtil.IsSameOrInside(p, _source))
            {
                Info(L.T("Ten folder jest częścią porządkowanego, więc jest już porównywany."));
                return;
            }
            if (!_places.Any(x => PathUtil.SamePath(x, p))) _places.Add(p);
            FillRows();
        }));

        Caption(L.T("Gotowe listy sum SHA-256"));
        Row(Label(L.T("Niekonieczne. Plików z listy nie trzeba czytać od nowa, a przy dużym dysku to oszczędza godziny."), secondary: true, size: 13));
        Row(_listRows);
        Row(Add(L.T("Dodaj listę…"), () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = L.T("Lista sum SHA-256"), Multiselect = true, Filter = L.T("Wszystkie pliki|*.*") };
            if (dialog.ShowDialog(this) != true) return;
            _lists.AddRange(dialog.FileNames.Where(p => !_lists.Any(x => PathUtil.SamePath(x, p))).ToList());
            FillRows();
        }));

        _scan.Content = L.T("Przejrzyj");
        _scan.Click += (_, _) => _ = ScanAsync();
        var close = Add(L.T("Zamknij"), Close);
        close.MinWidth = 90;
        close.Margin = new Thickness(8, 0, 0, 0);
        Row(new StackPanel { Orientation = Orientation.Horizontal, Children = { _scan, close } }, 24);
        Row(_setupNote, 8);
        return new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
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
            _setupNote.Text = L.T("Decyzje z poprzedniego razu są zapisane i wrócą po przejrzeniu.");
        }
        else
        {
            _places.RemoveAll(p => PathUtil.IsSameOrInside(p, source));
            _setupNote.Text = "";
        }
        _setupNote.Visibility = If(_setupNote.Text.Length > 0);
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

        void Fill(StackPanel into, List<string> paths, Action<string> removed)
        {
            into.Children.Clear();
            foreach (var path in paths)
            {
                var remove = new Button { Content = "✕", Padding = new Thickness(6, 2, 6, 2), Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = L.T("Usuń z listy") };
                remove.Click += (_, _) =>
                {
                    paths.Remove(path);
                    removed(path);
                    FillRows();
                };
                var row = new DockPanel();
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                var text = Label(PathUtil.Printable(path));
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                into.Children.Add(row);
            }
        }
    }

    // =====================================================================
    // Przegląd
    // =====================================================================

    StackPanel BuildWorking()
    {
        _current.TextWrapping = TextWrapping.NoWrap;
        _current.TextTrimming = TextTrimming.CharacterEllipsis;
        var stop = new Button { Content = L.T("Zatrzymaj"), MinWidth = 120, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        stop.Click += (_, _) => _cts?.Cancel();
        return new StackPanel { Margin = new Thickness(20), MaxWidth = 860, Children = { _stage, _bar, _counts, _current, stop } };
    }

    /// <summary>Przegląd od nowa. Decyzje zostają, sumy policzone poprzednio też, więc drugi raz trwa krótko.</summary>
    async Task ScanAsync()
    {
        if (_cts != null) return;
        if (!Directory.Exists(_source))
        {
            Info(L.T($"Folder nie istnieje:\n{_source}"));
            return;
        }
        if (_places.FirstOrDefault(p => !Directory.Exists(p)) is { } missing)
        {
            // Odłączony dysk: bez niego „masz tę samą kopię” znaczyłoby co innego, niż użytkownik myśli.
            Info(L.T($"Nie ma folderu, z którym porównujesz. Podłącz dysk albo usuń go z listy:\n{missing}"));
            return;
        }
        SaveNow();
        using var cts = _cts = new CancellationTokenSource();
        var scan = _scanning = new TidyScan(new TidyRequest(_source, _places.ToList(), _lists.ToList()));
        ShowOnly(_working);
        ShowProgress();
        _tick.Start();
        try
        {
            var index = await scan.RunAsync(cts.Token);
            var (decisions, readOnly) = await Task.Run(() => (TidyDecisions.For(index), TidyPlan.IsReadOnly(index.Request.Source)));
            if (_closed) return;
            ShowResult(index, decisions, readOnly);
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
            Info(L.T($"Nie udało się przejrzeć folderu:\n{ex.Message}"));
        }
        finally
        {
            _tick.Stop();
            _cts = null;
            _scanning = null;
        }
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
        _quarantine.Visibility = If(found.Count > 0);
        _quarantine.Content = L.T($"Kwarantanna: {Fmt.Size(found.Sum(b => b.Size))}");
    }

    void ShowQuarantine()
    {
        var popup = new Popup { PlacementTarget = _quarantine, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        Button Add(string text, Func<Task> work)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            b.Click += (_, _) =>
            {
                popup.IsOpen = false;
                _ = work();
            };
            return b;
        }
        var rows = new StackPanel { Width = 420, Margin = new Thickness(12) };
        rows.Children.Add(Label(L.T("Usunięte w Porządkach pliki leżą na tym samym dysku i nadal zajmują miejsce. Przywrócone wracają tam, gdzie były."), size: 13));
        foreach (var batch in _batches)
        {
            var restore = Add(L.T("Przywróć"), () => QuarantineAsync(() => App.Ops.RestoreQuarantineAsync(batch, _source)));
            restore.Margin = new Thickness(8, 0, 0, 0);
            var line = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(restore, Dock.Right);
            line.Children.Add(restore);
            var text = Label(L.T($"{batch.When:dd.MM.yyyy HH:mm}: {batch.Files:N0} {L.Pl(batch.Files, "plik", "pliki", "plików")}, {Fmt.Size(batch.Size)}"));
            text.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(text);
            rows.Children.Add(line);
        }
        rows.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 14, 0, 0),
            Children =
            {
                Add(L.T("Opróżnij kwarantannę…"), EmptyQuarantineAsync),
                Add(L.T("Pokaż w folderze"), () =>
                {
                    MainWindow.Reveal(TidyQuarantine.FolderIn(_source));
                    return Task.CompletedTask;
                }),
            },
        });
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = new ScrollViewer { Content = rows, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        card.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        popup.Child = card;
        popup.IsOpen = true;
    }

    async Task EmptyQuarantineAsync()
    {
        var batches = _batches;
        int files = batches.Sum(b => b.Files);
        var text = L.T($"Trwale usunąć {files:N0} {L.Pl(files, "plik", "pliki", "plików")} ({Fmt.Size(batches.Sum(b => b.Size))}) z kwarantanny?\n\nTej operacji nie da się cofnąć.");
        if (new CautionDialog(L.T("Opróżnianie kwarantanny"), text, L.T("Usuń trwale")) { Owner = this }.ShowDialog() != true) return;
        await QuarantineAsync(() => App.Ops.EmptyQuarantineAsync(batches, _source), rescan: false);
    }

    async Task QuarantineAsync(Func<Task> work, bool rescan = true)
    {
        if (_busy) return;
        SetBusy(true);
        try { await work(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Ops.Warn(ex.Message); }
        finally { SetBusy(false); }
        if (_closed) return;
        if (rescan && _tree != null) await ScanAsync();
        else await RefreshQuarantineAsync();
    }
}
