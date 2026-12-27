using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Explorer3000.Models;

namespace Explorer3000.Controls;

/// <summary>
/// Szybki podgląd pod Spacją: duże okienko nad głównym oknem. Strzałki przechodzą na sąsiedni plik listy, Enter otwiera,
/// Spacja i Esc zamykają.
/// </summary>
sealed class QuickLook : Grid
{
    readonly PreviewPanel _preview = new();
    Func<int, FileItem?>? _step;
    Action? _closed, _open;

    public QuickLook()
    {
        Visibility = Visibility.Collapsed;
        Focusable = true;
        FocusVisualStyle = null;
        Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)); // przyciemnienie; klik obok zamyka
        var frame = new Border { Margin = new Thickness(48, 40, 48, 40), Child = _preview, CornerRadius = new CornerRadius(8) };
        frame.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Children.Add(frame);
        _preview.CloseRequested += Close;
        PreviewKeyDown += OnKey;
        MouseDown += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, this)) return;
            Close();
            e.Handled = true;
        };
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <param name="step">Przechodzi o tyle plików (−1 / 1) i zwraca ten, który jest teraz zaznaczony (0 = bieżący).</param>
    /// <param name="open">Enter: otwiera zaznaczone.</param>
    public void Open(Func<int, FileItem?> step, Action open, Action closed)
    {
        (_step, _open, _closed) = (step, open, closed);
        Visibility = Visibility.Visible;
        _preview.Show(step(0), 1);
        Dispatcher.BeginInvoke(() => Focus(), DispatcherPriority.Input);
    }

    public void Close()
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        _preview.Show(null, 0);
        var closed = _closed;
        (_step, _open, _closed) = (null, null, null);
        closed?.Invoke();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape or Key.Space:
                Close();
                break;
            case Key.Left or Key.Up:
                Move(-1);
                break;
            case Key.Right or Key.Down:
                Move(1);
                break;
            case Key.Enter:
                var open = _open;
                Close();
                open?.Invoke();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void Move(int by)
    {
        if (_step?.Invoke(by) is { } item) _preview.Show(item, 1);
    }
}
