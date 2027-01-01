using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;

namespace Explorer3000.Linux.Ui;

/// <summary>Kolumny list w oknach narzędzi: stała szerokość albo część wolnego miejsca, a za długi tekst ma wielokropek.</summary>
static class GridCells
{
    /// <param name="right">Do prawej, cyfry równej szerokości: rozmiary i liczby.</param>
    /// <param name="path">Ścieżka: skrócona w środku, żeby było widać nazwę pliku.</param>
    /// <param name="more">Dodatkowe powiązania komórki (kolor, pogrubienie).</param>
    public static DataGridTemplateColumn Text(string binding, DataGridLength width, bool right = false, bool path = false, Action<TextBlock>? more = null) => new()
    {
        Width = width,
        CellTemplate = new FuncDataTemplate<object>((_, _) =>
        {
            var t = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = path ? TextTrimming.PathSegmentEllipsis : TextTrimming.CharacterEllipsis,
                Margin = right ? new Thickness(6, 0, 12, 0) : new Thickness(6, 0),
                HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            };
            if (right) Steady.SameWidthDigits(t);
            t.Bind(TextBlock.TextProperty, new Binding(binding) { Mode = BindingMode.OneWay });
            more?.Invoke(t);
            return t;
        }, supportsRecycling: true),
    };

    public static DataGridTemplateColumn Text(string header, string binding, double width, bool right = false, bool path = false, Action<TextBlock>? more = null)
    {
        var column = Text(binding, new DataGridLength(width), right, path, more);
        column.Header = header;
        return column;
    }

    /// <summary>Kolor tekstu od wartości; w zaznaczonym wierszu zwykły, bo zielony napis ginie na zielonym zaznaczeniu.</summary>
    public static void Colored(TextBlock text, string binding, Func<object?, IBrush> color) => text.Bind(TextBlock.ForegroundProperty, new MultiBinding
    {
        Bindings =
        {
            new Binding(binding) { Mode = BindingMode.OneWay },
            Selected(typeof(DataGridRow), nameof(DataGridRow.IsSelected)),
        },
        Converter = new FuncMultiValueConverter<object?, IBrush>(v => v.ToList() is [var value, not true] ? color(value) : Look.TextColor),
    });

    /// <summary>Stały kolor odnośnika albo dopisku w wierszu tabeli; w zaznaczonym wierszu zwykły, z tego samego powodu.</summary>
    public static void Colored(TemplatedControl control, IBrush color) => control.Bind(TemplatedControl.ForegroundProperty, Unselected(typeof(DataGridRow), nameof(DataGridRow.IsSelected), color));

    /// <summary>To samo na zwykłej liście (<see cref="Pieces.Rows"/>).</summary>
    public static void ColoredInList(TextBlock text, IBrush color) => text.Bind(TextBlock.ForegroundProperty, Unselected(typeof(ListBoxItem), nameof(ListBoxItem.IsSelected), color));

    static Binding Selected(Type row, string property) => new(property) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = row } };

    static Binding Unselected(Type row, string property, IBrush color)
    {
        var binding = Selected(row, property);
        binding.Converter = new FuncValueConverter<bool, IBrush>(selected => selected ? Look.TextColor : color);
        binding.FallbackValue = color;
        return binding;
    }

    /// <summary>Część wolnego miejsca.</summary>
    public static DataGridLength Star(double share = 1) => new(share, DataGridLengthUnitType.Star);

    /// <summary>Dymek całego wiersza: pełna treść, której w kolumnach może nie być widać.</summary>
    public static void RowTips(DataGrid grid, Func<object, string?> tip) => grid.LoadingRow += (_, e) => ToolTip.SetTip(e.Row, e.Row.DataContext is { } row ? tip(row) : null);
}
