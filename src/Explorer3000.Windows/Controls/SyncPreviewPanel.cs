using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Services.Sync;

namespace Explorer3000.Controls;

/// <summary>
/// Podgląd zmian przed synchronizacją: podsumowanie po ludzku, filtr (co zostanie skopiowane, zaktualizowane,
/// usunięte…) i lista jak w eksploratorze z sortowaniem po kliknięciu w nagłówek.
/// </summary>
public sealed class SyncPreviewPanel : StackPanel
{
    static readonly Brush DeleteBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x3C));
    static readonly Brush UpdateBrush = new SolidColorBrush(Color.FromRgb(0x3F, 0x8F, 0xD8));
    static readonly Brush CopyBrush = new SolidColorBrush(Color.FromRgb(0x12, 0x90, 0x7F));
    static readonly Brush AlertBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x82, 0x2B));

    readonly StackPanel _summary = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly WrapPanel _filters = new() { Margin = new Thickness(0, 12, 0, 0) };
    readonly DataGrid _grid;
    ICollectionView? _view;
    SyncChange? _filter;

    public SyncPreviewPanel()
    {
        _grid = new DataGrid
        {
            Height = 340,
            Margin = new Thickness(0, 8, 0, 0),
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
        };
        VirtualizingPanel.SetIsVirtualizing(_grid, true);
        VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);

        var actionStyle = new Style(typeof(TextBlock));
        actionStyle.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        actionStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        foreach (var (change, brush) in new[] { (SyncChange.Delete, DeleteBrush), (SyncChange.Update, UpdateBrush), (SyncChange.Copy, CopyBrush), (SyncChange.Folder, CopyBrush), (SyncChange.Conflict, AlertBrush), (SyncChange.Error, AlertBrush) })
        {
            var t = new DataTrigger { Binding = new Binding(nameof(SyncPreviewRow.Change)), Value = change };
            t.Setters.Add(new Setter(TextBlock.ForegroundProperty, brush));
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
        _grid.Columns.Add(Col("Akcja", nameof(SyncPreviewRow.Action), nameof(SyncPreviewRow.Order), new DataGridLength(130), actionStyle));
        _grid.Columns.Add(Col("Nazwa", nameof(SyncPreviewRow.Name), nameof(SyncPreviewRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star), plain));
        _grid.Columns.Add(Col("Folder", nameof(SyncPreviewRow.Folder), nameof(SyncPreviewRow.Folder), new DataGridLength(1, DataGridLengthUnitType.Star), plain));
        _grid.Columns.Add(Col("Rozmiar", nameof(SyncPreviewRow.SizeText), nameof(SyncPreviewRow.Bytes), new DataGridLength(90), right));
        _grid.Columns.Add(Col("Data modyfikacji", nameof(SyncPreviewRow.ModifiedText), nameof(SyncPreviewRow.Modified), new DataGridLength(130), plain));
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

        var hint = new TextBlock
        {
            Text = "Kliknij nagłówek, żeby posortować. Dwuklik pokazuje element w Explorer3000.",
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");

        Children.Add(_summary);
        Children.Add(_filters);
        Children.Add(_grid);
        Children.Add(hint);
    }

    public void Show(SyncPlan plan)
    {
        _summary.Children.Clear();
        foreach (var line in SyncPreview.Describe(plan))
        {
            var t = new TextBlock { Text = "• " + line, TextWrapping = TextWrapping.Wrap, FontSize = 13.5, Margin = new Thickness(0, 2, 0, 2) };
            if (line.StartsWith("Wstrzymano") || line.Contains("konflikt") || line.StartsWith("Nie udało"))
                t.Foreground = AlertBrush;
            else
                t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _summary.Children.Add(t);
        }

        var rows = SyncPreview.Rows(plan);
        _view = CollectionViewSource.GetDefaultView(rows);
        _view.Filter = o => _filter == null || ((SyncPreviewRow)o).Change == _filter;
        _grid.ItemsSource = _view;
        // Sortowanie po podpięciu: DataGrid czyści je przy zmianie źródła.
        _view.SortDescriptions.Clear();
        _view.SortDescriptions.Add(new SortDescription(nameof(SyncPreviewRow.Order), ListSortDirection.Ascending));
        _view.SortDescriptions.Add(new SortDescription(nameof(SyncPreviewRow.Folder), ListSortDirection.Ascending));
        _view.SortDescriptions.Add(new SortDescription(nameof(SyncPreviewRow.Name), ListSortDirection.Ascending));
        foreach (var col in _grid.Columns) col.SortDirection = null;
        _grid.Columns[0].SortDirection = ListSortDirection.Ascending; // domyślnie według akcji
        _grid.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _filter = null;
        _filters.Children.Clear();
        var buttons = new List<ToggleButton>();
        foreach (var (change, label) in SyncPreview.Filters)
        {
            int n = SyncPreview.Count(rows, change);
            if (change != null && n == 0) continue;
            var b = new ToggleButton { Content = $"{label} ({n:N0})", Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4, 10, 4), IsChecked = change == null };
            b.Click += (_, _) =>
            {
                foreach (var other in buttons) other.IsChecked = other == b;
                _filter = change;
                _view?.Refresh();
            };
            buttons.Add(b);
            _filters.Children.Add(b);
        }
        _filters.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Element w Explorer3000 (okno synchronizacji nie blokuje programu). Element, którego jeszcze nie ma: jego folder.</summary>
    static void Reveal(string path) => MainWindow.Reveal(path);
}
