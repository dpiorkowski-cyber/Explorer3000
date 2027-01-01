using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;

namespace Explorer3000.Dialogs;

/// <summary>Pytanie z kilkoma podpisanymi przyciskami. Ostatni to rezygnacja (Enter, Esc, zamknięcie okna).</summary>
public sealed class ChoiceDialog : DialogBase
{
    int _choice;

    /// <returns>Numer przycisku; zamknięcie okna daje numer ostatniego.</returns>
    public static int Ask(Window? owner, string title, string text, params string[] labels) => Ask(owner, title, text, labels.Length - 1, labels);

    /// <param name="enter">Numer przycisku pod Enterem. Esc zawsze rezygnuje.</param>
    public static int Ask(Window? owner, string title, string text, int enter, params string[] labels) =>
        Show(owner, new ChoiceDialog(title, text, labels, enter, danger: false));

    /// <param name="danger">Zgody nie da się cofnąć: pierwszy przycisk jest czerwony.</param>
    public static bool Confirm(Window? owner, string title, string text, string yes, string no, bool danger) =>
        Show(owner, new ChoiceDialog(title, text, [yes, no], enter: 1, danger)) == 0;

    static int Show(Window? owner, ChoiceDialog dialog)
    {
        // Program w zasobniku albo jeszcze bez okna: pytanie na środku ekranu, na wierzchu, bo nie ma czego się trzymać.
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.ShowInTaskbar = dialog.Topmost = true;
        }
        dialog.ShowDialog();
        return dialog._choice;
    }

    /// <summary>Coś się nie udało, a można spróbować jeszcze raz. True = spróbuj ponownie. Linux: <c>Dialogs.Retry</c>.</summary>
    public static bool Retry(Window owner, string title, string text)
    {
        Services.ErrorLog.WriteShown(text);
        return Ask(owner, title, Services.SystemMessages.Explain(text), L.T("Spróbuj ponownie"), L.T("Zamknij")) == 0;
    }

    ChoiceDialog(string title, string text, string[] labels, int enter, bool danger) : base(title, 600)
    {
        _choice = labels.Length - 1;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        for (int i = 0; i < labels.Length; i++)
        {
            int number = i;
            bool last = i == labels.Length - 1;
            void Choose()
            {
                _choice = number;
                DialogResult = !last;
            }
            var b = danger && i == 0 ? Danger(labels[i], Choose) : new Button { Content = labels[i], MinWidth = 90, IsDefault = i == enter, IsCancel = last };
            b.Margin = new Thickness(8, 0, 0, 0);
            if (!(danger && i == 0)) b.Click += (_, _) => Choose();
            buttons.Children.Add(b);
            if (i == enter) Loaded += (_, _) => b.Focus();
        }
        SetBody(new StackPanel { Margin = new Thickness(20, 4, 20, 20), Children = { Label(text), buttons } });
    }
}
