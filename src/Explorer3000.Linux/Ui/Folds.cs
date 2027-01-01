using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Sekcje zwijane, jedna pod drugą, otwarta najwyżej jedna: to, co przydaje się rzadziej, jest o jedno kliknięcie dalej.
/// Całość ma stałą wysokość (nagłówki i jedna otwarta sekcja), więc rozwijanie nie zmienia okna ani niczego nad sekcjami.
/// </summary>
/// <param name="nameWidth">Miejsce na nazwę sekcji; opisy zaczynają się za nim, równo pod sobą.</param>
public sealed class Folds(double bodyHeight, double nameWidth = 218) : StackPanel
{
    const double HeadHeight = 36;
    readonly List<Fold> _all = new();

    public Fold? Current { get; private set; }

    /// <param name="scrolls">False: treść sama ma stałą wysokość albo własny suwak (np. lista).</param>
    public Fold Add(string name, string about, Control body, bool scrolls = true)
    {
        var fold = new Fold(name, HeadHeight, nameWidth, bodyHeight, scrolls ? new ScrollViewer { Content = body } : body);
        fold.Head.Click += (_, _) => Open(Current == fold ? null : fold);
        _all.Add(fold);
        Height = _all.Count * HeadHeight + bodyHeight;
        Children.Add(fold.View); // układ: przy budowaniu okna, przed pokazaniem
        fold.About(about);
        return fold;
    }

    public void Open(Fold? fold)
    {
        Current = fold;
        foreach (var f in _all) f.Show(f == fold);
    }
}

/// <summary>Jedna sekcja: nagłówek ze strzałką, nazwą i krótkim opisem tego, co jest w środku.</summary>
public sealed class Fold
{
    readonly TextBlock _arrow = new() { Width = 22, FontSize = 13, Foreground = Look.AccentText, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _about = Pieces.Line("", 13, muted: true);
    readonly Border _body;

    internal readonly Button Head;
    internal readonly StackPanel View;

    internal Fold(string name, double headHeight, double nameWidth, double bodyHeight, Control body)
    {
        var title = Look.Text(name, 14, bold: true);
        title.VerticalAlignment = _about.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnDefinitions = [new(22, GridUnitType.Pixel), new(nameWidth, GridUnitType.Pixel), new(GridLength.Star)], Children = { _arrow, title, _about } };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(_about, 2);
        Head = new Button
        {
            Content = row, Height = headHeight, Padding = new Thickness(4, 0), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        AutomationProperties.SetName(Head, name);
        // Wcięte o strzałkę względem nagłówka, jak w każdej rozwijanej liście.
        _body = new Border { Height = bodyHeight, Padding = new Thickness(26, 4, 0, 10), Child = body };
        View = new StackPanel { Children = { new Border { Height = 1, Background = Look.Stroke, Margin = new Thickness(0, 0, 0, -1) }, Head, _body } };
        Show(false);
    }

    public bool IsOpen => _body.IsVisible;

    /// <summary>Opis po prawej stronie nazwy: jedna linia, dłuższy kończy się wielokropkiem.</summary>
    public void About(string text, IBrush? color = null)
    {
        _about.Text = text; // układ: jeden wiersz, dłuższy tekst się skraca
        _about.Foreground = color ?? Look.Muted;
    }

    internal void Show(bool open)
    {
        _arrow.Text = open ? "▾" : "▸"; // układ: znaczek ma stałą szerokość 22
        _body.IsVisible = open; // układ: sekcję rozwija użytkownik, a wszystkie razem mają stałą wysokość
    }
}
