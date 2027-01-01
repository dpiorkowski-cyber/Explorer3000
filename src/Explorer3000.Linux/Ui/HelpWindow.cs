using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Linux.Services;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>⚙ → Pomoc: tematy po lewej, opis wybranego po prawej, a na końcu tabela skrótów.</summary>
public sealed class HelpWindow : Window
{
    static string ShortcutsTitle => L.T("Skróty klawiszowe");
    readonly StackPanel _content = new() { Spacing = 10, Margin = new Thickness(20, 16, 24, 20) };
    readonly ScrollViewer _scroll;

    /// <param name="topic">Temat, na którym ma się otworzyć (jak w <see cref="HelpContent"/>); null = pierwszy.</param>
    public HelpWindow(string? topic = null)
    {
        Title = L.T("Pomoc - Explorer3000");
        Width = 880;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var topics = HelpContent.Topics(windows: false);
        var titles = topics.Select(t => t.Title).Append(ShortcutsTitle).ToList();
        var list = new ListBox { ItemsSource = titles, ItemTemplate = Pieces.ShortText, Width = 270, Margin = new Thickness(10, 12, 0, 12), Background = Brushes.Transparent };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not string title) return;
            if (title == ShortcutsTitle) ShowShortcuts();
            else ShowTopic(topics.First(t => t.Title == title));
        };

        _scroll = new ScrollViewer { Content = _content };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(list);
        Grid.SetColumn(_scroll, 1);
        grid.Children.Add(_scroll);
        Content = grid;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        list.SelectedIndex = topic == null ? 0 : Math.Max(0, titles.IndexOf(topic));
        if (topic != null) Opened += (_, _) => list.ScrollIntoView(list.SelectedIndex);
    }

    static TextBlock Heading(string text)
    {
        var t = Look.Text(text, 18, bold: true);
        t.Margin = new Thickness(0, 0, 0, 6);
        return t;
    }

    void ShowTopic(HelpContent.Topic topic)
    {
        // układ: treść tematu przewija się w swoim stałym polu, a zmienia ją tylko wybór innego
        _content.Children.Clear();
        _content.Children.Add(Heading(topic.Title));
        foreach (var p in topic.Points)
        {
            var row = new DockPanel();
            var dot = new TextBlock { Text = "•", Foreground = Look.AccentText, Margin = new Thickness(0, 0, 10, 0), FontSize = 14 };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            row.Children.Add(new TextBlock { Text = p, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 21 });
            _content.Children.Add(row);
        }
        _scroll.Offset = default;
    }

    void ShowShortcuts()
    {
        // układ: jak wyżej
        _content.Children.Clear();
        _content.Children.Add(Heading(ShortcutsTitle));
        // Skróty, które działają teraz: z wybranego zestawu i własne. Na początku to, co nie jest zwykłym skrótem.
        var rows = new List<(string Keys, string Action)>
        {
            (L.T("dwuklik"), L.T("Otwórz")),
            (L.T("zacznij pisać"), L.T("Szukaj (Esc zamyka)")),
            (L.T("Ctrl+kółko"), L.T("Rozmiar miniatur")),
        };
        rows.AddRange(AppCommands.All.Where(c => Keys.Map.KeysOf(c.Id).Count > 0).Select(c => (Keys.Map.Text(c.Id), c.Name)));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*") };
        for (int i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var k = Look.Text(rows[i].Keys, 13, bold: true);
            k.Margin = new Thickness(0, 0, 12, 8);
            var a = Look.Text(rows[i].Action, 13);
            a.Margin = new Thickness(0, 0, 0, 8);
            a.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(k, i);
            Grid.SetRow(a, i);
            Grid.SetColumn(a, 1);
            grid.Children.Add(k);
            grid.Children.Add(a);
        }
        _content.Children.Add(grid);
        _scroll.Offset = default;
    }
}
