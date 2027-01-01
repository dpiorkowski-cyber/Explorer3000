using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Pytanie przed trwałym usunięciem: co zniknie, ile zajmuje i wyjście „Przenieś do kosza”.</summary>
static class DeleteDialog
{
    const int Shown = 8; // tyle elementów widać bez przewijania

    /// <param name="consequence">Zdanie pod pytaniem: dlaczego nie da się tego odzyskać.</param>
    /// <param name="canTrash">Pokazuje „Przenieś do kosza”. Nie ma go w koszu, na serwerze i gdy kosz przed chwilą odmówił.</param>
    public static async Task<DeleteAnswer> AskAsync(Window owner, string title, DeletePreview what, string consequence, bool canTrash = false, string? delete = null, string? cancel = null)
    {
        var w = new DialogWindow(title, 560);
        using var stop = new CancellationTokenSource();
        var measured = what.MeasureAsync(a => Dispatcher.UIThread.Post(a), stop.Token);
        await Task.WhenAny(what.Listed, Task.Delay(DeletePreview.FirstLook));

        var head = Steady.Line(new TextBlock { Text = what.Headline, FontSize = 15, FontWeight = FontWeight.SemiBold });
        what.Changed += () => head.Text = what.Headline;
        w.Body.Spacing = 6;
        w.Body.Children.Add(head);
        w.Body.Children.Add(new TextBlock { Text = consequence, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        w.Body.Children.Add(Names(what.Rows));

        var answer = DeleteAnswer.Cancel;
        void Answer(DeleteAnswer a)
        {
            answer = a;
            w.Close(true);
        }
        if (canTrash)
        {
            // Bezpieczne wyjście stoi osobno, po lewej: nie da się trafić w „Usuń trwale” zamiast niego.
            var trash = new Button { Content = L.T("Przenieś do kosza"), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            trash.Click += (_, _) => Answer(DeleteAnswer.Trash);
            w.AddLeft(trash);
        }
        w.AddButton(delete ?? L.T("Usuń trwale"), () => Answer(DeleteAnswer.Forever)).Classes.Add("danger");
        w.AddButton(cancel ?? L.T("Anuluj"), () => w.Close(false)).IsDefault = true;
        await w.ShowOverAsync(owner);
        stop.Cancel();
        await measured;
        return answer;
    }

    static Control Names(IReadOnlyList<DeleteRow> rows)
    {
        bool reasons = rows.Any(r => r.Reason.Length > 0);
        double height = reasons ? 46 : 28;
        var list = new ItemsControl
        {
            ItemsSource = rows,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<DeleteRow>((_, _) => Row(height, reasons), supportsRecycling: true),
        };
        var scroll = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, AllowAutoHide = false };
        // Liczba elementów się nie zmienia, więc wysokość wybiera się raz: kilka plików nie zostawia pustego pola.
        scroll.Height = height * Math.Min(rows.Count, Shown);
        return Look.Framed(scroll);
    }

    static Control Row(double height, bool reasons)
    {
        // Rodzaj elementu jest znany dopiero po zajrzeniu na dysk: obie ikony stoją w tym samym miejscu.
        var file = new Slot(Look.Icon(Look.FileGeo, Look.FileBrush), shown: true);
        var folder = new Slot(Look.Icon(Look.FolderGeo, Look.FolderBrush));
        file.Bind(Slot.ShownProperty, new Binding(nameof(DeleteRow.IsFolder)) { Mode = BindingMode.OneWay, Converter = BoolConverters.Not });
        folder.Bind(Slot.ShownProperty, new Binding(nameof(DeleteRow.IsFolder)) { Mode = BindingMode.OneWay });
        var icon = new Panel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Children = { file, folder } };
        var name = Steady.Line(new TextBlock());
        name.Bind(TextBlock.TextProperty, new Binding(nameof(DeleteRow.Name)) { Mode = BindingMode.OneTime });
        var size = Steady.Line(new TextBlock { Width = 170, TextAlignment = TextAlignment.Right, Margin = new Thickness(10, 0, 0, 0) });
        Steady.SameWidthDigits(size);
        size.Bind(TextBlock.TextProperty, new Binding(nameof(DeleteRow.SizeText)) { Mode = BindingMode.OneWay });
        var line = new DockPanel();
        DockPanel.SetDock(size, Dock.Right);
        line.Children.Add(size);
        line.Children.Add(name);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { line } };
        if (reasons)
        {
            var why = Steady.Line(Look.Text("", 12, muted: true));
            why.Bind(TextBlock.TextProperty, new Binding(nameof(DeleteRow.Reason)) { Mode = BindingMode.OneTime });
            text.Children.Add(why);
        }
        var row = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], Height = height, Margin = new Thickness(6, 0, 10, 0) };
        Grid.SetColumn(text, 1);
        row.Children.Add(icon);
        row.Children.Add(text);
        return row;
    }
}
