using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>„Pliki już istnieją”: który plik jest nowszy, co zrobić z każdym i czy stare wersje idą do kosza.</summary>
static class ConflictDialog
{
    const string Columns = "*,215,215,160";
    const double RowHeight = 52;
    const int Shown = 7; // tyle plików widać bez przewijania

    static readonly IValueConverter Bold = new FuncValueConverter<bool, FontWeight>(newer => newer ? FontWeight.SemiBold : FontWeight.Normal);

    /// <returns>False: anulowano. True: wybory są w planie.</returns>
    public static async Task<bool> AskAsync(Window owner, TransferPlan plan, ConflictTable table)
    {
        var w = new DialogWindow(L.T("Pliki już istnieją"), 920);
        w.Body.Children.Add(Look.Text(table.Intro));

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(8, 4, table.Rows.Count > Shown ? 28 : 12, 2) }; // 16: suwak obok wierszy
        string[] titles = [L.T("Plik"), plan.IsMove ? L.T("Przenoszony") : L.T("Kopiowany"), L.T("Ten, który już tam jest"), L.T("Co zrobić")];
        for (int i = 0; i < titles.Length; i++)
        {
            var title = Look.Text(titles[i], 13, bold: true);
            Grid.SetColumn(title, i);
            header.Children.Add(title);
        }
        var list = new ItemsControl
        {
            ItemsSource = table.Rows,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<ConflictRow>((_, _) => Row(), supportsRecycling: true),
        };
        var scroll = new ScrollViewer
        {
            Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = false,
            Height = RowHeight * Math.Min(table.Rows.Count, Shown), // liczba plików się nie zmienia, więc wysokość wybiera się raz
        };
        w.Body.Children.Add(new StackPanel { Spacing = 2, Children = { header, Look.Framed(scroll) } });

        var all = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var label = Look.Text(L.T("Dla wszystkich:"), 13);
        label.VerticalAlignment = VerticalAlignment.Center;
        all.Children.Add(label);
        all.Children.Add(Look.Button(L.T("Zastąp tylko starsze"), table.ReplaceOlder));
        all.Children.Add(Look.Button(L.T("Zastąp"), () => table.SetAll(ConflictChoice.Replace)));
        all.Children.Add(Look.Button(L.T("Pomiń"), () => table.SetAll(ConflictChoice.Skip)));
        all.Children.Add(Look.Button(L.T("Zachowaj oba"), () => table.SetAll(ConflictChoice.KeepBoth)));
        w.Body.Children.Add(all);

        // Przełącznik stoi nad przyciskami, a zdanie pod nim ma stałe miejsce: mówi, ile to kosztuje, albo czemu się nie da.
        var keep = new CheckBox { Content = L.T("Zachowaj stare wersje w koszu"), Margin = new Thickness(0, 6, 0, 0) };
        var why = Steady.Line(Look.Text("", 13));
        why.Margin = new Thickness(28, 0, 0, 0);
        w.Body.Children.Add(new StackPanel { Spacing = 2, Children = { keep, why } });

        bool agreed = false;
        var go = w.AddButton("", () =>
        {
            table.Apply(plan);
            agreed = true;
            w.Close(true);
        }, primary: true);
        Steady.Captions(go, table.LongestAction);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        void Refresh()
        {
            go.Content = table.Action;
            keep.IsChecked = table.Keep;
            Pieces.Enable(keep, table.CanKeep, table.KeepText);
            why.Text = table.KeepText;
            why.Foreground = table.KeepWarns ? Look.Warning : Look.TextColor;
        }
        Refresh();
        table.Changed += Refresh;
        keep.Click += (_, _) => table.SetKeep(keep.IsChecked == true);
        await w.ShowOverAsync(owner);
        table.Changed -= Refresh;
        return agreed;
    }

    static Control Row()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Height = RowHeight, Margin = new Thickness(4, 0, 8, 0) };
        var name = Steady.Line(Text(nameof(ConflictRow.Name)));
        name.VerticalAlignment = VerticalAlignment.Center;
        name.Margin = new Thickness(0, 0, 12, 0);
        row.Children.Add(name);
        Version(1, nameof(ConflictRow.SourceDate), nameof(ConflictRow.SourceMark), nameof(ConflictRow.SourceSize), nameof(ConflictRow.SourceNewer));
        Version(2, nameof(ConflictRow.DestDate), nameof(ConflictRow.DestMark), nameof(ConflictRow.DestSize), nameof(ConflictRow.DestNewer));
        var choice = new ComboBox
        {
            ItemsSource = new[] { L.T("Zastąp"), L.T("Pomiń"), L.T("Zachowaj oba") },
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
        };
        choice.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(nameof(ConflictRow.Choice)) { Mode = BindingMode.TwoWay });
        Grid.SetColumn(choice, 3);
        row.Children.Add(choice);
        return row;

        void Version(int column, string date, string mark, string size, string newer)
        {
            var when = Text(date);
            when.Bind(TextBlock.FontWeightProperty, new Binding(newer) { Mode = BindingMode.OneTime, Converter = Bold });
            var word = Text(mark);
            word.FontWeight = FontWeight.SemiBold;
            word.Foreground = Look.AccentText;
            var first = new StackPanel { Orientation = Orientation.Horizontal, Children = { when, word } };
            var cell = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Children = { first, Steady.Line(Text(size)) } };
            Grid.SetColumn(cell, column);
            row.Children.Add(cell);
        }
    }

    static TextBlock Text(string property)
    {
        var t = new TextBlock { FontSize = 13 };
        t.Bind(TextBlock.TextProperty, new Binding(property) { Mode = BindingMode.OneTime });
        return t;
    }
}
