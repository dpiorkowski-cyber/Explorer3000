using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Explorer3000.Controls;

/// <summary>
/// Podziałka, która zmienia szerokość jednej kolumny o stałej szerokości (pasek ulubionych po prawej), a resztę
/// miejsca bierze kolumna „gwiazdkowa” z panelami. GridSplitter zmieniał tu sąsiednią kolumnę podglądu: ukryty
/// podgląd ma 0 px, więc przy przeciąganiu w prawo rósł i wypychał panele w lewo poza okno.
/// </summary>
public sealed class EdgeSplitter : Border
{
    Point _start;
    double _startWidth;
    bool _dragging;

    /// <summary>Zmieniana kolumna.</summary>
    public ColumnDefinition? Target { get; set; }

    /// <summary>Kolumna leży po prawej stronie podziałki (przeciąganie w lewo ją poszerza).</summary>
    public bool TargetOnRight { get; set; } = true;

    public double MinTargetWidth { get; set; } = 150;
    public double MaxTargetWidth { get; set; } = 600;

    /// <summary>Ile miejsca musi zostać dla reszty (paneli) w siatce, która zawiera kolumnę.</summary>
    public double MinRest { get; set; } = 300;

    public event Action? DragCompleted;

    public EdgeSplitter()
    {
        Background = Brushes.Transparent;
        Cursor = Cursors.SizeWE;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Target == null || Parent is not Grid grid) return;
        _start = e.GetPosition(grid);
        _startWidth = Target.ActualWidth;
        _dragging = true;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || Target == null || Parent is not Grid grid) return;
        double delta = e.GetPosition(grid).X - _start.X;
        double width = _startWidth + (TargetOnRight ? -delta : delta);
        // Reszta siatki (panele) nie może zejść poniżej MinRest.
        double others = grid.ColumnDefinitions.Where(c => !ReferenceEquals(c, Target)).Sum(c => c.Width.IsStar ? 0 : c.ActualWidth);
        double max = Math.Min(MaxTargetWidth, Math.Max(MinTargetWidth, grid.ActualWidth - others - MinRest));
        Target.Width = new GridLength(Math.Clamp(width, MinTargetWidth, max));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_dragging) return;
        _dragging = false;
        DragCompleted?.Invoke();
    }
}
