using System.Windows;
using System.Windows.Controls;
using Explorer3000.Services;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Controls;

/// <summary>
/// Co robi okno narzędzia (duplikaty, sumy, porównanie): w trakcie pracy licznik, bieżący plik i pasek, a po niej wynik
/// albo błąd z przyciskiem. Jedno i drugie w tym samym miejscu, więc lista pod spodem stoi. Linux: <c>WorkState</c>.
/// </summary>
public sealed class WorkState : Decorator
{
    readonly TextBlock _text = Steady.Line(Pieces.Text("", 13)), _current = Steady.Line(Pieces.Text("", 12, muted: true));
    readonly ProgressBar _bar = new() { Height = 4, MinHeight = 4, Maximum = 1, VerticalAlignment = VerticalAlignment.Bottom };
    readonly DockPanel _running = new();
    readonly Notice _notice = new(2);
    readonly Variants _both;

    public WorkState()
    {
        Steady.SameWidthDigits(_text);
        DockPanel.SetDock(_text, Dock.Top);
        DockPanel.SetDock(_current, Dock.Top);
        _running.Children.Add(_text);
        _running.Children.Add(_current);
        _running.Children.Add(_bar);
        Child = _both = new Variants(_notice, _running);
    }

    /// <summary>Co widać teraz (dla czytania stanu w kodzie okna).</summary>
    public string Text => IsRunning ? _text.Text : _notice.Text;
    public bool IsRunning => _both.Current == _running;

    /// <param name="fraction">Ile zrobiono (0-1); null, gdy jeszcze nie wiadomo, ile jest pracy.</param>
    public void Progress(string text, string? current = null, double? fraction = null)
    {
        _text.Text = text;
        _current.Text = current == null ? "" : PathUtil.Printable(current);
        _bar.IsIndeterminate = fraction == null;
        _bar.Value = fraction ?? 0;
        if (!IsRunning) _both.Show(_running);
    }

    public void Info(string text, params (string Label, Action Run)[] actions) => Done(() => _notice.Info(text, actions));
    public void Ok(string text, params (string Label, Action Run)[] actions) => Done(() => _notice.Ok(text, actions));
    public void Warn(string text, params (string Label, Action Run)[] actions) => Done(() => _notice.Warn(text, actions));
    public void Error(string text, params (string Label, Action Run)[] actions) => Done(() => _notice.Error(text, actions));

    void Done(Action show)
    {
        _bar.IsIndeterminate = false; // schowany pasek nie ma się dalej ruszać
        show();
        _both.Show(_notice);
    }
}
