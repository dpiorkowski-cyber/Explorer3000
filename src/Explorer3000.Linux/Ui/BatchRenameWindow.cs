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

    /// <summary>Plan zmian (nazwy i ewentualnie starsze pliki do kosza) albo null po anulowaniu.</summary>
    public static async Task<ReplacePlan?> Ask(Window owner, IReadOnlyList<FileItem> items)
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
        ToolTip.SetTip(regex, L.T("Dla zaawansowanych: w polu „Znajdź” działa wzorzec regex, np. \\d+ to dowolna liczba"));
        Row(L.T("Znajdź"), find, regex);
        var replace = new TextBox();
        var matchCase = new CheckBox { Content = L.T("Rozróżniaj wielkość liter") };
        Row(L.T("Zamień na"), replace, matchCase);
        var start = new NumericUpDown { Value = 1, Minimum = 0, Maximum = 999999, Increment = 1, FormatString = "0", Width = 130 };
        var digits = new NumericUpDown { Value = 1, Minimum = 1, Maximum = 9, Increment = 1, FormatString = "0", Width = 110 };
        var num = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        num.Children.Add(start);
        num.Children.Add(new TextBlock { Text = L.T("cyfr:"), VerticalAlignment = VerticalAlignment.Center });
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

        const string Cols = "*,*,250";
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(Cols), Margin = new Thickness(0, 8, 0, 0) };
        void H(string t, int c) { var tb = Look.Text(t, 12, muted: true); Grid.SetColumn(tb, c); header.Children.Add(tb); }
        H(L.T("Obecna nazwa"), 0); H(L.T("Nowa nazwa"), 1); H(L.T("Uwagi"), 2);
        w.Body.Children.Add(header);
        var preview = new StackPanel { Spacing = 2 };
        w.Body.Children.Add(new Border
        {
            BorderBrush = Look.Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6),
            Child = new ScrollViewer { Content = preview, Height = 260 },
        });
        // Kolizje „plik na plik” (np. „pc (1).txt” → „pc.txt”): zastąpić starszy - za jednym razem albo w wierszu.
        var replaceAll = new CheckBox { Content = L.T("Gdy nowa nazwa jest już zajęta, zastąp starszy plik (starszy trafia do kosza, Ctrl+Z cofa)") };
        ToolTip.SetShowOnDisabled(replaceAll, true);
        w.Body.Children.Add(replaceAll);
        var summary = Steady.Line(Look.Text("", 13, muted: true));
        w.Body.Children.Add(summary);

        var replaceOlder = new HashSet<string>(PathUtil.Comparer);
        bool updatingAll = false;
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
            rows = BatchRename.Compute(list, o, replaceOlder);

            Render();
        }

        void Render()
        {
            var conflicts = rows.Where(r => r.CanReplaceOlder).ToList();
            replaceOlder.IntersectWith(conflicts.Select(r => r.From));
            replaceAll.IsEnabled = conflicts.Count > 0;
            ToolTip.SetTip(replaceAll, conflicts.Count > 0 ? null : L.T("Teraz niepotrzebne: żadna nowa nazwa nie jest zajęta przez inny plik"));
            updatingAll = true;
            replaceAll.IsChecked = conflicts.Count > 0 && conflicts.All(r => replaceOlder.Contains(r.From)) ? true
                : replaceOlder.Count == 0 ? false : null;
            updatingAll = false;

            preview.Children.Clear(); // układ: podgląd przewija się w polu o stałej wysokości, a każdy wiersz ma tę samą
            foreach (var r in rows.Take(MaxPreview))
            {
                bool replace = r.CanReplaceOlder && replaceOlder.Contains(r.From);
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions(Cols), Height = 28 };
                var a = new TextBlock { Text = PathUtil.Printable(r.OldName), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                // Zastąpienie: nowsza zostaje pod nazwą; gdy starsza jest ta zmieniana - ona idzie do kosza.
                var newText = replace && !r.OccupantIsOlder ? L.T("(do kosza, zostaje nowszy)") : PathUtil.Printable(r.NewName);
                var b = new TextBlock
                {
                    Text = newText, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = r.Changed || replace ? FontWeight.SemiBold : FontWeight.Normal,
                };
                Control e;
                if (r.CanReplaceOlder)
                {
                    // Jeden wiersz jak u pozostałych: powód jest w napisie i w dymku.
                    var box = new CheckBox { Content = new TextBlock { Text = L.T("nazwa zajęta, zastąp starszy"), Foreground = replace ? Look.Muted : Look.Error }, IsChecked = replace, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center };
                    ToolTip.SetTip(box, r.Error + "\n" + (r.OccupantIsOlder
                        ? L.T($"„{PathUtil.Printable(r.NewName)}” jest starszy - trafi do kosza, a ten plik przejmie nazwę.")
                        : L.T($"Ten plik jest starszy - trafi do kosza, a nowszy „{PathUtil.Printable(r.NewName)}” zostaje.")));
                    var from = r.From;
                    box.IsCheckedChanged += (_, _) =>
                    {
                        if (box.IsChecked == true) replaceOlder.Add(from);
                        else replaceOlder.Remove(from);
                        Update(); // zwolniona (albo z powrotem zajęta) nazwa zmienia też inne wiersze
                    };
                    e = box;
                }
                else e = new TextBlock { Text = r.Error ?? "", Foreground = Look.Error, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(b, 1);
                Grid.SetColumn(e, 2);
                a.Margin = b.Margin = new Thickness(0, 0, 10, 0);
                g.Children.Add(a);
                g.Children.Add(b);
                g.Children.Add(e);
                preview.Children.Add(g);
            }
            int changed = rows.Count(r => r.Changed), replaced = replaceOlder.Count;
            int errors = rows.Count(r => r.Error != null) - replaced;
            var text = errors > 0 ? L.T($"Zmienią się: {changed}. Z błędem (pominięte): {errors}.") : L.T($"Zmienią się: {changed} z {rows.Count}.");
            if (replaced > 0) text += " " + L.T($"Zastąpienie starszego pliku: {replaced}.");
            summary.Text = text + (rows.Count > MaxPreview ? L.T($" Podgląd pokazuje pierwsze {MaxPreview}.") : "");
            if (ok != null) ok.IsEnabled = changed + replaced > 0;
        }

        replaceAll.IsCheckedChanged += (_, _) =>
        {
            if (updatingAll || replaceAll.IsChecked == null) return;
            if (replaceAll.IsChecked == true) replaceOlder.UnionWith(rows.Where(r => r.CanReplaceOlder).Select(r => r.From));
            else replaceOlder.Clear();
            Update();
        };

        foreach (var tb in new[] { template, find, replace, ext }) tb.TextChanged += (_, _) => Update();
        foreach (var cb in new[] { regex, matchCase, changeExt }) cb.IsCheckedChanged += (_, _) => Update();
        start.ValueChanged += (_, _) => Update();
        digits.ValueChanged += (_, _) => Update();
        caseBox.SelectionChanged += (_, _) => Update();

        ReplacePlan? result = null;
        ok = w.AddButton(L.T("Zmień nazwy"), () =>
        {
            result = BatchRename.Plan(rows, replaceOlder);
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
