using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;

namespace Explorer3000.Dialogs;

/// <summary>Pytanie z własnym opisem przycisku zgody; domyślnie (Enter, Esc, zamknięcie) jest „Anuluj”.</summary>
public sealed class CautionDialog : DialogBase
{
    public CautionDialog(string title, string text, string yes) : base(title, 560)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(text));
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
