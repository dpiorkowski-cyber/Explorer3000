using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Podziałka zmieniająca szerokość jednej kolumny o stałej szerokości (pasek ulubionych po prawej), jak w wersji
/// Windows. GridSplitter brał tu sąsiednią kolumnę podglądu, a ukryty podgląd ma 0 px - przeciąganie nic nie robiło.
/// </summary>
public sealed class EdgeSplitter : Border
{
    Point _start;
    double _startWidth;
    bool _dragging;

    public ColumnDefinition? Target { get; set; }
    public bool TargetOnRight { get; set; } = true;
    public double MinTargetWidth { get; set; } = 150;
    public double MaxTargetWidth { get; set; } = 600;
    /// <summary>Ile miejsca musi zostać dla paneli.</summary>
    public double MinRest { get; set; } = 300;

    public event Action? DragCompleted;

    public EdgeSplitter()
    {
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Target == null || Parent is not Grid grid || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _start = e.GetPosition(grid);
        _startWidth = Target.ActualWidth;
        _dragging = true;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging || Target == null || Parent is not Grid grid) return;
        double delta = e.GetPosition(grid).X - _start.X;
        double width = _startWidth + (TargetOnRight ? -delta : delta);
        double others = grid.ColumnDefinitions.Where(c => !ReferenceEquals(c, Target)).Sum(c => c.Width.IsStar ? 0 : c.ActualWidth);
        double max = Math.Min(MaxTargetWidth, Math.Max(MinTargetWidth, grid.Bounds.Width - others - MinRest));
        Target.Width = new GridLength(Math.Clamp(width, MinTargetWidth, max));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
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
        if (!_dragging) return;
        _dragging = false;
        DragCompleted?.Invoke();
    }
}
