using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Explorer3000.Services;

namespace Explorer3000.Dialogs;

/// <summary>Lista z kolumnami w nowszych oknach: wygląd jak lista plików, kolumny z tekstem i sortowaniem.</summary>
static class GridParts
{
    public static DataGrid Create(DataGridSelectionMode selection = DataGridSelectionMode.Single)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserSortColumns = true,
            CanUserResizeColumns = true,
            CanUserReorderColumns = false,
            CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.None,
            SelectionMode = selection,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            RowHeight = 28,
            EnableRowVirtualization = true,
            Background = Brushes.Transparent,
            RowStyle = (Style)Application.Current.FindResource("E3GridRowStyle"),
            CellStyle = (Style)Application.Current.FindResource("E3GridCellStyle"),
        };
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        return grid;
    }

    /// <param name="width">Zero: reszta szerokości.</param>
    /// <param name="sort">Pole, po którym sortuje nagłówek; null: ta kolumna nie sortuje.</param>
    public static DataGridTextColumn Text(string header, string property, double width, string? sort = null, bool right = false, Action<Style>? more = null)
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, right ? HorizontalAlignment.Right : HorizontalAlignment.Left));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        if (right) style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 14, 0)));
        more?.Invoke(style);
        var column = new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(property) { Mode = BindingMode.OneWay },
            Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star),
            ElementStyle = style,
            CanUserSort = sort != null,
        };
        if (sort == null) return column;
        column.SortMemberPath = sort;
        column.HeaderTemplate = (DataTemplate)Application.Current.FindResource("SortHeaderTemplate");
        return column;
    }

    /// <summary>Wiersz pod kursorem; null poza wierszami (nagłówek, pasek przewijania).</summary>
    public static T? RowAt<T>(object source) where T : class =>
        source is DependencyObject at ? Visuals.FindAncestor<DataGridRow>(at)?.Item as T : null;
}
