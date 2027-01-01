using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Controls;

/// <summary>
/// Sekcje zwijane, jedna pod drugą, otwarta najwyżej jedna: to, co przydaje się rzadziej, jest o jedno kliknięcie dalej.
/// Całość ma stałą wysokość (nagłówki i jedna otwarta sekcja), więc rozwijanie nie zmienia okna ani niczego nad sekcjami.
/// Linux: <c>Folds</c>.
/// </summary>
public sealed class Folds(double bodyHeight, double nameWidth = 218) : StackPanel
{
    const double HeadHeight = 36;
    readonly List<Fold> _all = new();

    public Fold? Current { get; private set; }

    /// <param name="scrolls">False: treść sama ma stałą wysokość albo własny suwak (np. lista).</param>
    public Fold Add(string name, string about, FrameworkElement body, bool scrolls = true)
    {
        var fold = new Fold(name, HeadHeight, nameWidth, bodyHeight, scrolls ? new ScrollViewer { Content = body, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } : body);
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
    readonly TextBlock _arrow = Pieces.Text("", 13);
    readonly TextBlock _about = Pieces.Line("", 13, muted: true);
    readonly Border _body;

    internal readonly Button Head;
    internal readonly StackPanel View;

    internal Fold(string name, double headHeight, double nameWidth, double bodyHeight, FrameworkElement body)
    {
        _arrow.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentTextBrush");
        var title = Pieces.Text(name, 14, bold: true);
        title.VerticalAlignment = _arrow.VerticalAlignment = _about.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid();
        foreach (var width in new[] { new GridLength(22), new GridLength(nameWidth), new GridLength(1, GridUnitType.Star) }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        Grid.SetColumn(title, 1);
        Grid.SetColumn(_about, 2);
        row.Children.Add(_arrow);
        row.Children.Add(title);
        row.Children.Add(_about);
        Head = new Button
        {
            Content = row, Height = headHeight, MinHeight = 0, Padding = new Thickness(4, 0, 4, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        AutomationProperties.SetName(Head, name);
        // Wcięte o strzałkę względem nagłówka, jak w każdej rozwijanej liście.
        _body = new Border { Height = bodyHeight, Padding = new Thickness(26, 4, 0, 10), Child = body };
        var line = new Border { Height = 1, Margin = new Thickness(0, 0, 0, -1) };
        line.SetResourceReference(Border.BackgroundProperty, "ControlStrokeColorDefaultBrush");
        View = new StackPanel { Children = { line, Head, _body } };
        Show(false);
    }

    public bool IsOpen => _body.Visibility == Visibility.Visible;

    /// <summary>Opis po prawej stronie nazwy: jedna linia, dłuższy kończy się wielokropkiem.</summary>
    public void About(string text, Brush? color = null)
    {
        _about.Text = text; // układ: jeden wiersz, dłuższy tekst się skraca
        if (color != null) _about.Foreground = color;
        else _about.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
    }

    internal void Show(bool open)
    {
        _arrow.Text = open ? "▾" : "▸"; // układ: znaczek ma stałą szerokość 22
        _body.Visibility = open ? Visibility.Visible : Visibility.Collapsed; // układ: miejsce na jedną otwartą sekcję ma od początku całość
    }
}
