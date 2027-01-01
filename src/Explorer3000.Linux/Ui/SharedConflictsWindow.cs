using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Wybór wersji dla ustawień zmienionych na obu komputerach: dwie kolumny, wartość obok wartości, tylko różnice.
/// Zamknięcie bez wyboru niczego nie zmienia.
/// </summary>
public sealed class SharedConflictsWindow : DialogWindow
{
    const string Columns = "150,*,*";
    readonly List<(string Key, RadioButton Here, RadioButton There)> _rows = [];
    Dictionary<string, SharedSide>? _choices;

    SharedConflictsWindow(SharedSettingsSync.Plan plan) : base(L.T("Zmienione na obu komputerach"), 760)
    {
        string here = L.T("Ten komputer"), there = plan.OtherComputer ?? L.T("Drugi komputer");
        Body.Children.Add(Look.Text(L.T("Te rzeczy zmieniły się i tu, i tam. Wybierz, co ma zostać na obu komputerach. Pozostałe zmiany połączą się same."), 13));

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(12, 6) };
        head.Children.Add(Head(here, SharedSide.Here, 1));
        head.Children.Add(Head(there, SharedSide.There, 2));
        var list = new StackPanel();
        foreach (var c in plan.Conflicts) list.Children.Add(Item(c, here, there, first: list.Children.Count == 0));
        var line = new Border { Child = head, BorderBrush = Look.Stroke, BorderThickness = new Thickness(0, 0, 0, 1) };
        DockPanel.SetDock(line, Dock.Top);
        Body.Children.Add(new Border
        {
            Child = new DockPanel { Children = { line, new ScrollViewer { Content = list, MaxHeight = 440 } } },
            Background = Look.Card, BorderBrush = Look.Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
        });

        Hint.Text = L.T("Niewybrana wersja zostanie zastąpiona.");
        AddButton(L.T("Zapisz na obu"), () =>
        {
            _choices = _rows.ToDictionary(r => r.Key, r => r.There.IsChecked == true ? SharedSide.There : SharedSide.Here);
            Close(true);
        }, primary: true);
        AddButton(L.T("Anuluj"), () => Close(false));
    }

    Control Head(string computer, SharedSide side, int column)
    {
        var name = Pieces.Line(computer, 13, bold: true);
        name.VerticalAlignment = VerticalAlignment.Center;
        var all = Pieces.Small(L.T("weź wszystko"));
        AutomationProperties.SetHelpText(all, computer);
        all.Click += (_, _) =>
        {
            foreach (var (_, here, there) in _rows) (side == SharedSide.Here ? here : there).IsChecked = true;
        };
        var cell = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 20, 0), Children = { name, all } };
        Grid.SetColumn(all, 1);
        Grid.SetColumn(cell, column);
        return cell;
    }

    /// <summary>Nazwa z wyborem, a pod nią różnice. Klika się całą wersję, a ta, która przepadnie, szarzeje.</summary>
    Control Item(SharedConflict c, string hereName, string thereName, bool first)
    {
        var name = char.ToUpper(c.Name[0]) + c.Name[1..];
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(12, 6) };
        var title = Pieces.Line(name, 14, bold: true);
        Grid.SetColumnSpan(title, 3);
        void Add(Control cell, int row, int column)
        {
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell); // układ: tabela powstaje raz, przed pokazaniem okna
        }
        Add(title, 0, 0);
        RadioButton Version(string computer, bool removed, Func<SharedDifference, string> value, int column)
        {
            var radio = new RadioButton { GroupName = c.Key, Content = SharedConflict.Choice(removed), MinHeight = 0, Height = 26, Padding = new Thickness(8, 2, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(radio, $"{computer}, {name}: {SharedConflict.Choice(removed)}");
            Add(radio, 1, column);
            var texts = new List<TextBlock>();
            for (int i = 0; i < c.Differences.Count; i++)
            {
                var cell = Pieces.Line(value(c.Differences[i]), 13);
                cell.Background = Brushes.Transparent; // klikalna jest cała komórka, nie same litery
                cell.Cursor = new Cursor(StandardCursorType.Hand);
                cell.Margin = new Thickness(0, 1, 10, 1);
                cell.PointerReleased += (_, e) => radio.IsChecked |= e.InitialPressMouseButton == MouseButton.Left;
                texts.Add(cell);
                Add(cell, i + 2, column);
            }
            radio.IsCheckedChanged += (_, _) =>
            {
                foreach (var t in texts)
                    if (radio.IsChecked == true) t.ClearValue(TextBlock.ForegroundProperty);
                    else t.Foreground = Look.Muted;
            };
            return radio;
        }
        var (left, right) = (Version(hereName, c.RemovedHere, d => d.Here, 1), Version(thereName, c.RemovedThere, d => d.There, 2));
        for (int i = 0; i < c.Differences.Count; i++) Add(Pieces.Line(c.Differences[i].Label, 13, muted: true), i + 2, 0);
        left.IsChecked = true;
        foreach (var t in grid.Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) == 2)) t.Foreground = Look.Muted;
        _rows.Add((c.Key, left, right));
        return new Border { Child = grid, BorderBrush = Look.Stroke, BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0) };
    }

    /// <summary>Null = anulowano.</summary>
    public static async Task<IReadOnlyDictionary<string, SharedSide>?> AskAsync(Window owner, SharedSettingsSync.Plan plan)
    {
        var w = new SharedConflictsWindow(plan);
        await w.ShowOverAsync(owner);
        return w._choices;
    }
}
