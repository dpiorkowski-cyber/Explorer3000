using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Models;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Szybki podgląd pod Spacją: duże okienko nad głównym oknem (nie osobne, więc tak samo na X11 i Waylandzie).
/// Strzałki przechodzą na sąsiedni plik listy, Enter otwiera, Spacja i Esc zamykają.
/// </summary>
sealed class QuickLook : Panel
{
    readonly PreviewPanel _preview = new();
    Func<int, FileItem?>? _step;
    Action? _closed, _open;

    public QuickLook()
    {
        IsVisible = false;
        Focusable = true;
        FocusAdorner = null;
        Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)); // przyciemnienie; klik obok zamyka
        var frame = new Border { Margin = new Thickness(48, 40), Child = _preview, CornerRadius = new CornerRadius(8), Background = Look.MenuBack };
        Children.Add(frame);
        _preview.CloseRequested += Close;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        PointerPressed += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, this)) return;
            Close();
            e.Handled = true;
        };
    }

    public bool IsOpen => IsVisible;

    /// <param name="step">Przechodzi o tyle plików (−1 / 1) i zwraca ten, który jest teraz zaznaczony (0 = bieżący).</param>
    /// <param name="open">Enter: otwiera zaznaczone.</param>
    public void Open(Func<int, FileItem?> step, Action open, Action closed)
    {
        (_step, _open, _closed) = (step, open, closed);
        IsVisible = true;
        _preview.Show(step(0), 1);
        Dispatcher.UIThread.Post(() => Focus(), DispatcherPriority.Input);
    }

    public void Close()
    {
        if (!IsVisible) return;
        IsVisible = false;
        _preview.Show(null, 0);
        var closed = _closed;
        (_step, _open, _closed) = (null, null, null);
        closed?.Invoke();
    }

    void OnKey(object? sender, KeyEventArgs e)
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
