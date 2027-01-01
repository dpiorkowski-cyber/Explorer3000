using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Services;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>⚙ → Pomoc: tematy po lewej, opis wybranego po prawej, a na końcu tabela skrótów.</summary>
public sealed class HelpDialog : DialogBase
{
    static string ShortcutsTitle => L.T("Skróty klawiszowe");

    readonly StackPanel _content = new() { Margin = new Thickness(20, 4, 20, 20) };
    readonly ScrollViewer _scroll;

    /// <param name="topic">Temat, na którym ma się otworzyć (jak w <see cref="HelpContent"/>); null = pierwszy.</param>
    public HelpDialog(string? topic = null) : base(L.T("Pomoc - Explorer3000"), 860)
    {
        Height = Math.Min(620, SystemParameters.WorkArea.Height - 60);
        var topics = HelpContent.Topics(windows: true);

        var list = new ListBox { Margin = new Thickness(12, 4, 0, 16), Width = 270, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        // Długi tytuł idzie do drugiej linii, zamiast wychodzić poza listę.
        var caption = new FrameworkElementFactory(typeof(TextBlock));
        caption.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        caption.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        list.ItemTemplate = new DataTemplate { VisualTree = caption };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        foreach (var t in topics) list.Items.Add(t.Title);
        list.Items.Add(ShortcutsTitle);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not string title) return;
            if (title == ShortcutsTitle) ShowShortcuts();
            else ShowTopic(topics.First(t => t.Title == title));
        };

        _scroll = new ScrollViewer { Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(list);
        Grid.SetColumn(_scroll, 1);
        grid.Children.Add(_scroll);
        SetBody(grid);
        list.SelectedIndex = Math.Max(0, list.Items.IndexOf(topic)); // układ: wybór tematu przy otwarciu
    }

    TextBlock Heading(string text)
    {
        var t = Label(text);
        t.FontSize = 18;
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(0, 4, 0, 12);
        return t;
    }

    void ShowTopic(HelpContent.Topic topic)
    {
        // układ: treść tematu przewija się w swoim stałym polu, a zmienia ją tylko wybór innego
        _content.Children.Clear();
        _content.Children.Add(Heading(topic.Title));
        foreach (var p in topic.Points)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var dot = new TextBlock { Text = "•", Margin = new Thickness(0, 0, 10, 0), FontSize = 14 };
            dot.SetResourceReference(TextBlock.ForegroundProperty, "E3AccentTextBrush");
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            var text = Label(p);
            text.TextWrapping = TextWrapping.Wrap;
            text.LineHeight = 21;
            row.Children.Add(text);
            _content.Children.Add(row);
        }
        _scroll.ScrollToTop();
    }

    void ShowShortcuts()
    {
        // układ: jak wyżej
        _content.Children.Clear();
        _content.Children.Add(Heading(ShortcutsTitle));
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // Skróty, które działają teraz: z wybranego zestawu i własne. Na początku to, co nie jest zwykłym skrótem.
        var rows = new List<(string Keys, string Action)>
        {
            (L.T("dwuklik"), L.T("Otwórz")),
            (L.T("zacznij pisać"), L.T("Szukaj (Esc zamyka)")),
            (L.T("Ctrl+kółko"), L.T("Rozmiar miniatur")),
            (L.T("Shift+prawy klik"), L.T("Menu z rozszerzonymi opcjami Windows")),
        };
        rows.AddRange(AppCommands.All.Where(c => Keys.Available(c.Id) && Keys.Map.KeysOf(c.Id).Count > 0).Select(c => (Keys.Map.Text(c.Id), c.Name)));
        for (int i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = Label(rows[i].Keys, size: 13);
            k.FontWeight = FontWeights.SemiBold;
            k.Margin = new Thickness(0, 0, 12, 8);
            var a = Label(rows[i].Action, size: 13);
            a.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(k, i);
            Grid.SetRow(a, i);
            Grid.SetColumn(a, 1);
            grid.Children.Add(k);
            grid.Children.Add(a);
        }
        _content.Children.Add(grid);
        _scroll.ScrollToTop();
    }
}
