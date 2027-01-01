using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Controls;

/// <summary>Wiersz „podpis, wartość, Kopiuj”: miejsce ma od początku, wartość dochodzi po uruchomieniu. Linux: <c>CopyRow</c>.</summary>
sealed class CopyRow
{
    /// <summary>Kolumny dla wierszy; <paramref name="extra"/> = miejsce na przycisk za „Kopiuj” („Pokaż”, inne adresy).</summary>
    public static Grid Grid(double label, bool extra = false)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(label) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < (extra ? 2 : 1); i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return grid;
    }

    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    readonly TextBox _box = new() { IsReadOnly = true, BorderThickness = new Thickness(0), FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Button _copy;
    string? _value;

    public CopyRow(Grid grid, string label, int lines = 1, FrameworkElement? extra = null)
    {
        int r = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _copy = Pieces.CopyButton(() => _value ?? "");
        _box.Height = lines > 1 ? 56 : 34;
        _box.MinHeight = 0;
        _box.Margin = new Thickness(0, 2, 6, 2);
        _box.AcceptsReturn = lines > 1; // jeden adres w linii
        if (lines > 1) (_box.TextWrapping, _box.VerticalContentAlignment, _box.VerticalScrollBarVisibility) = (TextWrapping.Wrap, VerticalAlignment.Top, ScrollBarVisibility.Auto);
        var name = Pieces.Text(label, 13, muted: true);
        name.VerticalAlignment = _box.VerticalAlignment = _copy.VerticalAlignment = VerticalAlignment.Center;
        FrameworkElement[] cells = extra == null ? [name, _box, _copy] : [name, _box, _copy, extra];
        for (int c = 0; c < cells.Length; c++)
        {
            System.Windows.Controls.Grid.SetRow(cells[c], r);
            System.Windows.Controls.Grid.SetColumn(cells[c], c);
            grid.Children.Add(cells[c]); // układ: przy budowaniu okna albo po zmianie sposobu udostępnienia
        }
    }

    /// <param name="value">To, co się kopiuje; null = nie ma czego.</param>
    /// <param name="shown">Napis zamiast wartości: kropki hasła albo powód, dla którego jej nie ma.</param>
    public void Set(string? value, string? shown = null, string? why = null)
    {
        _value = value;
        _box.Text = shown ?? value ?? ""; // układ: pole ma stałą wysokość i szerokość, dłuższy tekst przewija się w środku
        if (value != null) _box.FontFamily = Mono;
        else _box.ClearValue(System.Windows.Controls.Control.FontFamilyProperty);
        Pieces.Enable(_copy, value != null, why ?? L.T("Nie ma jeszcze czego skopiować."));
    }
}
