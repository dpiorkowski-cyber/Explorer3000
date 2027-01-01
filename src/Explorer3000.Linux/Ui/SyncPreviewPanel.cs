using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Explorer3000.Linux.Services;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Podgląd zmian przed synchronizacją: kafelki z liczbami, które są też filtrem (co zostanie skopiowane, zaktualizowane,
/// usunięte…), i lista jak w menedżerze plików, usuwanie na początku. Nad kafelkami stoi tylko to, co wymaga uwagi,
/// a opis zdaniami jest pod „?”. Wysokość daje okno, ostrzeżenia i lista przewijają się w środku.
/// </summary>
public sealed class SyncPreviewPanel : DockPanel
{
    static readonly IBrush DeleteBrush = Look.SyncDelete;
    static readonly IBrush UpdateBrush = Look.SyncUpdate;
    static readonly IBrush CopyBrush = Look.SyncCopy;

    static IBrush ChangeBrush(SyncChange c) => c switch
    {
        SyncChange.Delete => DeleteBrush,
        SyncChange.Update => UpdateBrush,
        SyncChange.Copy or SyncChange.Folder => CopyBrush,
        _ => Look.Alert,
    };

    readonly SelectableTextBlock _alerts = new() { FontSize = 13.5, LineHeight = 20, TextWrapping = TextWrapping.Wrap };
    readonly ScrollViewer _alertsPlace;
    readonly HelpMark _story = new(L.T("Co się zmieni, opisane zdaniami"));
    readonly FilterTile[] _tiles;
    readonly DockPanel _changes = new();
    readonly TextBlock _nothing = Steady.Lines(Look.Text("", 14, muted: true), 2);
    readonly Variants _content;
    readonly DataGrid _grid;
    readonly GridSort _sort;
    readonly DataGridColumn _actionCol;
    DataGridCollectionView? _view;
    SyncChange? _filter;

    /// <param name="versions">Zadanie odkłada usunięte pliki do folderu wersji, a nie do kosza.</param>
    public SyncPreviewPanel(bool versions)
    {
        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = true,
            CanUserResizeColumns = true,
            CanUserReorderColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = DataGridSelectionMode.Extended,
            RowHeight = 26,
        };
        _sort = new GridSort(_grid, () => _view);
        _grid.Columns.Add(_actionCol = new DataGridTemplateColumn
        {
            Width = new DataGridLength(130),
            CellTemplate = new FuncDataTemplate<SyncPreviewRow>((_, _) =>
            {
                var t = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                t.Bind(TextBlock.TextProperty, new Binding(nameof(SyncPreviewRow.Action)));
                GridCells.Colored(t, nameof(SyncPreviewRow.Change), c => c is SyncChange change ? ChangeBrush(change) : Look.TextColor);
                return t;
            }, supportsRecycling: true),
        });
        _sort.Add(_actionCol, L.T("Akcja"), nameof(SyncPreviewRow.Order));
        DataGridTextColumn Col(string header, string binding, string sort, DataGridLength width, bool desc = false)
        {
            var col = new DataGridTextColumn { Binding = new Binding(binding), Width = width };
            _sort.Add(col, header, sort, desc);
            return col;
        }
        _grid.Columns.Add(Col(L.T("Nazwa"), nameof(SyncPreviewRow.Name), nameof(SyncPreviewRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star)));
        _grid.Columns.Add(Col(L.T("Folder"), nameof(SyncPreviewRow.Folder), nameof(SyncPreviewRow.Folder), new DataGridLength(1, DataGridLengthUnitType.Star)));
        _grid.Columns.Add(Col(L.T("Rozmiar"), nameof(SyncPreviewRow.SizeText), nameof(SyncPreviewRow.Bytes), new DataGridLength(120)));
        _grid.Columns.Add(Col(L.T("Data modyfikacji"), nameof(SyncPreviewRow.ModifiedText), nameof(SyncPreviewRow.Modified), new DataGridLength(180)));
        _grid.LoadingRow += (_, e) => ToolTip.SetTip(e.Row, (e.Row.DataContext as SyncPreviewRow)?.Tooltip);
        _grid.DoubleTapped += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPreviewRow row) Reveal(row.Target);
        };

        _alertsPlace = new ScrollViewer { Content = _alerts, Height = 84, IsVisible = false, Margin = new Thickness(0, 0, 0, 10), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _tiles = SyncPreview.Filters(versions).Select(f => new FilterTile(f.Label, () => Filter(f.Change)) { Tag = f.Change }).ToArray();
        var filters = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var t in _tiles)
        {
            // Kafelek usuwania ma najdłuższy podpis, a wszystkie mieszczą się w jednym rzędzie.
            filters.ColumnDefinitions.Add(new ColumnDefinition((SyncChange?)t.Tag == SyncChange.Delete ? 1.6 : 1, GridUnitType.Star));
            Grid.SetColumn(t, filters.Children.Count);
            filters.Children.Add(t);
        }
        filters.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Grid.SetColumn(_story, filters.Children.Count);
        filters.Children.Add(_story);
        var hint = Look.Text(L.T("Kliknij nagłówek, żeby posortować. Dwuklik pokazuje element w Explorer3000."), 12, muted: true);
        hint.Margin = new Thickness(0, 8, 0, 0);
        SetDock(filters, Dock.Top);
        SetDock(hint, Dock.Bottom);
        _changes.Children.Add(filters);
        _changes.Children.Add(hint);
        _changes.Children.Add(_grid);
        _nothing.TextAlignment = TextAlignment.Center;
        _nothing.VerticalAlignment = VerticalAlignment.Center;
        _content = new Variants(_changes, _nothing) { Margin = new Thickness(0, 10, 0, 0) };
        SetDock(_alertsPlace, Dock.Top);
        Children.Add(_alertsPlace);
        Children.Add(_content);
    }

    public void Show(SyncPlan plan)
    {
        var lines = SyncPreview.Describe(plan);
        var alerts = lines.Where(l => l.Alert).Select(l => "• " + l.Text).ToList();
        var story = string.Join("\n", lines.Where(l => !l.Alert).Select(l => l.Text));
        // układ: miejsce na ostrzeżenia powstaje przed pokazaniem podglądu. Gdy już raz było („Usuń mimo to” zdejmuje
        // wstrzymanie w tym samym oknie), zostaje i mówi, co się zmieni, żeby kafelki i lista stały tam, gdzie stały.
        if (alerts.Count > 0) _alertsPlace.IsVisible = true; // układ: jak wyżej
        _alerts.Text = alerts.Count > 0 ? string.Join("\n", alerts) : story; // układ: stała wysokość, dłuższe się przewija
        _alerts.Foreground = alerts.Count > 0 ? Look.Alert : Look.TextColor;
        _alertsPlace.Offset = default;
        _story.Text = story;

        var rows = SyncPreview.Sorted(SyncPreview.Rows(plan));
        _filter = null;
        _view = new DataGridCollectionView(rows) { Filter = o => _filter == null || ((SyncPreviewRow)o).Change == _filter };
        _grid.ItemsSource = _view;
        _grid.SelectedItem = null; // zaznaczony od razu pierwszy wiersz tracił kolor usuwania
        _sort.Set(_actionCol, descending: false, markOnly: true); // wiersze już ułożone: usuwanie na początku
        foreach (var t in _tiles) t.Count = SyncPreview.Count(rows, (SyncChange?)t.Tag);
        Mark();
        _nothing.Text = plan.Fatals.Any() ? L.T("Lista zmian jest pusta: program niczego nie zmieni, dopóki powód wstrzymania nie zniknie.")
            : L.T("Foldery po obu stronach są takie same. Nie trzeba niczego kopiować ani usuwać.");
        _content.Show(rows.Count > 0 ? _changes : _nothing);
    }

    void Filter(SyncChange? change)
    {
        _filter = change;
        _view?.Refresh();
        Mark();
    }

    void Mark()
    {
        foreach (var t in _tiles) t.IsChecked = (SyncChange?)t.Tag == _filter;
    }

    /// <summary>Element w Explorer3000 (okno synchronizacji nie blokuje programu). Element, którego jeszcze nie ma: jego folder.</summary>
    static void Reveal(string path) => MainWindow.Reveal(path);

    /// <summary>Rodzaj zmian z liczbą elementów. Wszystkie są zawsze na swoich miejscach, a te bez elementów wyszarzone.</summary>
    sealed class FilterTile : ToggleButton
    {
        protected override Type StyleKeyOverride => typeof(ToggleButton);

        readonly string _label;
        readonly TextBlock _number = Steady.Line(Look.Text("", 14, bold: true)), _caption;
        int _count;

        public FilterTile(string label, Action click)
        {
            _label = label;
            Steady.SameWidthDigits(_number);
            _number.TextAlignment = TextAlignment.Center;
            _caption = Look.Text(label, 12);
            _caption.HorizontalAlignment = HorizontalAlignment.Center;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Padding = new Thickness(6, 4);
            Background = Look.Card; // czerwony i zielony napis są czytelne na tle panelu, a na jaśniejszym przycisku już nie
            BorderBrush = Look.Stroke;
            Content = new StackPanel { Children = { _number, _caption } };
            Click += (_, _) => click();
            IsCheckedChanged += (_, _) => Paint();
            // Wyłączony przycisk Fluent jest jaśniejszy od zwykłego: zera wybijały się przed liczby.
            Styles.Add(new Style(x => x.Is<ToggleButton>().Class(":disabled").Template().OfType<ContentPresenter>())
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.BorderBrushProperty, Look.Stroke) },
            });
            ToolTip.SetShowOnDisabled(this, true);
        }

        public int Count
        {
            set
            {
                _count = value;
                Paint();
                _number.Text = value.ToString("N0");
                IsEnabled = value > 0;
                AutomationProperties.SetName(this, $"{_label} ({value:N0})");
                ToolTip.SetTip(this, value > 0 ? null : L.T("W tej synchronizacji nie ma takich elementów"));
            }
        }

        /// <summary>Usuwanie jest czerwone, dopóki kafelek nie jest wybrany: wtedy ma już tło w kolorze głównym.</summary>
        void Paint()
        {
            if (_count > 0 && IsChecked != true && (SyncChange?)Tag == SyncChange.Delete) BorderBrush = _number.Foreground = _caption.Foreground = DeleteBrush;
            else
            {
                BorderBrush = Look.Stroke;
                _number.ClearValue(TextBlock.ForegroundProperty);
                _caption.ClearValue(TextBlock.ForegroundProperty);
            }
        }
    }
}
