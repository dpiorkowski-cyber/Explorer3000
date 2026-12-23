using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>Proste okno "etykieta: wartość" z kopiowaniem (hash, podpis, MotW, ADS).</summary>
public sealed class InfoDialog : FluentWindow
{
    readonly Grid _rows = new();
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    readonly StackPanel _notes = new();

    public InfoDialog(string title, string subtitle)
    {
        Title = title;
        Width = 820; // SHA-256 (64 znaki stałej szerokości) ma być widoczny w całości
        SizeToContent = SizeToContent.Height;
        MaxHeight = 760;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;

        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var head = new TextBlock { Text = subtitle, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 12), TextTrimming = TextTrimming.CharacterEllipsis };
        var close = new Button { Content = L.T("Zamknij"), MinWidth = 90, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();

        var footer = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_buttons);

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(head);
        body.Children.Add(_rows);
        body.Children.Add(_notes);
        body.Children.Add(footer);

        var root = new StackPanel();
        root.SetResourceReference(Panel.BackgroundProperty, "E3WindowBrush");
        root.Children.Add(new TitleBar { Title = title, ShowMaximize = false, ShowMinimize = false });
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 700 });
        Content = root;
    }

    public TextBox AddRow(string label, string value, bool copyable = true, bool multiline = false)
    {
        int row = _rows.RowDefinitions.Count;
        _rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var l = new TextBlock { Text = label, VerticalAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center, Margin = new Thickness(0, 6, 10, 6), TextWrapping = TextWrapping.Wrap };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var v = new TextBox
        {
            Text = value,
            IsReadOnly = true,
            Margin = new Thickness(0, 3, 0, 3),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            AcceptsReturn = multiline,
            MaxHeight = multiline ? 220 : double.PositiveInfinity,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        _rows.Children.Add(l);
        _rows.Children.Add(v);

        if (copyable)
        {
            var copy = new Button { Content = L.T("Kopiuj"), Margin = new Thickness(6, 3, 0, 3), VerticalAlignment = VerticalAlignment.Top };
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(v.Text); } catch { }
            };
            Grid.SetRow(copy, row);
            Grid.SetColumn(copy, 2);
            _rows.Children.Add(copy);
        }
        return v;
    }

    public void AddButton(string text, Action action)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0) };
        b.Click += (_, _) => action();
        _buttons.Children.Add(b);
    }

    public void AddNote(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 10, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        _notes.Children.Add(t);
    }
}
