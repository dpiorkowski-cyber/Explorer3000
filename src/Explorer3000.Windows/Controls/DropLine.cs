using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Explorer3000.Controls;

/// <summary>
/// Miejsce upuszczenia: kreska nad (1) albo pod (2) wierszem i ramka (3) rysują się na wierzchu, więc wiersz nie zmienia
/// wielkości ani miejsca. 0 = nic. Linux: <c>Sidebar.DropLine</c>.
/// </summary>
static class DropLine
{
    public static void Show(FrameworkElement over, int mode)
    {
        if (AdornerLayer.GetAdornerLayer(over) is not { } layer) return;
        var mine = layer.GetAdorners(over)?.OfType<Mark>().FirstOrDefault();
        if (mine?.Mode == mode) return;
        if (mine != null) layer.Remove(mine);
        if (mode != 0) layer.Add(new Mark(over, mode));
    }

    sealed class Mark : Adorner
    {
        public int Mode { get; }

        public Mark(FrameworkElement over, int mode) : base(over)
        {
            Mode = mode;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            var brush = (Brush)((FrameworkElement)AdornedElement).FindResource("E3AccentTextBrush");
            if (Mode == 3) dc.DrawRoundedRectangle(null, new Pen(brush, 1), new Rect(0.5, 0.5, Math.Max(0, size.Width - 1), Math.Max(0, size.Height - 1)), 5, 5);
            else dc.DrawRectangle(brush, null, new Rect(0, Mode == 1 ? 0 : size.Height - 2, size.Width, 2));
        }
    }
}
