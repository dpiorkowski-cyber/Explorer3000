using System.ComponentModel;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Podgląd zmian przed synchronizacją: podsumowanie po ludzku, filtr (co zostanie skopiowane, zaktualizowane,
/// usunięte…) i lista jak w menedżerze plików z sortowaniem po kliknięciu w nagłówek.
/// </summary>
public sealed class SyncPreviewPanel : StackPanel
{
    static readonly IBrush DeleteBrush = new SolidColorBrush(Color.Parse("#E06C3C"));
    static readonly IBrush UpdateBrush = new SolidColorBrush(Color.Parse("#3F8FD8"));
    static readonly IBrush CopyBrush = new SolidColorBrush(Color.Parse("#12907F"));

    static readonly IValueConverter ChangeBrush = new FuncValueConverter<SyncChange, IBrush>(c => c switch
    {
        SyncChange.Delete => DeleteBrush,
        SyncChange.Update => UpdateBrush,
        SyncChange.Copy or SyncChange.Folder => CopyBrush,
        _ => Look.Alert,
    });

    readonly StackPanel _summary = new() { Spacing = 4 };
    readonly WrapPanel _filters = new();
    readonly DataGrid _grid;
    readonly GridSort _sort;
    readonly DataGridColumn _actionCol;
    DataGridCollectionView? _view;
    SyncChange? _filter;

    public SyncPreviewPanel()
    {
        Spacing = 10;
        _grid = new DataGrid
        {
            Height = 340,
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
                t.Bind(TextBlock.ForegroundProperty, new Binding(nameof(SyncPreviewRow.Change)) { Converter = ChangeBrush });
                return t;
            }, supportsRecycling: true),
        });
        _sort.Add(_actionCol, "Akcja", nameof(SyncPreviewRow.Order));
        DataGridTextColumn Col(string header, string binding, string sort, DataGridLength width, bool desc = false)
        {
            var col = new DataGridTextColumn { Binding = new Binding(binding), Width = width };
            _sort.Add(col, header, sort, desc);
            return col;
        }
        _grid.Columns.Add(Col("Nazwa", nameof(SyncPreviewRow.Name), nameof(SyncPreviewRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star)));
        _grid.Columns.Add(Col("Folder", nameof(SyncPreviewRow.Folder), nameof(SyncPreviewRow.Folder), new DataGridLength(1, DataGridLengthUnitType.Star)));
        _grid.Columns.Add(Col("Rozmiar", nameof(SyncPreviewRow.SizeText), nameof(SyncPreviewRow.Bytes), new DataGridLength(95)));
        _grid.Columns.Add(Col("Data modyfikacji", nameof(SyncPreviewRow.ModifiedText), nameof(SyncPreviewRow.Modified), new DataGridLength(140)));
        _grid.LoadingRow += (_, e) => ToolTip.SetTip(e.Row, (e.Row.DataContext as SyncPreviewRow)?.Tooltip);
        _grid.DoubleTapped += (_, _) =>
        {
            if (_grid.SelectedItem is SyncPreviewRow row) Reveal(row.Target);
        };

        Children.Add(_summary);
        Children.Add(_filters);
        Children.Add(_grid);
        Children.Add(Look.Text("Kliknij nagłówek, żeby posortować. Dwuklik pokazuje element w Explorer3000.", 12, muted: true));
    }

    public void Show(SyncPlan plan)
    {
        _summary.Children.Clear();
        foreach (var line in SyncPreview.Describe(plan))
        {
            var t = Look.Text("• " + line, 13.5);
            if (line.StartsWith("Wstrzymano") || line.Contains("konflikt") || line.StartsWith("Nie udało")) t.Foreground = Look.Alert;
            _summary.Children.Add(t);
        }

        var rows = SyncPreview.Rows(plan)
            .OrderBy(r => r.Order).ThenBy(r => r.Folder, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _filter = null;
        _view = new DataGridCollectionView(rows) { Filter = o => _filter == null || ((SyncPreviewRow)o).Change == _filter };
        _grid.ItemsSource = _view;
        _sort.Set(_actionCol, descending: false, markOnly: true); // wiersze już ułożone: akcja, folder, nazwa
        _grid.IsVisible = rows.Count > 0;

        _filters.Children.Clear();
        var buttons = new List<ToggleButton>();
        foreach (var (change, label) in SyncPreview.Filters)
        {
            int n = SyncPreview.Count(rows, change);
            if (change != null && n == 0) continue;
            var b = new ToggleButton { Content = $"{label} ({n:N0})", Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 4), IsChecked = change == null };
            b.Click += (_, _) =>
            {
                foreach (var other in buttons) other.IsChecked = other == b;
                _filter = change;
                _view?.Refresh();
            };
            buttons.Add(b);
            _filters.Children.Add(b);
        }
        _filters.IsVisible = rows.Count > 0;
    }

    /// <summary>Element w Explorer3000 (okno synchronizacji nie blokuje programu). Element, którego jeszcze nie ma: jego folder.</summary>
    static void Reveal(string path) => MainWindow.Reveal(path);
}
