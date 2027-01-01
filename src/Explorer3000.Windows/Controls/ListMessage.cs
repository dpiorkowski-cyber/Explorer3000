using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Controls;

/// <summary>
/// Komunikat na środku listy (pusto, wczytywanie, błąd) z przyciskami, które pomagają. Leży na liście i niczego nie przesuwa.
/// Linux: <c>ListMessage</c>.
/// </summary>
public sealed class ListMessage : Grid
{
    readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    readonly TextBlock _text = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
    readonly WrapPanel _actions = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
    readonly Slot _slot;

    public ListMessage()
    {
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        static ScrollViewer Scrolled(FrameworkElement content) => new()
        {
            Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
        };
        // Trzy części o stałych proporcjach: tytuł kończy się, a opis i przyciski zaczynają zawsze w tym samym miejscu,
        // więc dłuższy opis nie przesuwa tytułu ani przycisków.
        _title.VerticalAlignment = VerticalAlignment.Bottom;
        _title.Margin = new Thickness(12, 4, 12, 0);
        _text.Margin = new Thickness(12, 6, 12, 4);
        var rows = new Grid { MaxWidth = 560 };
        foreach (var share in new[] { 4.0, 3.0, 3.0 }) rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(share, GridUnitType.Star) });
        var title = Scrolled(_title);
        var text = Scrolled(_text);
        SetRow(text, 1);
        SetRow(_actions, 2);
        rows.Children.Add(title);
        rows.Children.Add(text);
        rows.Children.Add(_actions);
        _slot = new Slot(rows);
        Children.Add(_slot);
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    public bool Shown => _slot.Shown;
    public string Title => _title.Text;
    public string Text => _text.Text;

    /// <summary>Bez przycisków komunikat przepuszcza klik do listy.</summary>
    public void Show(string title, string text = "", params Button[] actions)
    {
        // układ: komunikat leży na liście, a jego przyciski mają pod nim własne stałe miejsce
        _title.Text = title;
        _text.Text = text; // układ: jak wyżej
        _actions.Children.Clear(); // układ: jak wyżej
        foreach (var button in actions)
        {
            button.Margin = new Thickness(4);
            _actions.Children.Add(button); // układ: jak wyżej
        }
        IsHitTestVisible = actions.Length > 0;
        _slot.Shown = true;
    }

    public void Hide()
    {
        _slot.Shown = false;
        IsHitTestVisible = false;
    }
}
