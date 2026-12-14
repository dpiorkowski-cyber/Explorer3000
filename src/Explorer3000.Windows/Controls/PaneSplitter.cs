using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Explorer3000.Controls;

/// <summary>
/// Podziałka między panelami obszaru. Zastępuje GridSplitter, który przy kilku kolumnach (wierszach) "gwiazdkowych"
/// z minimum skakał: po dojściu kolumny do minimum układ przestawiał się sam, a podziałka uciekała od kursora.
/// Tu przesunięcie liczone jest od miejsca chwycenia, dwa sąsiednie panele dostają nowe rozmiary z poszanowaniem
/// minimum, a wszystkie pozostałe zostają dokładnie takie, jakie były (gwiazdki = rozmiary w pikselach).
/// </summary>
public sealed class PaneSplitter : Border
{
    readonly Grid _grid;
    readonly bool _columns;
    readonly int _before, _after; // indeksy definicji paneli w Grid (sąsiadujące z podziałką)
    Point _start;
    double[]? _sizes;

    /// <summary>Koniec przeciągania (zapis rozmiarów).</summary>
    public event Action? DragCompleted;

    public PaneSplitter(Grid grid, bool columns, int before, int after)
    {
        _grid = grid;
        _columns = columns;
        _before = before;
        _after = after;
        Background = Brushes.Transparent;
        Cursor = columns ? Cursors.SizeWE : Cursors.SizeNS;
        Focusable = false;
    }

    int Count => _columns ? _grid.ColumnDefinitions.Count : _grid.RowDefinitions.Count;
    bool IsStar(int i) => _columns ? _grid.ColumnDefinitions[i].Width.IsStar : _grid.RowDefinitions[i].Height.IsStar;
    double Actual(int i) => _columns ? _grid.ColumnDefinitions[i].ActualWidth : _grid.RowDefinitions[i].ActualHeight;
    double Min(int i) => _columns ? _grid.ColumnDefinitions[i].MinWidth : _grid.RowDefinitions[i].MinHeight;

    void Set(int i, double size)
    {
        var len = new GridLength(Math.Max(size, 0.0001), GridUnitType.Star);
        if (_columns) _grid.ColumnDefinitions[i].Width = len;
        else _grid.RowDefinitions[i].Height = len;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _start = e.GetPosition(_grid);
        _sizes = Enumerable.Range(0, Count).Select(Actual).ToArray();
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_sizes == null || !IsMouseCaptured) return;
        var p = e.GetPosition(_grid);
        double delta = _columns ? p.X - _start.X : p.Y - _start.Y;
        double a = _sizes[_before], b = _sizes[_after];
        double minA = Math.Min(Min(_before), a), minB = Math.Min(Min(_after), b);
        delta = Math.Clamp(delta, minA - a, b - minB);
        for (int i = 0; i < _sizes.Length; i++)
        {
            if (!IsStar(i)) continue;
            Set(i, i == _before ? a + delta : i == _after ? b - delta : _sizes[i]);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_sizes == null) return;
        _sizes = null;
        DragCompleted?.Invoke();
    }
}
