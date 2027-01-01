using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Explorer3000.Controls;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>Pytanie przed trwałym usunięciem: co zniknie, ile zajmuje i wyjście „Przenieś do kosza”. Linux: <c>Ui/DeleteDialog.cs</c>.</summary>
public sealed class DeleteDialog : DialogBase
{
    const double RowHeight = 28;
    const int Shown = 8; // tyle elementów widać bez przewijania

    DeleteAnswer _answer = DeleteAnswer.Cancel;

    /// <param name="consequence">Zdanie pod pytaniem: dlaczego nie da się tego odzyskać.</param>
    /// <param name="canTrash">Pokazuje „Przenieś do kosza”. Nie ma go na serwerze i na dysku bez kosza.</param>
    public static async Task<DeleteAnswer> AskAsync(Window owner, string title, DeletePreview what, string consequence, bool canTrash = false)
    {
        using var stop = new CancellationTokenSource();
        var measured = what.MeasureAsync(a => owner.Dispatcher.InvokeAsync(a), stop.Token);
        await Task.WhenAny(what.Listed, Task.Delay(DeletePreview.FirstLook));
        var dialog = new DeleteDialog(title, what, consequence, canTrash) { Owner = owner };
        dialog.ShowDialog();
        stop.Cancel();
        await measured;
        return dialog._answer;
    }

    DeleteDialog(string title, DeletePreview what, string consequence, bool canTrash) : base(title, 600)
    {
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var head = Steady.Line(Label(what.Headline, size: 15));
        head.FontWeight = FontWeights.SemiBold;
        what.Changed += () => head.Text = what.Headline;
        var why = Label(consequence);
        why.Margin = new Thickness(0, 6, 0, 12);

        void Answer(DeleteAnswer a)
        {
            _answer = a;
            DialogResult = true;
        }
        var cancel = Cancel();
        cancel.IsDefault = true;
        Loaded += (_, _) => cancel.Focus();
        var footer = new DockPanel();
        if (canTrash)
        {
            // Bezpieczne wyjście stoi osobno, po lewej: nie da się trafić w „Usuń trwale” zamiast niego.
            var trash = Button(L.T("Przenieś do kosza"), () => Answer(DeleteAnswer.Trash));
            trash.Margin = new Thickness(0, 16, 0, 0);
            DockPanel.SetDock(trash, Dock.Left);
            footer.Children.Add(trash);
        }
        footer.Children.Add(Buttons(Danger(L.T("Usuń trwale"), () => Answer(DeleteAnswer.Forever)), cancel));
        SetBody(new StackPanel { Margin = new Thickness(20, 4, 20, 20), Children = { head, why, Card(Names(what.Rows), new Thickness(4)), footer } });
    }

    // Liczba elementów się nie zmienia, więc wysokość wybiera się raz: kilka plików nie zostawia pustego pola.
    static ListBox Names(IReadOnlyList<DeleteRow> rows) => Pieces.ReadOnlyRows(rows, RowTemplate, RowHeight * Math.Min(rows.Count, Shown) + 2);

    static readonly DataTemplate RowTemplate = BuildRow();

    static DataTemplate BuildRow()
    {
        var icon = new FrameworkElementFactory(typeof(Image));
        icon.SetValue(WidthProperty, 16.0);
        icon.SetValue(HeightProperty, 16.0);
        icon.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
        icon.SetBinding(Image.SourceProperty, new MultiBinding
        {
            Converter = new IconOf(),
            Bindings = { new Binding(nameof(DeleteRow.Name)) { Mode = BindingMode.OneTime }, new Binding(nameof(DeleteRow.IsFolder)) { Mode = BindingMode.OneWay } },
        });
        var size = Text(nameof(DeleteRow.SizeText), BindingMode.OneWay);
        size.SetValue(WidthProperty, 180.0);
        size.SetValue(MarginProperty, new Thickness(10, 0, 0, 0));
        size.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
        size.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        size.SetValue(DockPanel.DockProperty, Dock.Right);
        size.SetValue(Steady.LiveProperty, true);
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetValue(HeightProperty, RowHeight);
        row.AppendChild(icon);
        row.AppendChild(size);
        row.AppendChild(Text(nameof(DeleteRow.Name), BindingMode.OneTime));
        return new DataTemplate(typeof(DeleteRow)) { VisualTree = row };
    }

    static FrameworkElementFactory Text(string property, BindingMode mode)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(property) { Mode = mode });
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        return text;
    }

    sealed class IconOf : IMultiValueConverter
    {
        public object? Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            values is [string name, bool folder] ? ShellInfo.Get(name, folder).Icon : null;

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
