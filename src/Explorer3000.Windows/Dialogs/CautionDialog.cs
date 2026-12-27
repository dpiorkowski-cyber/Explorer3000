using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Pytanie z własnym opisem przycisku zgody; domyślnie (Enter, Esc, zamknięcie) jest „Anuluj”.</summary>
/// <remarks>Długą listę szczegółów pokazuje przewijane pole pod tekstem.</remarks>
public sealed class CautionDialog : DialogBase
{
    public CautionDialog(string title, string text, string yes, string? details = null) : base(title, details == null ? 560 : 680)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(text));
        if (details != null)
            body.Children.Add(new TextBox
            {
                Text = details, IsReadOnly = true, MaxHeight = 260, Margin = new Thickness(0, 10, 0, 0), FontFamily = new FontFamily("Consolas"), FontSize = 12, // i18n: bez tłumaczenia
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            });
        var agree = new Button { Content = yes, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        agree.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 90, IsDefault = true, IsCancel = true };
        body.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { agree, cancel },
        });
        SetBody(body);
        Loaded += (_, _) => cancel.Focus();
    }
}
