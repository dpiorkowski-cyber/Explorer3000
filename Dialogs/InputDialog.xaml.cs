using System.IO;
using System.Windows;

namespace Explorer3000.Dialogs;

public partial class InputDialog : Wpf.Ui.Controls.FluentWindow
{
    public string Value => ValueBox.Text;

    public InputDialog(string title, string prompt, string initial, bool selectWithoutExtension = false)
    {
        InitializeComponent();
        Title = title;
        Bar.Title = title;
        PromptText.Text = prompt;
        ValueBox.Text = initial;

        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            int len = selectWithoutExtension ? Path.GetFileNameWithoutExtension(initial).Length : initial.Length;
            if (len == 0) len = initial.Length;
            ValueBox.Select(0, len);
        };
    }

    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
