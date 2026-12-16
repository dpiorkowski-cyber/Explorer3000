using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Zmiana nazw wielu zaznaczonych elementów (F2 przy kilku zaznaczonych): wzór z numeracją, znajdź i zamień
/// (także wyrażenia regularne), wielkość liter, rozszerzenie. Podgląd „stara → nowa” liczy się na bieżąco.
/// </summary>
public static class BatchRenameWindow
{
    const int MaxPreview = 500;

    public static async Task<List<RenameStep>?> Ask(Window owner, IReadOnlyList<FileItem> items)
    {
        var w = new DialogWindow(L.T($"Zmień nazwy ({items.Count})"), 780);
        var list = items.Select(i => (i.FullPath, i.IsDirectory, i.Modified)).ToList();
        var o = new BatchRenameOptions();

        var form = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*,Auto"), RowSpacing = 6, ColumnSpacing = 8 };
        int row = 0;
        void Row(string label, Control content, Control? extra = null)
        {
            form.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Look.Text(label, 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(l, row);
            form.Children.Add(l);
            Grid.SetRow(content, row);
            Grid.SetColumn(content, 1);
            form.Children.Add(content);
            if (extra != null)
            {
                extra.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(extra, row);
                Grid.SetColumn(extra, 2);
                form.Children.Add(extra);
            }
            row++;
        }

        var template = new TextBox { Text = "{name}" };
        Row(L.T("Wzór nazwy"), template, Look.Text(L.T("{name} nazwa · {n} numer · {date} data"), 12, muted: true));
        var find = new TextBox();
        var regex = new CheckBox { Content = L.T("Wyrażenie regularne") };
        Row(L.T("Znajdź"), find, regex);
        var replace = new TextBox();
        var matchCase = new CheckBox { Content = L.T("Wielkość liter") };
        Row(L.T("Zamień na"), replace, matchCase);
        var start = new NumericUpDown { Value = 1, Minimum = 0, Maximum = 999999, Increment = 1, FormatString = "0", Width = 130 };
        var digits = new NumericUpDown { Value = 1, Minimum = 1, Maximum = 9, Increment = 1, FormatString = "0", Width = 110 };
        var num = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        num.Children.Add(start);
        num.Children.Add(new TextBlock { Text = "cyfr:", VerticalAlignment = VerticalAlignment.Center });
        num.Children.Add(digits);
        Row(L.T("Numer od"), num);
        var caseBox = new ComboBox { ItemsSource = new[] { L.T("bez zmian"), L.T("małe litery"), L.T("WIELKIE LITERY"), L.T("Każde Słowo Wielką") }, SelectedIndex = 0, Width = 220 };
        Row(L.T("Wielkość liter"), caseBox);
        var changeExt = new CheckBox { Content = L.T("zmień na") };
        var ext = new TextBox { Width = 120, IsEnabled = false };
        var extRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        extRow.Children.Add(changeExt);
        extRow.Children.Add(ext);
        extRow.Children.Add(new TextBlock { Text = L.T("(puste - usuń rozszerzenie)"), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
        Row(L.T("Rozszerzenie"), extRow);
        w.Body.Children.Add(form);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,170"), Margin = new Thickness(0, 8, 0, 0) };
        void H(string t, int c) { var tb = Look.Text(t, 12, muted: true); Grid.SetColumn(tb, c); header.Children.Add(tb); }
        H(L.T("Obecna nazwa"), 0); H(L.T("Nowa nazwa"), 1); H(L.T("Uwagi"), 2);
        w.Body.Children.Add(header);
        var preview = new StackPanel { Spacing = 2 };
        w.Body.Children.Add(new Border
        {
            BorderBrush = Look.Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6),
            Child = new ScrollViewer { Content = preview, Height = 260 },
        });
        var summary = Look.Text("", 13, muted: true);
        w.Body.Children.Add(summary);

        List<BatchRenameRow> rows = new();
        Button? ok = null;
        void Update()
        {
            o.Template = template.Text ?? "";
            o.Find = find.Text ?? "";
            o.Replace = replace.Text ?? "";
            o.Regex = regex.IsChecked == true;
            o.MatchCase = matchCase.IsChecked == true;
            o.Start = (int)(start.Value ?? 1);
            o.Digits = (int)(digits.Value ?? 1);
            o.Case = (RenameCase)Math.Max(0, caseBox.SelectedIndex);
            o.Extension = changeExt.IsChecked == true ? ext.Text ?? "" : null;
            ext.IsEnabled = changeExt.IsChecked == true;
            rows = BatchRename.Compute(list, o);

            preview.Children.Clear();
            foreach (var r in rows.Take(MaxPreview))
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,170") };
                var a = new TextBlock { Text = r.OldName, TextTrimming = TextTrimming.CharacterEllipsis };
                var b = new TextBlock { Text = r.NewName, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = r.Changed ? FontWeight.SemiBold : FontWeight.Normal };
                var e = new TextBlock { Text = r.Error ?? "", Foreground = Brushes.IndianRed, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(b, 1);
                Grid.SetColumn(e, 2);
                g.Children.Add(a);
                g.Children.Add(b);
                g.Children.Add(e);
                preview.Children.Add(g);
            }
            int changed = rows.Count(r => r.Changed), errors = rows.Count(r => r.Error != null);
            summary.Text = (errors > 0 ? L.T($"Zmienią się: {changed}. Z błędem (pominięte): {errors}.") : L.T($"Zmienią się: {changed} z {rows.Count}."))
                           + (rows.Count > MaxPreview ? L.T($" Podgląd pokazuje pierwsze {MaxPreview}.") : "");
            if (ok != null) ok.IsEnabled = changed > 0;
        }

        foreach (var tb in new[] { template, find, replace, ext }) tb.TextChanged += (_, _) => Update();
        foreach (var cb in new[] { regex, matchCase, changeExt }) cb.IsCheckedChanged += (_, _) => Update();
        start.ValueChanged += (_, _) => Update();
        digits.ValueChanged += (_, _) => Update();
        caseBox.SelectionChanged += (_, _) => Update();

        List<RenameStep>? result = null;
        ok = w.AddButton(L.T("Zmień nazwy"), () =>
        {
            result = BatchRename.Steps(rows);
            w.Close(true);
        }, primary: true);
        w.AddButton(L.T("Anuluj"), () => w.Close(false));
        w.Opened += (_, _) =>
        {
            template.Focus();
            template.SelectAll();
        };
        Update();
        return await w.ShowDialog<bool>(owner) ? result : null;
    }
}
