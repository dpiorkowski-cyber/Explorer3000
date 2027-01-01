using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Services;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Wybór wersji dla ustawień zmienionych na obu komputerach: dwie kolumny, wartość obok wartości, tylko różnice.
/// Zamknięcie bez wyboru niczego nie zmienia. Linux: <c>SharedConflictsWindow</c>.
/// </summary>
public sealed class SharedConflictsDialog : DialogBase
{
    readonly List<(string Key, RadioButton Here, RadioButton There)> _rows = [];

    SharedConflictsDialog(SharedSettingsSync.Plan plan) : base(L.T("Zmienione na obu komputerach"), 760)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        string here = L.T("Ten komputer"), there = plan.OtherComputer ?? L.T("Drugi komputer");
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        body.Children.Add(Label(L.T("Te rzeczy zmieniły się i tu, i tam. Wybierz, co ma zostać na obu komputerach. Pozostałe zmiany połączą się same."), size: 13));

        var head = Columns();
        // Pasek przewijania ma miejsce od początku, więc kolumny listy i nagłówka są równe.
        head.Margin = new Thickness(12, 6, 12 + Pieces.BarRoom, 6);
        head.Children.Add(Head(here, SharedSide.Here, 1));
        head.Children.Add(Head(there, SharedSide.There, 2));
        var list = new StackPanel();
        foreach (var c in plan.Conflicts) list.Children.Add(Item(c, here, there, first: list.Children.Count == 0));
        var line = new Border { Child = head, BorderThickness = new Thickness(0, 0, 0, 1) };
        line.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        DockPanel.SetDock(line, Dock.Top);
        var scroll = new ScrollViewer { Content = list, MaxHeight = 440, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Visible };
        var card = Card(new DockPanel { Children = { line, scroll } }, new Thickness(0));
        card.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(card);

        Hint.Text = L.T("Niewybrana wersja zostanie zastąpiona.");
        body.Children.Add(Buttons(Primary(L.T("Zapisz na obu"), () => DialogResult = true), Cancel()));
        SetBody(body);
    }

    static Grid Columns()
    {
        var grid = new Grid();
        foreach (var width in new[] { new GridLength(150), new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star) })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return grid;
    }

    DockPanel Head(string computer, SharedSide side, int column)
    {
        var name = Pieces.Line(computer, 13, bold: true);
        name.VerticalAlignment = VerticalAlignment.Center;
        var all = Pieces.Small(L.T("weź wszystko"));
        AutomationProperties.SetHelpText(all, computer);
        all.Click += (_, _) =>
        {
            foreach (var (_, here, there) in _rows) (side == SharedSide.Here ? here : there).IsChecked = true;
        };
        DockPanel.SetDock(all, Dock.Right);
        var cell = new DockPanel { Margin = new Thickness(0, 0, 20, 0), Children = { all, name } };
        Grid.SetColumn(cell, column);
        return cell;
    }

    /// <summary>Nazwa z wyborem, a pod nią różnice. Klika się całą wersję, a ta, która przepadnie, szarzeje.</summary>
    Border Item(SharedConflict c, string hereName, string thereName, bool first)
    {
        var name = char.ToUpper(c.Name[0]) + c.Name[1..];
        var grid = Columns();
        grid.Margin = new Thickness(12, 6, 12 + Pieces.BarRoom, 6);
        var title = Pieces.Line(name, 14, bold: true);
        Grid.SetColumnSpan(title, 3);
        void Add(FrameworkElement cell, int row, int column)
        {
            while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell); // układ: tabela powstaje raz, przed pokazaniem okna
        }
        Add(title, 0, 0);
        RadioButton Version(string computer, bool removed, Func<SharedDifference, string> value, int column)
        {
            var radio = new RadioButton { GroupName = c.Key, Content = SharedConflict.Choice(removed), MinHeight = 0, Height = 26, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(radio, $"{computer}, {name}: {SharedConflict.Choice(removed)}");
            Add(radio, 1, column);
            var texts = new List<TextBlock>();
            for (int i = 0; i < c.Differences.Count; i++)
            {
                var cell = Pieces.Line(value(c.Differences[i]), 13);
                cell.Background = Brushes.Transparent; // klikalna jest cała komórka, nie same litery
                cell.Cursor = Cursors.Hand;
                cell.Margin = new Thickness(0, 1, 10, 1);
                cell.MouseLeftButtonUp += (_, _) => radio.IsChecked = true;
                texts.Add(cell);
                Add(cell, i + 2, column);
            }
            void Color(bool chosen)
            {
                foreach (var t in texts) t.SetResourceReference(TextBlock.ForegroundProperty, chosen ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            }
            radio.Checked += (_, _) => Color(true);
            radio.Unchecked += (_, _) => Color(false);
            Color(false);
            return radio;
        }
        var (left, right) = (Version(hereName, c.RemovedHere, d => d.Here, 1), Version(thereName, c.RemovedThere, d => d.There, 2));
        for (int i = 0; i < c.Differences.Count; i++) Add(Pieces.Line(c.Differences[i].Label, 13, muted: true), i + 2, 0);
        left.IsChecked = true;
        _rows.Add((c.Key, left, right));
        var row = new Border { Child = grid, BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0) };
        row.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        return row;
    }

    /// <summary>Null = anulowano.</summary>
    public static IReadOnlyDictionary<string, SharedSide>? Ask(Window owner, SharedSettingsSync.Plan plan)
    {
        var dialog = new SharedConflictsDialog(plan) { Owner = owner };
        return dialog.ShowDialog() == true
            ? dialog._rows.ToDictionary(r => r.Key, r => r.There.IsChecked == true ? SharedSide.There : SharedSide.Here)
            : null;
    }
}
