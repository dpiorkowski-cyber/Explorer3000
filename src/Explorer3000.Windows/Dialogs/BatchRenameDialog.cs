using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Zmiana nazw wielu zaznaczonych elementów (F2 przy kilku zaznaczonych): wzór z numeracją, znajdź i zamień
/// (także wyrażenia regularne), wielkość liter, rozszerzenie. Podgląd „stara → nowa” liczy się na bieżąco.
/// </summary>
public sealed class BatchRenameDialog : DialogBase
{
    public List<RenameStep> Steps { get; private set; } = new();

    readonly List<(string Path, bool IsDirectory, DateTime Modified)> _items;
    readonly BatchRenameOptions _o = new();
    readonly TextBox _template, _find, _replace, _start, _digits, _ext;
    readonly CheckBox _regex, _matchCase, _changeExt;
    readonly ComboBox _case;
    readonly DataGrid _grid;
    readonly TextBlock _summary;
    readonly Button _ok;

    public BatchRenameDialog(IReadOnlyList<FileItem> items) : base(L.T($"Zmień nazwy ({items.Count})"), 760)
    {
        Height = 640;
        _items = items.Select(i => (i.FullPath, i.IsDirectory, i.Modified)).ToList();

        var body = new DockPanel { Margin = new Thickness(20, 4, 20, 18) };

        var form = new Grid { Margin = new Thickness(0, 6, 0, 10) };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        int row = 0;
        void Row(string label, UIElement content, UIElement? extra = null)
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = Label(label, size: 13);
            l.VerticalAlignment = VerticalAlignment.Center;
            l.Margin = new Thickness(0, 0, 8, 6);
            Grid.SetRow(l, row);
            form.Children.Add(l);
            if (content is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 0, 6);
            Grid.SetRow(content, row);
            Grid.SetColumn(content, 1);
            form.Children.Add(content);
            if (extra != null)
            {
                Grid.SetRow(extra, row);
                Grid.SetColumn(extra, 2);
                form.Children.Add(extra);
            }
            row++;
        }

        _template = new TextBox { Text = "{name}" };
        var help = Label(L.T("{name} nazwa · {n} numer · {date} data modyfikacji"), secondary: true, size: 12);
        help.VerticalAlignment = VerticalAlignment.Center;
        help.Margin = new Thickness(10, 0, 0, 6);
        Row(L.T("Wzór nazwy"), _template, help);

        _find = new TextBox();
        _regex = new CheckBox { Content = L.T("Wyrażenie regularne"), Margin = new Thickness(10, 0, 0, 6) };
        Row(L.T("Znajdź"), _find, _regex);
        _replace = new TextBox();
        _matchCase = new CheckBox { Content = L.T("Wielkość liter"), Margin = new Thickness(10, 0, 0, 6) };
        Row(L.T("Zamień na"), _replace, _matchCase);

        var num = new StackPanel { Orientation = Orientation.Horizontal };
        _start = new TextBox { Text = "1", Width = 70 };
        _digits = new TextBox { Text = "1", Width = 50 };
        num.Children.Add(_start);
        num.Children.Add(new TextBlock { Text = "  cyfr:  ", VerticalAlignment = VerticalAlignment.Center });
        num.Children.Add(_digits);
        Row(L.T("Numer od"), num);

        _case = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var c in new[] { L.T("bez zmian"), L.T("małe litery"), L.T("WIELKIE LITERY"), L.T("Każde Słowo Wielką") }) _case.Items.Add(c);
        _case.SelectedIndex = 0;
        Row(L.T("Wielkość liter"), _case);

        var extRow = new StackPanel { Orientation = Orientation.Horizontal };
        _changeExt = new CheckBox { Content = L.T("zmień na"), VerticalAlignment = VerticalAlignment.Center };
        _ext = new TextBox { Width = 110, Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
        extRow.Children.Add(_changeExt);
        extRow.Children.Add(_ext);
        extRow.Children.Add(new TextBlock { Text = L.T("  (puste - usuń rozszerzenie)"), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
        Row(L.T("Rozszerzenie"), extRow);

        DockPanel.SetDock(form, Dock.Top);
        body.Children.Add(form);

        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        _summary = Label("", secondary: true, size: 13);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        _ok = new Button { Content = L.T("Zmień nazwy"), MinWidth = 120, IsDefault = true };
        _ok.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _ok.Foreground = Brushes.White;
        _ok.Click += (_, _) => Accept();
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(_ok, Dock.Right);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_ok);
        buttons.Children.Add(_summary);
        body.Children.Add(buttons);

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserSortColumns = false,
            SelectionMode = DataGridSelectionMode.Single,
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Obecna nazwa"), Binding = new System.Windows.Data.Binding(nameof(BatchRenameRow.OldName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Nowa nazwa"), Binding = new System.Windows.Data.Binding(nameof(BatchRenameRow.NewName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Uwagi"), Binding = new System.Windows.Data.Binding(nameof(BatchRenameRow.Error)), Width = new DataGridLength(170) });
        body.Children.Add(_grid);
        SetBody(body);

        foreach (var tb in new[] { _template, _find, _replace, _start, _digits, _ext }) tb.TextChanged += (_, _) => Update();
        foreach (var cb in new[] { _regex, _matchCase }) { cb.Checked += (_, _) => Update(); cb.Unchecked += (_, _) => Update(); }
        _changeExt.Checked += (_, _) => { _ext.IsEnabled = true; Update(); };
        _changeExt.Unchecked += (_, _) => { _ext.IsEnabled = false; Update(); };
        _case.SelectionChanged += (_, _) => Update();
        Loaded += (_, _) => { _template.Focus(); _template.SelectAll(); };
        Update();
    }

    List<BatchRenameRow> _rows = new();

    void Update()
    {
        if (_grid == null) return;
        _o.Template = _template.Text;
        _o.Find = _find.Text;
        _o.Replace = _replace.Text;
        _o.Regex = _regex.IsChecked == true;
        _o.MatchCase = _matchCase.IsChecked == true;
        _o.Start = int.TryParse(_start.Text, out var s) ? s : 1;
        _o.Digits = int.TryParse(_digits.Text, out var d) ? d : 1;
        _o.Case = (RenameCase)Math.Max(0, _case.SelectedIndex);
        _o.Extension = _changeExt.IsChecked == true ? _ext.Text : null;
        _rows = BatchRename.Compute(_items, _o);
        _grid.ItemsSource = _rows;
        int changed = _rows.Count(r => r.Changed), errors = _rows.Count(r => r.Error != null);
        _summary.Text = errors > 0 ? L.T($"Zmienią się: {changed}. Z błędem (pominięte): {errors}.") : L.T($"Zmienią się: {changed} z {_rows.Count}.");
        _ok.IsEnabled = changed > 0;
    }

    void Accept()
    {
        Steps = BatchRename.Steps(_rows);
        DialogResult = Steps.Count > 0;
    }
}
