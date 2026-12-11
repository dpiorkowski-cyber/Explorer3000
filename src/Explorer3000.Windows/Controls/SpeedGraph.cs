using System.Windows;
using System.Windows.Media;

namespace Explorer3000.Controls;

/// <summary>Wykres prędkości (pole pod linią), jak w oknie postępu FreeFileSync. Skala dopasowuje się do maksimum.</summary>
public sealed class SpeedGraph : FrameworkElement
{
    IReadOnlyList<double> _values = Array.Empty<double>();
    Brush _line = Brushes.SeaGreen;
    Brush _fill = Brushes.Transparent;
    static readonly Brush Back = new SolidColorBrush(Color.FromArgb(0x14, 0x80, 0x80, 0x80));
    static readonly Pen Grid = new(new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), 1);

    public SpeedGraph() => SnapsToDevicePixels = true;

    public Color Color
    {
        set
        {
            _line = new SolidColorBrush(value);
            _fill = new SolidColorBrush(Color.FromArgb(0x55, value.R, value.G, value.B));
            InvalidateVisual();
        }
    }

    public void SetValues(IReadOnlyList<double> values)
    {
        _values = values.ToArray();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRoundedRectangle(Back, null, new Rect(0, 0, w, h), 4, 4);
        for (int i = 1; i < 4; i++) dc.DrawLine(Grid, new Point(0, Math.Round(h * i / 4) + 0.5), new Point(w, Math.Round(h * i / 4) + 0.5));
        if (_values.Count < 2) return;

        double max = _values.Max();
        if (max <= 0) return;
        max *= 1.15;
        double step = w / (_values.Count - 1);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(0, h), true, true);
            for (int i = 0; i < _values.Count; i++) g.LineTo(new Point(i * step, h - _values[i] / max * h), true, true);
            g.LineTo(new Point(w, h), false, false);
        }
        geo.Freeze();
        dc.DrawGeometry(_fill, null, geo);

        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(new Point(0, h - _values[0] / max * h), false, false);
            for (int i = 1; i < _values.Count; i++) g.LineTo(new Point(i * step, h - _values[i] / max * h), true, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, new Pen(_line, 1.5), line);
    }
}
