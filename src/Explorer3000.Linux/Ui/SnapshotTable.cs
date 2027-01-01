using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Kopie do wyboru po dniu i godzinie, bo tak szuka się ich po awarii („wczoraj wieczorem”). Numer migawki, komputer
/// i foldery są w dymku wiersza. Najnowsza jest na górze.
/// </summary>
public sealed class SnapshotTable : Border
{
    const string Columns = "*,90,130,120";
    readonly ListBox _list;
    readonly TextBlock _size;
    IReadOnlyList<ResticSnapshot> _all = [];

    /// <summary>Na środku pustej listy: dlaczego jest pusta i co dalej.</summary>
    public readonly ListMessage Empty = new();

    public event Action? Picked;

    public SnapshotTable(double height)
    {
        var now = DateTime.Now;
        _list = new ListBox { Height = height, Background = Brushes.Transparent, ItemTemplate = new FuncDataTemplate<Row>((r, _) => r == null ? null : View(r, now)) };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
        {
            Setters = { new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(12, 5)), new Avalonia.Styling.Setter(MinHeightProperty, 0.0) },
        });
        _list.SelectionChanged += (_, _) => Picked?.Invoke();
        var head = Cells(L.T("Dzień"), L.T("Godzina"), L.T("Ile temu"), L.T("Rozmiar"), t => t.Foreground = Look.Muted);
        head.Margin = new Thickness(12, 6);
        _size = Steady.Room((TextBlock)head.Children[3], L.T("Rozmiar"));
        var line = new Border { Child = head, BorderBrush = Look.Stroke, BorderThickness = new Thickness(0, 0, 0, 1) };
        DockPanel.SetDock(line, Dock.Top);
        CornerRadius = new CornerRadius(6);
        BorderBrush = Look.Stroke;
        BorderThickness = new Thickness(1);
        Background = Look.Card;
        Child = new DockPanel { Children = { line, new Panel { Children = { _list, Empty } } } };
    }

    /// <param name="First">Pierwszy wiersz swojego dnia: dzień jest wyróżniony, w następnych tylko przypomniany.</param>
    sealed record Row(ResticSnapshot Snapshot, bool First);

    public ResticSnapshot? Selected => (_list.SelectedItem as Row)?.Snapshot;
    public int Count => _all.Count;

    /// <summary>Nowa lista; zaznacza najnowszą kopię, bo po nią przychodzi się najczęściej.</summary>
    public void Show(IReadOnlyList<ResticSnapshot> snapshots)
    {
        _all = snapshots;
        var rows = new List<Row>();
        foreach (var s in snapshots) rows.Add(new Row(s, rows.Count == 0 || rows[^1].Snapshot.Time.Date != s.Time.Date));
        _list.ItemsSource = rows;
        _size.Text = snapshots.Any(s => s.Size != null) ? L.T("Rozmiar") : ""; // starszy restic go nie podaje
        if (rows.Count == 0) return;
        _list.SelectedIndex = 0;
        _list.ScrollIntoView(0);
    }

    static Control View(Row row, DateTime now)
    {
        var s = row.Snapshot;
        var day = DayText.Day(s.Time, now);
        var view = Cells(day, s.Time.ToString("HH:mm"), DayText.Ago(s.Time, now), s.Size is { } size ? Fmt.Size(size) : "", null);
        if (!row.First) ((TextBlock)view.Children[0]).Foreground = Look.Muted;
        ToolTip.SetTip(view, L.T($"Migawka {s.ShortId}, komputer {s.Host}") + "\n" + string.Join("\n", s.Paths));
        AutomationProperties.SetName(view, $"{day} {s.Time:HH:mm}");
        return view;
    }

    static Grid Cells(string day, string hour, string ago, string size, Action<TextBlock>? style)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Background = Brushes.Transparent };
        foreach (var text in new[] { day, hour, ago, size })
        {
            var cell = Pieces.Line(text, 13);
            if (grid.Children.Count == 3) cell.TextAlignment = TextAlignment.Right;
            style?.Invoke(cell);
            Grid.SetColumn(cell, grid.Children.Count);
            grid.Children.Add(cell); // układ: wiersz powstaje raz, kolumny mają stałą szerokość
        }
        return grid;
    }
}
