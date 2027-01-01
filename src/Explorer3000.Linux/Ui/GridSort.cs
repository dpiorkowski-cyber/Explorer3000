using System.ComponentModel;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Sortowanie listy po kliknięciu w nagłówek, oznaczone jak w liście plików: sortowana kolumna w kolorze akcentu,
/// pogrubiona, ze strzałką ▲/▼ (osobny element, żeby w wąskiej kolumnie obcinała się nazwa, a nie strzałka).
/// Używane w podglądzie synchronizacji i w historii.
/// </summary>
public sealed class GridSort
{
    readonly Dictionary<DataGridColumn, (string Header, string Path, bool NaturalDescending)> _cols = new();
    readonly Func<DataGridCollectionView?> _view;
    DataGridColumn? _col;
    bool _desc;

    public GridSort(DataGrid grid, Func<DataGridCollectionView?> view)
    {
        _view = view;
        grid.Sorting += (_, e) =>
        {
            e.Handled = true;
            if (!_cols.TryGetValue(e.Column, out var c)) return;
            if (_col == e.Column) _desc = !_desc;
            else
            {
                _col = e.Column;
                _desc = c.NaturalDescending;
            }
            Apply();
        };
    }

    /// <param name="naturalDescending">Pierwsze kliknięcie sortuje malejąco (daty i rozmiary od największych).</param>
    public void Add(DataGridColumn col, string header, string path, bool naturalDescending = false)
    {
        _cols[col] = (header, path, naturalDescending);
        col.CanUserSort = true;
        col.Header = header;
    }

    /// <summary>Ustawia sortowanie. Z <paramref name="markOnly"/> tylko oznacza nagłówek (dane są już ułożone w tej kolejności).</summary>
    public void Set(DataGridColumn col, bool descending, bool markOnly = false)
    {
        _col = col;
        _desc = descending;
        if (markOnly) UpdateHeaders();
        else Apply();
    }

    public void Apply()
    {
        UpdateHeaders();
        if (_view() is not { } view || _col == null) return;
        view.SortDescriptions.Clear();
        view.SortDescriptions.Add(DataGridSortDescription.FromPath(_cols[_col].Path, _desc ? ListSortDirection.Descending : ListSortDirection.Ascending));
    }

    void UpdateHeaders()
    {
        foreach (var (col, c) in _cols)
        {
            col.Header = col == _col ? Marked(c.Header, _desc) : c.Header;
        }
    }

    /// <summary>
    /// Nagłówek kolumny, po której sortujemy: kolor akcentu, pogrubienie i strzałka. Strzałka osobno, żeby w wąskiej
    /// kolumnie skracała się nazwa, a nie strzałka.
    /// </summary>
    public static Control Marked(string header, bool descending)
    {
        var arrow = new TextBlock { Text = descending ? "▼" : "▲", FontSize = 9, Foreground = Look.AccentText, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(arrow, Dock.Right);
        return new DockPanel
        {
            Children =
            {
                arrow,
                new TextBlock { Text = header, Foreground = Look.AccentText, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }
}
