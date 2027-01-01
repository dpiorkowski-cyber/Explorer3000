using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Services.Sync;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Podgląd zmian przed synchronizacją: kafelki z liczbami, które są też filtrem (co zostanie skopiowane, zaktualizowane,
/// usunięte…), i lista jak w eksploratorze, usuwanie na początku. Nad kafelkami stoi tylko to, co wymaga uwagi,
/// a opis zdaniami jest pod „?”. Wysokość daje okno, ostrzeżenia i lista przewijają się w środku.
/// </summary>
public sealed class SyncPreviewPanel : DockPanel
{
    static readonly Brush DeleteBrush = Look.SyncDelete;
    static readonly Brush UpdateBrush = Look.SyncUpdate;
    static readonly Brush CopyBrush = Look.SyncCopy;
    static readonly Brush AlertBrush = Look.Alert;

    readonly TextBlock _alerts = new() { FontSize = 13.5, LineHeight = 20, TextWrapping = TextWrapping.Wrap };
    readonly ScrollViewer _alertsPlace;
    readonly HelpMark _story = new(L.T("Co się zmieni, opisane zdaniami"));
    readonly bool _versions;
    readonly FilterTile[] _tiles;
    readonly DockPanel _changes = new();
    readonly TextBlock _nothing = Steady.Lines(new TextBlock { FontSize = 14, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, 2);
    readonly Variants _content;
    readonly DataGrid _grid;
    readonly DataGridColumn _actionCol;
    ICollectionView? _view;
    SyncChange? _filter;

    /// <param name="versions">Zadanie odkłada usunięte pliki do folderu wersji, a nie do Kosza.</param>
    public SyncPreviewPanel(bool versions)
    {
        _versions = versions;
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
            SelectionMode = DataGridSelectionMode.Extended,
            RowHeight = 24,
            EnableRowVirtualization = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible, // pojawiający się pasek zwężałby kolumny
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        VirtualizingPanel.SetIsVirtualizing(_grid, true);
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);

        var actionStyle = new Style(typeof(TextBlock));
        actionStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        actionStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        foreach (var (change, brush) in new[] { (SyncChange.Delete, DeleteBrush), (SyncChange.Update, UpdateBrush), (SyncChange.Copy, CopyBrush), (SyncChange.Folder, CopyBrush), (SyncChange.Conflict, AlertBrush), (SyncChange.Error, AlertBrush) })
        {
            var t = new DataTrigger { Binding = new Binding(nameof(SyncPreviewRow.Change)), Value = change };
            t.Setters.Add(Look.Setter(TextBlock.ForegroundProperty, brush));
            actionStyle.Triggers.Add(t);
        }
        var right = new Style(typeof(TextBlock));
        right.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Right));
        right.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        right.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(0, 0, 14, 0)));
        var plain = new Style(typeof(TextBlock));
        plain.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        plain.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));

        DataGridTextColumn Col(string header, string binding, string sort, DataGridLength width, Style style) => new()
        {
            Header = header,
            Binding = new Binding(binding),
            SortMemberPath = sort,
            Width = width,
            ElementStyle = style,
        };
        _grid.Columns.Add(_actionCol = Col(L.T("Akcja"), nameof(SyncPreviewRow.Action), nameof(SyncPreviewRow.Order), new DataGridLength(130), actionStyle));
        _grid.Columns.Add(Col(L.T("Nazwa"), nameof(SyncPreviewRow.Name), nameof(SyncPreviewRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star), plain));
        _grid.Columns.Add(Col(L.T("Folder"), nameof(SyncPreviewRow.Folder), nameof(SyncPreviewRow.Folder), new DataGridLength(1, DataGridLengthUnitType.Star), plain));
        _grid.Columns.Add(Col(L.T("Rozmiar"), nameof(SyncPreviewRow.SizeText), nameof(SyncPreviewRow.Bytes), new DataGridLength(105), right));
        _grid.Columns.Add(Col(L.T("Data modyfikacji"), nameof(SyncPreviewRow.ModifiedText), nameof(SyncPreviewRow.Modified), new DataGridLength(160), plain));
        // Nagłówek sortowanej kolumny jak w liście plików: kolor akcentu, pogrubienie, strzałka ▲/▼.
        var headerTemplate = (DataTemplate)Application.Current.FindResource("SortHeaderTemplate");
        foreach (var col in _grid.Columns) col.HeaderTemplate = headerTemplate;

        // Bez własnego RowStyle - zostaje styl wiersza z motywu WPF-UI; podpowiedź ustawiana przy ładowaniu wiersza.
        _grid.LoadingRow += (_, e) => e.Row.ToolTip = (e.Row.Item as SyncPreviewRow)?.Tooltip;
        _grid.MouseDoubleClick += (_, e) =>
        {
            if ((e.OriginalSource as DependencyObject) is { } src && Services.Visuals.FindAncestor<DataGridRow>(src)?.Item is SyncPreviewRow row)
                Reveal(row.Target);
        };

        _alertsPlace = new ScrollViewer { Content = _alerts, Height = 84, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _tiles = SyncPreview.Filters(versions).Select(f => new FilterTile(f.Label, f.Change, () => Filter(f.Change))).ToArray();
        var filters = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var t in _tiles)
        {
            // Kafelek usuwania ma najdłuższy podpis, a wszystkie mieszczą się w jednym rzędzie.
            filters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(t.Change == SyncChange.Delete ? 1.6 : 1, GridUnitType.Star) });
            Grid.SetColumn(t, filters.Children.Count);
            filters.Children.Add(t);
        }
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_story, filters.Children.Count);
        filters.Children.Add(_story);
        var hint = new TextBlock
        {
            Text = L.T("Kliknij nagłówek, żeby posortować. Dwuklik pokazuje element w Explorer3000."),
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 0),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        SetDock(filters, Dock.Top);
        SetDock(hint, Dock.Bottom);
        _changes.Children.Add(filters);
        _changes.Children.Add(hint);
        _changes.Children.Add(_grid);
        _nothing.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _content = new Variants(_changes, _nothing) { Margin = new Thickness(0, 10, 0, 0) };
        SetDock(_alertsPlace, Dock.Top);
        Children.Add(_alertsPlace);
        Children.Add(_content);
    }

    /// <param name="bins">Ustawienia Kosza dysków: ostrzeżenie o plikach, które znikną na stałe.</param>
    public void Show(SyncPlan plan, Func<string, RecycleBinSettings?>? bins = null)
    {
        var lines = SyncPreview.Describe(plan, bins);
        var alerts = lines.Where(l => l.Alert).Select(l => "• " + l.Text).ToList();
        var story = string.Join("\n", lines.Where(l => !l.Alert).Select(l => l.Text));
        // układ: miejsce na ostrzeżenia powstaje przed pokazaniem podglądu. Gdy już raz było („Usuń mimo to” zdejmuje
        // wstrzymanie w tym samym oknie), zostaje i mówi, co się zmieni, żeby kafelki i lista stały tam, gdzie stały.
        if (alerts.Count > 0) _alertsPlace.Visibility = Visibility.Visible; // układ: jak wyżej
        _alerts.Text = alerts.Count > 0 ? string.Join("\n", alerts) : story; // układ: stała wysokość, dłuższe się przewija
        if (alerts.Count > 0) _alerts.Foreground = AlertBrush;
        else _alerts.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _alertsPlace.ScrollToHome();
        _story.Text = story;

        var rows = SyncPreview.Sorted(SyncPreview.Rows(plan, bins));
        _filter = null;
        _view = CollectionViewSource.GetDefaultView(rows);
        _view.Filter = o => _filter == null || ((SyncPreviewRow)o).Change == _filter;
        _grid.ItemsSource = _view;
        // Wiersze są już ułożone: usuwanie na początku, w każdej grupie od najnowszych.
        foreach (var col in _grid.Columns) col.SortDirection = null;
        _actionCol.SortDirection = ListSortDirection.Ascending;

        int permanent = SyncRecycleCheck.Find(plan, bins).Count(g => g.Action.IsDelete);
        foreach (var t in _tiles)
        {
            if (t.Change == SyncChange.Delete) t.Label = SyncPreview.DeleteLabel(_versions, plan.Deletes, permanent);
            t.Count = SyncPreview.Count(rows, t.Change);
        }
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
        foreach (var t in _tiles) t.IsChecked = t.Change == _filter;
    }

    /// <summary>Rodzaj zmian z liczbą elementów. Wszystkie są zawsze na swoich miejscach, a te bez elementów wyszarzone.</summary>
    sealed class FilterTile : ToggleButton
    {
        readonly TextBlock _number = Steady.Line(new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center });
        readonly TextBlock _caption;
        public readonly SyncChange? Change;
        int _count;

        public FilterTile(string label, SyncChange? change, Action click)
        {
            Change = change;
            SetResourceReference(StyleProperty, typeof(ToggleButton));
            Steady.SameWidthDigits(_number);
            _caption = Steady.Line(new TextBlock { Text = label, FontSize = 12, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            HorizontalAlignment = HorizontalAlignment.Stretch;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Padding = new Thickness(6, 4, 6, 4);
            Margin = new Thickness(0, 0, 6, 0);
            Content = new StackPanel { Children = { _number, _caption } };
            Click += (_, _) => click();
            Checked += (_, _) => Paint();
            Unchecked += (_, _) => Paint();
            ToolTipService.SetShowOnDisabled(this, true);
        }

        public string Label { set => _caption.Text = value; }

        public int Count
        {
            set
            {
                _count = value;
                _number.Text = value.ToString("N0");
                IsEnabled = value > 0;
                System.Windows.Automation.AutomationProperties.SetName(this, $"{_caption.Text} ({value:N0})");
                ToolTip = value > 0 ? null : L.T("W tej synchronizacji nie ma takich elementów");
                Paint();
            }
        }

        /// <summary>Usuwanie jest czerwone, dopóki kafelek nie jest wybrany: wtedy ma już tło w kolorze głównym.</summary>
        void Paint()
        {
            bool red = _count > 0 && IsChecked != true && Change == SyncChange.Delete;
            foreach (var t in new[] { _number, _caption })
                if (red) t.Foreground = DeleteBrush;
                else t.ClearValue(TextBlock.ForegroundProperty);
            if (red) BorderBrush = DeleteBrush;
            else ClearValue(BorderBrushProperty);
        }
    }

    /// <summary>Element w Explorer3000 (okno synchronizacji nie blokuje programu). Element, którego jeszcze nie ma: jego folder.</summary>
    static void Reveal(string path) => MainWindow.Reveal(path);
}
