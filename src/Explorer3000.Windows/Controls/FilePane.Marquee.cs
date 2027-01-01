using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Zaznaczanie prostokątem (przytrzymanie LPM i przeciągnięcie), jak w Explorerze. Zaczyna się w pustym
/// miejscu pod listą albo na niezaznaczonym wierszu poza kolumną „Nazwa” (z nazwy przeciąga się pliki).
/// Z Ctrl dokłada do dotychczasowego zaznaczenia. Przy krawędzi lista przewija się sama.
/// </summary>
public partial class FilePane
{
    bool _marqueeCandidate;
    bool _marquee;
    double _marqueeAnchorX;
    /// <summary>Punkt początkowy w pikselach treści listy (od góry pierwszego wiersza) - nie zależy od przewinięcia.</summary>
    double _marqueeAnchorY;
    Point _marqueeLast;
    HashSet<object> _marqueeBase = new();
    DispatcherTimer? _marqueeTimer;

    /// <summary>Obszar wierszy (bez nagłówka kolumn) i jego przewijanie.</summary>
    (ScrollViewer Sv, FrameworkElement Rows)? RowsArea()
    {
        var sv = Visuals.FindChild<ScrollViewer>(Files);
        var rows = sv == null ? null : Visuals.FindChild<ScrollContentPresenter>(sv);
        return sv == null || rows == null ? null : (sv, rows);
    }

    // DataGrid przewija o całe wiersze (VerticalOffset = indeks pierwszego widocznego), a wiersze mają stałą wysokość.
    double RowHeightPx => double.IsNaN(Files.RowHeight) || Files.RowHeight <= 0 ? 26 : Files.RowHeight;

    double ContentY(double yInFiles)
    {
        if (RowsArea() is not var (sv, rows)) return yInFiles;
        double top = rows.TranslatePoint(new Point(0, 0), Files).Y;
        return sv.VerticalOffset * RowHeightPx + (yInFiles - top);
    }

    /// <summary>Czy wciśnięcie w tym miejscu może zacząć zaznaczanie prostokątem (a nie przeciąganie pliku).</summary>
    bool MarqueeStartsOn(DataGridRow row, DependencyObject? src)
    {
        if (row.IsSelected || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return false;
        var cell = Visuals.FindAncestor<DataGridCell>(src);
        return cell == null || cell.Column != Files.Columns[0];
    }

    void BeginMarquee(Point start)
    {
        _marqueeCandidate = false;
        _marquee = true;
        _marqueeAnchorX = start.X;
        _marqueeAnchorY = ContentY(start.Y);
        _marqueeBase = Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            ? new HashSet<object>(Files.SelectedItems.Cast<object>())
            : new HashSet<object>();
        Files.CaptureMouse();
        MarqueeRect.Visibility = Visibility.Visible; // układ: prostokąt zaznaczania na osobnej warstwie
        _marqueeTimer ??= CreateMarqueeTimer();
        _marqueeTimer.Start();
    }

    DispatcherTimer CreateMarqueeTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        t.Tick += (_, _) =>
        {
            if (!_marquee || RowsArea() is not var (sv, rows)) return;
            double top = rows.TranslatePoint(new Point(0, 0), Files).Y;
            double bottom = top + rows.ActualHeight;
            if (_marqueeLast.Y < top) sv.LineUp();
            else if (_marqueeLast.Y > bottom) sv.LineDown();
            else return;
            Dispatcher.InvokeAsync(() => UpdateMarquee(_marqueeLast), DispatcherPriority.Background);
        };
        return t;
    }

    void UpdateMarquee(Point pos)
    {
        if (!_marquee) return;
        _marqueeLast = pos;
        double rh = RowHeightPx;
        double cur = ContentY(pos.Y);
        double lo = Math.Min(cur, _marqueeAnchorY), hi = Math.Max(cur, _marqueeAnchorY);

        // Wiersze, które prostokąt przecina w pionie (wiersze zajmują całą szerokość).
        var desired = new HashSet<object>(_marqueeBase);
        int count = Files.Items.Count;
        if (count > 0 && hi > lo)
        {
            int first = Math.Max(0, (int)Math.Floor(Math.Max(0, lo) / rh));
            int last = Math.Min(count - 1, (int)Math.Floor((hi - 0.01) / rh));
            if (hi > 0)
                for (int i = first; i <= last; i++) desired.Add(Files.Items[i]);
        }
        Files.SetSelection(desired);

        // Prostokąt na nakładce (ten sam układ co lista), przycięty do obszaru wierszy.
        if (RowsArea() is var (_, rows))
        {
            double top = rows.TranslatePoint(new Point(0, 0), Files).Y;
            double bottom = top + rows.ActualHeight;
            double anchorView = Math.Clamp(_marqueeAnchorY - ContentY(top) + top, top, bottom);
            double y = Math.Clamp(pos.Y, top, bottom);
            double x = Math.Clamp(pos.X, 0, Files.ActualWidth);
            var a = Files.TranslatePoint(new Point(Math.Min(x, _marqueeAnchorX), Math.Min(y, anchorView)), MarqueeCanvas);
            Canvas.SetLeft(MarqueeRect, a.X);
            Canvas.SetTop(MarqueeRect, a.Y);
            MarqueeRect.Width = Math.Abs(x - _marqueeAnchorX); // układ: prostokąt zaznaczania na osobnej warstwie
            MarqueeRect.Height = Math.Abs(y - anchorView); // układ: prostokąt zaznaczania na osobnej warstwie
        }
    }

    void EndMarquee()
    {
        _marqueeCandidate = false;
        if (!_marquee) return;
        _marquee = false;
        _marqueeTimer?.Stop();
        MarqueeRect.Visibility = Visibility.Collapsed; // układ: prostokąt zaznaczania na osobnej warstwie
        MarqueeRect.Width = MarqueeRect.Height = 0; // układ: prostokąt zaznaczania na osobnej warstwie
        _marqueeBase = new HashSet<object>();
        if (Mouse.Captured == Files) Files.ReleaseMouseCapture();
        Files.Focus();
    }
}
