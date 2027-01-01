using System.IO;
using System.Windows;
using System.Windows.Controls;
using Explorer3000.Controls;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Pytanie o jedną wartość. Linux: <c>Dialogs.Input</c>.</summary>
public sealed class InputDialog : DialogBase
{
    readonly TextBox _box = new();

    public string Value => _box.Text;

    /// <param name="ok">Co się stanie po zatwierdzeniu („Utwórz”, „Zmień nazwę”).</param>
    /// <param name="check">
    /// Dlaczego wpisanego tekstu nie da się przyjąć (null = jest dobry). Powód stoi pod polem od razu w trakcie pisania, a przycisk
    /// jest szary, więc zła wartość nie wraca jako osobny komunikat po zamknięciu okna.
    /// </param>
    public InputDialog(string title, string prompt, string initial, bool selectWithoutExtension = false, string? ok = null, Func<string, string?>? check = null) : base(title, 480)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        _box.Text = initial;
        _box.Margin = new Thickness(0, 8, 0, 0);
        var yes = Primary(ok ?? "OK", () => DialogResult = true);
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20), Children = { Label(prompt), _box } };
        if (check != null)
        {
            var why = Steady.Lines(Label("", size: 12), 2);
            why.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(why);
            void Check()
            {
                var text = _box.Text.Trim();
                why.Text = check(text) ?? "";
                why.Foreground = text.Length == 0 ? Look.Muted : Look.Error;
                yes.IsEnabled = why.Text.Length == 0;
            }
            _box.TextChanged += (_, _) => Check();
            Check();
        }
        body.Children.Add(Buttons(yes, Cancel()));
        SetBody(body);
        Loaded += (_, _) =>
        {
            _box.Focus();
            int len = selectWithoutExtension ? Path.GetFileNameWithoutExtension(initial).Length : initial.Length;
            _box.Select(0, len == 0 ? initial.Length : len);
        };
    }
}
