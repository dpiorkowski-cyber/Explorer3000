using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Podziałka między panelami obszaru (jak w wersji Windows). Zastępuje GridSplitter, który przy kilku kolumnach
/// (wierszach) "gwiazdkowych" z minimum potrafił przestawić cały układ i uciec od kursora. Przesunięcie liczone
/// od miejsca chwycenia, dwa sąsiednie panele z poszanowaniem minimum, reszta bez zmian (gwiazdki = piksele).
/// </summary>
public sealed class PaneSplitter : Border
{
    readonly Grid _grid;
    readonly bool _columns;
    readonly int _before, _after;
    Point _start;
    double[]? _sizes;

    public event Action? DragCompleted;

    public PaneSplitter(Grid grid, bool columns, int before, int after)
    {
        _grid = grid;
        _columns = columns;
        _before = before;
        _after = after;
        Background = Brushes.Transparent;
        Cursor = new Cursor(columns ? StandardCursorType.SizeWestEast : StandardCursorType.SizeNorthSouth);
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

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _start = e.GetPosition(_grid);
        _sizes = Enumerable.Range(0, Count).Select(Actual).ToArray();
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_sizes == null) return;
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

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_sizes == null) return;
        e.Pointer.Capture(null);
        Finish();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Finish();
    }

    void Finish()
    {
        if (_sizes == null) return;
        _sizes = null;
        DragCompleted?.Invoke();
    }
}
