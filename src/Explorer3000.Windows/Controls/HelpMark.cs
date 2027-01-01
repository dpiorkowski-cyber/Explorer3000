using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Controls;

/// <summary>
/// „?”: wiedza, która przydaje się raz albo tylko niektórym. Otwiera się kliknięciem, więc działa też palcem i z klawiatury,
/// a na ekranie nie zajmuje miejsca. Bez tekstu jest szary i mówi dlaczego. Linux: <c>Ui/HelpMark.cs</c>.
/// </summary>
public sealed class HelpMark : Button
{
    readonly TextBlock _text = Pieces.Text("", 13);

    public HelpMark(string title, string text = "")
    {
        SetResourceReference(StyleProperty, typeof(Button));
        Content = "?";
        FontWeight = FontWeights.SemiBold;
        MinWidth = 32;
        Padding = new Thickness(4);
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Stretch;
        ToolTip = title;
        AutomationProperties.SetName(this, title);

        _text.TextWrapping = TextWrapping.Wrap;
        _text.LineHeight = 20;
        var heading = Pieces.Text(title, 14, bold: true);
        heading.Margin = new Thickness(0, 0, 0, 6);
        var card = new Border
        {
            Padding = new Thickness(14, 10, 14, 12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), MaxWidth = 590,
            Child = new StackPanel { Children = { heading, new ScrollViewer { MaxHeight = 420, Content = _text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } },
        };
        card.SetResourceReference(Border.BackgroundProperty, "FlyoutBackground");
        card.SetResourceReference(Border.BorderBrushProperty, "FlyoutBorderBrush");
        var popup = new Popup { Child = card, PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        Click += (_, _) => popup.IsOpen = true;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape || !popup.IsOpen) return;
            popup.IsOpen = false;
            e.Handled = true;
        };
        Text = text;
    }

    public string Text
    {
        get => _text.Text;
        set
        {
            _text.Text = value; // układ: dymek jest zamknięty, gdy okno podaje treść
            Pieces.Enable(this, value.Length > 0, L.T("Nie ma tu nic do dodania."));
        }
    }
}
