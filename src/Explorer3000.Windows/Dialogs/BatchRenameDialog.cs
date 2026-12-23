using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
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
    /// <summary>Zmiany nazw i starsze pliki do Kosza („zastąp starszy plik” przy kolizji).</summary>
    public ReplacePlan Plan { get; private set; } = new(new(), new());

    /// <summary>Wiersz podglądu z wyborem „zastąp starszy plik” (kolumna Uwagi).</summary>
    sealed class RowView : INotifyPropertyChanged
    {
        readonly BatchRenameDialog _owner;
        public BatchRenameRow Row { get; private set; }
        public RowView(BatchRenameDialog owner, BatchRenameRow row) { _owner = owner; Row = row; }
        public string OldName => PathUtil.Printable(Row.OldName);
        public string NewName => Replace && !Row.OccupantIsOlder ? L.T("(do kosza, zostaje nowszy)") : PathUtil.Printable(Row.NewName);
        public string Notes => Row.Error ?? "";
        public Visibility ReplaceVisibility => Row.CanReplaceOlder ? Visibility.Visible : Visibility.Collapsed;
        public string ReplaceLabel => L.T("zastąp starszy plik");
        public string ReplaceTip => Row.OccupantIsOlder
            ? L.T($"„{PathUtil.Printable(Row.NewName)}” jest starszy - trafi do kosza, a ten plik przejmie nazwę.")
            : L.T($"Ten plik jest starszy - trafi do kosza, a nowszy „{PathUtil.Printable(Row.NewName)}” zostaje.");
        public bool Replace
        {
            get => _owner._replaceOlder.Contains(Row.From);
            set
            {
                if (value) _owner._replaceOlder.Add(Row.From);
                else _owner._replaceOlder.Remove(Row.From);
                _owner.Recompute();
            }
        }
        public void Show(BatchRenameRow row)
        {
            Row = row;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("")); // wszystkie właściwości
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly HashSet<string> _replaceOlder = new(PathUtil.Comparer);
    readonly CheckBox _replaceAll;
    List<RowView> _views = new();
    bool _updatingAll;

    // Komórka „Uwagi”: komunikat i - przy kolizji plik na plik - pole „zastąp starszy plik”.
    const string NotesTemplate =
        "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
        "<StackPanel>" +
        "<TextBlock Text=\"{Binding Notes}\" Foreground=\"IndianRed\" TextTrimming=\"CharacterEllipsis\"/>" +
        "<CheckBox Content=\"{Binding ReplaceLabel}\" ToolTip=\"{Binding ReplaceTip}\" Visibility=\"{Binding ReplaceVisibility}\" " +
        "IsChecked=\"{Binding Replace, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"/>" +
        "</StackPanel></DataTemplate>";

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
        num.Children.Add(new TextBlock { Text = "  " + L.T("cyfr:") + "  ", VerticalAlignment = VerticalAlignment.Center });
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
        Grid.SetColumnSpan(extRow, 2); // podpowiedź obok pola nie mieści się w samej środkowej kolumnie

        DockPanel.SetDock(form, Dock.Top);
        body.Children.Add(form);

        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        _summary = Label("", secondary: true, size: 13);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        _ok = new Button { Content = L.T("Zmień nazwy"), MinWidth = 120, IsDefault = true };
        _ok.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _ok.Foreground = Look.OnAccent;
        _ok.Click += (_, _) => Accept();
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(_ok, Dock.Right);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_ok);
        buttons.Children.Add(_summary);
        body.Children.Add(buttons);

        // Kolizje „plik na plik” (np. „pc (1).txt” → „pc.txt”): zastąpić starszy - za jednym razem albo w wierszu.
        _replaceAll = new CheckBox
        {
            Content = L.T("Przy kolizji z istniejącym plikiem zastąp starszy plik (starszy trafia do kosza, Ctrl+Z cofa)"),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            IsThreeState = false,
        };
        _replaceAll.Click += (_, _) =>
        {
            if (_updatingAll) return;
            bool on = _replaceAll.IsChecked == true;
            foreach (var v in _views.Where(v => v.Row.CanReplaceOlder))
            {
                if (on) _replaceOlder.Add(v.Row.From);
                else _replaceOlder.Remove(v.Row.From);
            }
            Recompute();
        };
        DockPanel.SetDock(_replaceAll, Dock.Bottom);
        body.Children.Add(_replaceAll);

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserSortColumns = false,
            SelectionMode = DataGridSelectionMode.Single,
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Obecna nazwa"), Binding = new System.Windows.Data.Binding(nameof(RowView.OldName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = L.T("Nowa nazwa"), Binding = new System.Windows.Data.Binding(nameof(RowView.NewName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTemplateColumn { Header = L.T("Uwagi"), CellTemplate = (DataTemplate)XamlReader.Parse(NotesTemplate), Width = new DataGridLength(230) });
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
        _rows = BatchRename.Compute(_items, _o, _replaceOlder);
        _replaceOlder.IntersectWith(_rows.Where(r => r.CanReplaceOlder).Select(r => r.From));
        _views = _rows.Select(r => new RowView(this, r)).ToList();
        _grid.ItemsSource = _views;
        UpdateSummary();
    }

    /// <summary>Po zmianie „zastąp starszy plik”: zwolniona (albo z powrotem zajęta) nazwa zmienia też inne wiersze.</summary>
    void Recompute()
    {
        _rows = BatchRename.Compute(_items, _o, _replaceOlder);
        for (int i = 0; i < _views.Count; i++) _views[i].Show(_rows[i]);
        UpdateSummary();
    }

    void UpdateSummary()
    {
        var conflicts = _rows.Where(r => r.CanReplaceOlder).ToList();
        _replaceAll.Visibility = conflicts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _updatingAll = true;
        _replaceAll.IsChecked = conflicts.Count > 0 && conflicts.All(r => _replaceOlder.Contains(r.From));
        _updatingAll = false;
        int changed = _rows.Count(r => r.Changed), replaced = _replaceOlder.Count;
        int errors = _rows.Count(r => r.Error != null) - replaced;
        var text = errors > 0 ? L.T($"Zmienią się: {changed}. Z błędem (pominięte): {errors}.") : L.T($"Zmienią się: {changed} z {_rows.Count}.");
        if (replaced > 0) text += " " + L.T($"Zastąpienie starszego pliku: {replaced}.");
        _summary.Text = text;
        _ok.IsEnabled = changed + replaced > 0;
    }

    void Accept()
    {
        Plan = BatchRename.Plan(_rows, _replaceOlder);
        DialogResult = Plan.Steps.Count + Plan.ToTrash.Count > 0;
    }
}
