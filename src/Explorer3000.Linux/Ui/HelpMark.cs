using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// „?”: wiedza, która przydaje się raz albo tylko niektórym. Otwiera się kliknięciem, więc działa też palcem i z klawiatury,
/// a na ekranie nie zajmuje miejsca. Bez tekstu jest szary i mówi dlaczego.
/// </summary>
public sealed class HelpMark : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    readonly string _title;
    readonly SelectableTextBlock _text = new() { FontSize = 13, LineHeight = 20, TextWrapping = TextWrapping.Wrap };

    public HelpMark(string title, string text = "")
    {
        _title = title;
        Content = "?";
        FontWeight = FontWeight.SemiBold;
        MinWidth = 32;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetName(this, title);
        Flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new StackPanel { MaxWidth = 560, Spacing = 6, Children = { Look.Text(title, 14, bold: true), new ScrollViewer { MaxHeight = 420, Content = _text } } },
        };
        Text = text;
    }

    public string Text
    {
        get => _text.Text ?? "";
        set
        {
            _text.Text = value; // układ: dymek jest zamknięty, gdy okno podaje treść
            Pieces.Enable(this, value.Length > 0, L.T("Nie ma tu nic do dodania."));
            if (value.Length > 0) ToolTip.SetTip(this, _title);
        }
    }
}
