using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Explorer3000.Dialogs;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using ListBox = System.Windows.Controls.ListBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Controls;

/// <summary>
/// Kopie do wyboru po dniu i godzinie, bo tak szuka się ich po awarii („wczoraj wieczorem”). Numer migawki, komputer
/// i foldery są w dymku wiersza. Najnowsza jest na górze. Linux: <c>SnapshotTable</c>.
/// </summary>
public sealed class SnapshotTable : ContentControl
{
    static readonly double[] Widths = [0, 90, 130, 120]; // dzień bierze resztę
    readonly ListBox _list;
    readonly TextBlock _size;
    IReadOnlyList<ResticSnapshot> _all = [];

    /// <summary>Na środku pustej listy: dlaczego jest pusta i co dalej.</summary>
    public readonly ListMessage Empty = new();

    public event Action? Picked;

    public SnapshotTable(double height)
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _list = Pieces.Rows(height);
        ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Visible); // pojawiający się pasek zwężałby kolumny
        _list.SelectionChanged += (_, _) => Picked?.Invoke();
        var head = Cells(L.T("Dzień"), L.T("Godzina"), L.T("Ile temu"), L.T("Rozmiar"));
        foreach (var cell in head.Children.OfType<TextBlock>()) Mute(cell);
        head.Margin = new Thickness(12, 6, 12 + Pieces.BarRoom, 6);
        _size = Steady.Room((TextBlock)head.Children[3], L.T("Rozmiar"));
        var line = new Border { Child = head, BorderThickness = new Thickness(0, 0, 0, 1) };
        line.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        DockPanel.SetDock(line, Dock.Top);
        Content = DialogBase.Card(new DockPanel { Children = { line, new Grid { Children = { _list, Empty } } } }, new Thickness(0));
    }

    public ResticSnapshot? Selected => (_list.SelectedItem as FrameworkElement)?.Tag as ResticSnapshot;
    public int Count => _all.Count;

    /// <summary>Nowa lista; zaznacza najnowszą kopię, bo po nią przychodzi się najczęściej.</summary>
    public void Show(IReadOnlyList<ResticSnapshot> snapshots)
    {
        _all = snapshots;
        var now = DateTime.Now;
        var rows = new List<FrameworkElement>();
        for (int i = 0; i < snapshots.Count; i++) rows.Add(View(snapshots[i], i == 0 || snapshots[i - 1].Time.Date != snapshots[i].Time.Date, now));
        _list.ItemsSource = rows;
        _size.Text = snapshots.Any(s => s.Size != null) ? L.T("Rozmiar") : ""; // starszy restic go nie podaje
        if (rows.Count == 0) return;
        _list.SelectedIndex = 0;
        _list.ScrollIntoView(rows[0]);
    }

    static void Mute(TextBlock t) => t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

    /// <param name="first">Pierwszy wiersz swojego dnia: dzień jest wyróżniony, w następnych tylko przypomniany.</param>
    static Grid View(ResticSnapshot s, bool first, DateTime now)
    {
        var day = DayText.Day(s.Time, now);
        var view = Cells(day, s.Time.ToString("HH:mm"), DayText.Ago(s.Time, now), s.Size is { } size ? Fmt.Size(size) : "");
        view.Margin = new Thickness(0, 0, Pieces.BarRoom, 0);
        if (!first) Mute((TextBlock)view.Children[0]);
        view.Tag = s;
        view.Background = System.Windows.Media.Brushes.Transparent;
        view.ToolTip = L.T($"Migawka {s.ShortId}, komputer {s.Host}") + "\n" + string.Join("\n", s.Paths);
        AutomationProperties.SetName(view, $"{day} {s.Time:HH:mm}");
        return view;
    }

    static Grid Cells(params string[] texts)
    {
        var grid = new Grid();
        for (int i = 0; i < texts.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Widths[i] == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(Widths[i]) });
            var cell = Pieces.Line(texts[i], 13);
            if (i == 3) cell.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell); // układ: wiersz powstaje raz, kolumny mają stałą szerokość
        }
        return grid;
    }
}
