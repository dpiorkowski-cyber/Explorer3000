using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;

namespace Explorer3000.Dialogs;

/// <summary>Pytanie z kilkoma podpisanymi przyciskami. Ostatni to rezygnacja (Enter, Esc, zamknięcie okna).</summary>
public sealed class ChoiceDialog : DialogBase
{
    int _choice;

    /// <returns>Numer przycisku; zamknięcie okna daje numer ostatniego.</returns>
    public static int Ask(Window owner, string title, string text, params string[] labels)
    {
        var dialog = new ChoiceDialog(title, text, labels) { Owner = owner };
        dialog.ShowDialog();
        return dialog._choice;
    }

    ChoiceDialog(string title, string text, string[] labels) : base(title, 600)
    {
        _choice = labels.Length - 1;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        for (int i = 0; i < labels.Length; i++)
        {
            int number = i;
            bool last = i == labels.Length - 1;
            var b = new Button { Content = labels[i], MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsDefault = last, IsCancel = last };
            b.Click += (_, _) =>
            {
                _choice = number;
                DialogResult = !last;
            };
            buttons.Children.Add(b);
            if (last) Loaded += (_, _) => b.Focus();
        }
        SetBody(new StackPanel { Margin = new Thickness(20, 4, 20, 20), Children = { Label(text), buttons } });
    }
}
