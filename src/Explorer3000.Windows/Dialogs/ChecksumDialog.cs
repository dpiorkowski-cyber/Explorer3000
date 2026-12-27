using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Sprawdzanie listy sum (<c>SHA256SUMS</c>, <c>plik.sha256</c>): co się zgadza, co się zmieniło i czego brakuje.
/// Liczy w tle z postępem i „Zatrzymaj”. Dwuklik pokazuje plik w Explorer3000. Nie blokuje pracy.
/// </summary>
public sealed class ChecksumDialog : DialogBase
{
    readonly string _list;
    readonly DataGrid _grid = GridParts.Create();
    readonly WrapPanel _filters = new() { Margin = new Thickness(20, 10, 20, 0) };
    readonly ProgressBar _bar = new() { Height = 4, Margin = new Thickness(20, 10, 20, 0), IsIndeterminate = true };
    readonly TextBlock _status = Label("");
    readonly Button _run = new() { Content = L.T("Zatrzymaj"), MinWidth = 160, Margin = new Thickness(8, 0, 8, 0) };
    ChecksumState? _filter;
    ListCollectionView? _view;
    CancellationTokenSource? _cts;

    /// <summary>
    /// Otwiera okno i od razu sprawdza. False, gdy plik nie jest listą sum (np. zwykły tekst o takiej nazwie) i trzeba
    /// go otworzyć jak każdy inny.
    /// </summary>
    public static async Task<bool> TryOpenAsync(string listPath)
    {
        List<ChecksumEntry> entries;
        try { entries = await Task.Run(() => Checksums.Load(listPath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        if (entries.Count == 0) return false;
        new ChecksumDialog(listPath).Show();
        return true;
    }

    ChecksumDialog(string list) : base(L.T("Sprawdzanie sum"), 860)
    {
        _list = list;
        Height = 560;
        MinWidth = 480;
        MinHeight = 300;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var name = Label(PathUtil.Printable(Path.GetFileName(list)), size: 15);
        name.FontWeight = FontWeights.SemiBold;
        name.Margin = new Thickness(20, 4, 20, 0);
        var folder = Label(PathUtil.Printable(Path.GetDirectoryName(list) ?? ""), secondary: true, size: 12);
        folder.Margin = new Thickness(20, 2, 20, 0);
        _status.FontWeight = FontWeights.SemiBold;
        _status.Margin = new Thickness(20, 10, 20, 0);
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;

        _grid.Margin = new Thickness(20, 4, 20, 0);
        _grid.Columns.Add(GridParts.Text(L.T("Stan"), nameof(ChecksumRow.StateText), 140, nameof(ChecksumRow.Order), more: style =>
        {
            style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            // Kolor tylko dla kłopotów, na zaznaczonym wierszu też czytelny.
            foreach (var state in new[] { ChecksumState.Different, ChecksumState.Error }) Color(state, Look.Error);
            foreach (var state in new[] { ChecksumState.Missing, ChecksumState.Unlisted }) Color(state, Look.Muted);
            void Color(ChecksumState state, Brush brush) => style.Triggers.Add(new DataTrigger
            {
                Binding = new Binding(nameof(ChecksumRow.State)),
                Value = state,
                Setters = { new Setter(TextBlock.ForegroundProperty, brush) },
            });
        }));
        _grid.Columns.Add(GridParts.Text(L.T("Plik"), nameof(ChecksumRow.NameText), 0, nameof(ChecksumRow.Name)));
        _grid.Columns.Add(GridParts.Text(L.T("Rozmiar"), nameof(ChecksumRow.SizeText), 120, nameof(ChecksumRow.Size), right: true));
        _grid.LoadingRow += (_, e) => e.Row.ToolTip = (e.Row.Item as ChecksumRow)?.Problem;
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (GridParts.RowAt<ChecksumRow>(e.OriginalSource) is { State: not ChecksumState.Missing } row) MainWindow.Reveal(row.FullPath);
        };
        _grid.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (GridParts.RowAt<ChecksumRow>(e.OriginalSource) is not { } row) return;
            _grid.SelectedItem = row;
            e.Handled = true;
            ShowRowMenu(row);
        };

        var asText = new Button { Content = L.T("Otwórz jako tekst") };
        asText.Click += (_, _) => MenuActions.OpenAsText(_list);
        _run.Click += (_, _) =>
        {
            if (_cts != null) _cts.Cancel();
            else Start();
        };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90 };
        close.Click += (_, _) => Close();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 10, 20, 16) };
        footer.Children.Add(asText);
        footer.Children.Add(_run);
        footer.Children.Add(close);

        var top = new StackPanel { Children = { name, folder, _status, _bar, _filters } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
        root.Children.Add(_grid);
        SetBody(root);

        Loaded += (_, _) => Start();
        Closed += (_, _) => _cts?.Cancel();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    async void Start()
    {
        var cts = _cts = new CancellationTokenSource();
        _run.Content = L.T("Zatrzymaj");
        _bar.Visibility = Visibility.Visible;
        _bar.IsIndeterminate = true;
        Say(L.T("Sprawdzam…"));
        var progress = new LatestProgress<ChecksumProgress>(p =>
        {
            if (cts.IsCancellationRequested || _cts != cts) return;
            _bar.IsIndeterminate = p.BytesTotal == 0;
            _bar.Maximum = Math.Max(1, p.BytesTotal);
            _bar.Value = p.BytesDone;
            _status.Text = $"{p.Files:N0} / {p.FilesTotal:N0} · {Fmt.Size(p.BytesDone)} / {Fmt.Size(p.BytesTotal)} · {PathUtil.Printable(p.Current)}";
        });
        try
        {
            // Lista jeszcze raz z dysku: „Sprawdź ponownie” ma widzieć jej nową treść.
            var rows = await Task.Run(() => Checksums.Verify(_list, Checksums.Load(_list), progress, cts.Token));
            if (cts.IsCancellationRequested) return;
            _cts = null;
            ShowResult(rows);
            var good = rows.All(r => r.State is ChecksumState.Ok or ChecksumState.Unlisted);
            Say(Checksums.Summary(rows), good ? Look.Ok : Look.Error);
        }
        catch (OperationCanceledException) { Say(L.T("Zatrzymano sprawdzanie.")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(ex.Message, Look.Error); }
        finally
        {
            _cts = null;
            _run.Content = L.T("Sprawdź ponownie");
            _bar.Visibility = Visibility.Collapsed;
            cts.Dispose();
        }
    }

    void Say(string text, Brush? color = null)
    {
        _status.Text = text;
        if (color != null) _status.Foreground = color;
        else _status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
    }

    void ShowResult(List<ChecksumRow> rows)
    {
        // Pliki spoza listy tylko na życzenie: w Pobranych byłoby ich mnóstwo i nic by nie znaczyły.
        _filter = null;
        _view = new ListCollectionView(rows) { Filter = o => _filter is { } only ? ((ChecksumRow)o).State == only : ((ChecksumRow)o).State != ChecksumState.Unlisted };
        _view.SortDescriptions.Add(new SortDescription(nameof(ChecksumRow.Order), ListSortDirection.Ascending));
        _grid.ItemsSource = _view;
        _grid.Columns[0].SortDirection = ListSortDirection.Ascending;
        _grid.SelectedItem = null;

        _filters.Children.Clear();
        var buttons = new List<ToggleButton>();
        void Filter(string label, ChecksumState? state, int count)
        {
            if (count == 0 && state != null) return;
            var b = new ToggleButton { Content = $"{label} ({count:N0})", Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4), IsChecked = state == null };
            b.Click += (_, _) =>
            {
                foreach (var other in buttons) other.IsChecked = other == b;
                _filter = state;
                _view?.Refresh();
            };
            buttons.Add(b);
            _filters.Children.Add(b);
        }
        int Count(ChecksumState s) => rows.Count(r => r.State == s);
        Filter(L.T("Z listy"), null, rows.Count - Count(ChecksumState.Unlisted));
        Filter(L.T("Zmienione"), ChecksumState.Different, Count(ChecksumState.Different));
        Filter(L.T("Nie do odczytania"), ChecksumState.Error, Count(ChecksumState.Error));
        Filter(L.T("Brakujące"), ChecksumState.Missing, Count(ChecksumState.Missing));
        Filter(L.T("Zgodne"), ChecksumState.Ok, Count(ChecksumState.Ok));
        Filter(L.T("Poza listą"), ChecksumState.Unlisted, Count(ChecksumState.Unlisted));
    }

    void ShowRowMenu(ChecksumRow row)
    {
        var show = new MenuItem { Header = L.T("Pokaż w folderze"), IsEnabled = row.State != ChecksumState.Missing };
        show.Click += (_, _) => MainWindow.Reveal(row.FullPath);
        var copy = new MenuItem { Header = L.T("Kopiuj ścieżkę") };
        copy.Click += (_, _) => App.Ops.SetClipboardText(row.FullPath);
        new ContextMenu { Items = { show, copy }, PlacementTarget = _grid, IsOpen = true }.Focus();
    }
}
