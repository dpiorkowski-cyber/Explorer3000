using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Explorer3000.Models;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Zaznaczanie prostokątem (przytrzymanie LPM i przeciągnięcie), jak w menedżerach plików. Zaczyna się w pustym
/// miejscu pod listą albo na niezaznaczonym wierszu poza kolumną „Nazwa” (z nazwy przeciąga się pliki).
/// Z Ctrl dokłada do dotychczasowego zaznaczenia. Przy krawędzi lista przewija się sama.
/// </summary>
public sealed partial class FilePane
{
    bool _marqueeCandidate;
    bool _marquee;
    double _marqueeAnchorX;
    /// <summary>Punkt początkowy w pikselach treści listy (od góry pierwszego wiersza) - nie zależy od przewinięcia.</summary>
    double _marqueeAnchorY;
    Point _marqueeLast;
    HashSet<FileItem> _marqueeBase = new();
    DispatcherTimer? _marqueeTimer;
    Border? _marqueeRect;

    Border MarqueeRect => _marqueeRect ??= CreateMarqueeRect();

    Border CreateMarqueeRect()
    {
        var r = new Border { BorderBrush = Look.AccentText, BorderThickness = new Thickness(1), Background = Look.AccentSoft, IsVisible = false };
        _overlay.Children.Insert(0, r); // układ: prostokąt zaznaczania na osobnej warstwie
        return r;
    }

    double RowHeightPx => double.IsNaN(_grid.RowHeight) || _grid.RowHeight <= 0 ? 28 : _grid.RowHeight;

    /// <summary>Obszar wierszy (bez nagłówka kolumn) w układzie listy.</summary>
    Rect RowsBounds()
    {
        var presenter = _grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault();
        if (presenter == null) return new Rect(_grid.Bounds.Size);
        var top = presenter.TranslatePoint(new Point(0, 0), _grid) ?? new Point(0, 0);
        return new Rect(top, presenter.Bounds.Size);
    }

    /// <summary>Pozycja w pikselach treści: liczona od dowolnego widocznego wiersza (indeks × wysokość wiersza).</summary>
    double ContentY(double yInGrid)
    {
        foreach (var row in _grid.GetVisualDescendants().OfType<DataGridRow>())
        {
            if (!row.IsVisible || row.DataContext is not FileItem item) continue;
            int index = _shown.IndexOf(item);
            var top = row.TranslatePoint(new Point(0, 0), _grid);
            if (index < 0 || top == null) continue;
            return index * RowHeightPx + (yInGrid - top.Value.Y);
        }
        return yInGrid - RowsBounds().Top; // pusta lista
    }

    bool MarqueeStartsOn(FileItem item, Visual? source, KeyModifiers mods)
    {
        if (_grid.SelectedItems.Contains(item) || mods.HasFlag(KeyModifiers.Shift)) return false;
        var cell = source?.FindAncestorOfType<DataGridCell>(includeSelf: true);
        if (cell == null) return true;
        var nameCell = cell.FindAncestorOfType<DataGridRow>()?.GetVisualDescendants().OfType<DataGridCell>()
            .Where(c => c.IsVisible).OrderBy(c => c.TranslatePoint(new Point(0, 0), _grid)?.X ?? 0).FirstOrDefault();
        return cell != nameCell; // pierwsza kolumna to „Nazwa”
    }

    void BeginMarquee(Point start, KeyModifiers mods)
    {
        _marqueeCandidate = false;
        _marquee = true;
        _marqueeAnchorX = start.X;
        _marqueeAnchorY = ContentY(start.Y);
        _marqueeBase = mods.HasFlag(KeyModifiers.Control)
            ? new HashSet<FileItem>(_grid.SelectedItems.OfType<FileItem>())
            : new HashSet<FileItem>();
        MarqueeRect.IsVisible = true; // układ: prostokąt zaznaczania na osobnej warstwie
        if (_marqueeTimer == null)
        {
            _marqueeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _marqueeTimer.Tick += (_, _) => AutoScroll();
        }
        _marqueeTimer.Start();
    }

    void AutoScroll()
    {
        if (!_marquee || _shown.Count == 0) return;
        var area = RowsBounds();
        int target;
        if (_marqueeLast.Y < area.Top) target = (int)Math.Floor(ContentY(area.Top) / RowHeightPx) - 1;
        else if (_marqueeLast.Y > area.Bottom) target = (int)Math.Floor(ContentY(area.Bottom) / RowHeightPx) + 1;
        else return;
        if (target < 0 || target >= _shown.Count) return;
        _grid.ScrollIntoView(_shown[target], null);
        Dispatcher.UIThread.Post(() => UpdateMarquee(_marqueeLast), DispatcherPriority.Background);
    }

    void UpdateMarquee(Point pos)
    {
        if (!_marquee) return;
        _marqueeLast = pos;
        double rh = RowHeightPx;
        double cur = ContentY(pos.Y);
        double lo = Math.Min(cur, _marqueeAnchorY), hi = Math.Max(cur, _marqueeAnchorY);

        var desired = new HashSet<FileItem>(_marqueeBase);
        if (_shown.Count > 0 && hi > lo && hi > 0)
        {
            int first = Math.Max(0, (int)Math.Floor(Math.Max(0, lo) / rh));
            int last = Math.Min(_shown.Count - 1, (int)Math.Floor((hi - 0.01) / rh));
            for (int i = first; i <= last; i++) desired.Add(_shown[i]);
        }
        var current = _grid.SelectedItems.OfType<FileItem>().ToList();
        if (current.Count != desired.Count || !current.All(desired.Contains))
        {
            foreach (var item in current)
                if (!desired.Contains(item)) _grid.SelectedItems.Remove(item);
            var now = new HashSet<FileItem>(_grid.SelectedItems.OfType<FileItem>());
            foreach (var item in desired)
                if (!now.Contains(item)) _grid.SelectedItems.Add(item);
        }

        // Prostokąt na nakładce, przycięty do obszaru wierszy.
        var area = RowsBounds();
        double anchorView = Math.Clamp(_marqueeAnchorY - ContentY(area.Top) + area.Top, area.Top, area.Bottom);
        double y = Math.Clamp(pos.Y, area.Top, area.Bottom);
        double x = Math.Clamp(pos.X, 0, _grid.Bounds.Width);
        var a = _grid.TranslatePoint(new Point(Math.Min(x, _marqueeAnchorX), Math.Min(y, anchorView)), _overlay) ?? default;
        Canvas.SetLeft(MarqueeRect, a.X);
        Canvas.SetTop(MarqueeRect, a.Y);
        // układ: prostokąt zaznaczania na osobnej warstwie
        MarqueeRect.Width = Math.Abs(x - _marqueeAnchorX);
        // układ: prostokąt zaznaczania na osobnej warstwie
        MarqueeRect.Height = Math.Abs(y - anchorView);
    }

    void EndMarquee()
    {
        _marqueeCandidate = false;
        if (!_marquee) return;
        _marquee = false;
        _marqueeTimer?.Stop();
        MarqueeRect.IsVisible = false; // układ: prostokąt zaznaczania na osobnej warstwie
        _marqueeBase = new HashSet<FileItem>();
        _grid.Focus();
    }
}
