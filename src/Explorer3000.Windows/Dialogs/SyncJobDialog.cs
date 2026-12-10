using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace Explorer3000.Dialogs;

/// <summary>
/// Kreator i edycja zadania synchronizacji: nazwa, rodzaj (z opisem), pary folderów, wykluczenia, harmonogram.
/// Zmienia zadanie dopiero po „Zapisz” (praca na kopii).
/// </summary>
public sealed class SyncJobDialog : DialogBase
{
    public SyncJob Result { get; private set; }

    readonly TextBox _name = new();
    readonly RadioButton[] _modes;
    readonly TextBlock _modeHelp;
    readonly StackPanel _pairs = new();
    readonly List<(TextBox Left, TextBox Right)> _pairBoxes = new();
    readonly TextBox _excludes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinLines = 4, MaxLines = 8, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };
    readonly CheckBox _scheduleOn = new() { Content = "Uruchamiaj automatycznie (Harmonogram zadań Windows)" };
    readonly ComboBox _kind = new() { MinWidth = 150 };
    readonly TextBox _time = new() { Width = 70 };
    readonly ComboBox _day = new() { MinWidth = 130 };
    readonly TextBlock _scheduleWarn;
    readonly TextBlock _error;

    public SyncJobDialog(SyncJob? job) : base(job == null ? "Nowe zadanie synchronizacji" : "Zadanie synchronizacji", 720)
    {
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        bool isNew = job == null;
        var src = job ?? new SyncJob { Excludes = SyncJob.DefaultExcludes() };
        Result = src;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        // --- nazwa
        body.Children.Add(Header("Nazwa"));
        _name.Text = src.Name;
        body.Children.Add(_name);

        // --- rodzaj
        body.Children.Add(Header("Rodzaj synchronizacji"));
        var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
        _modes = new[] { SyncMode.Mirror, SyncMode.TwoWay, SyncMode.Update }.Select(m =>
        {
            var rb = new RadioButton
            {
                Content = m switch { SyncMode.Mirror => "Lustrzana  →", SyncMode.TwoWay => "Obustronna  ⇄", _ => "Uaktualnij  ↗" },
                Tag = m,
                GroupName = "mode",
                Margin = new Thickness(0, 0, 18, 0),
                IsChecked = src.Mode == m,
            };
            rb.Checked += (_, _) => UpdateHelp();
            modeRow.Children.Add(rb);
            return rb;
        }).ToArray();
        body.Children.Add(modeRow);
        _modeHelp = Label("", secondary: true, size: 13);
        _modeHelp.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(_modeHelp);

        // --- pary
        body.Children.Add(Header("Foldery (lewy → prawy)"));
        body.Children.Add(_pairs);
        foreach (var p in src.Pairs) AddPair(p.Left, p.Right);
        if (_pairBoxes.Count == 0) AddPair("", "");
        var addPair = new Button { Content = "+ Dodaj parę folderów", Margin = new Thickness(0, 4, 0, 0) };
        addPair.Click += (_, _) => AddPair("", "");
        body.Children.Add(addPair);

        // --- wykluczenia
        body.Children.Add(Header("Wykluczenia (jedno w wierszu, składnia FreeFileSync)"));
        var exHelp = Label(@"\Folder\ - folder w korzeniu pary,  *\thumbs.db - plik w każdym miejscu,  *.tmp - po rozszerzeniu", secondary: true, size: 12);
        exHelp.Margin = new Thickness(0, 0, 0, 4);
        body.Children.Add(exHelp);
        _excludes.Text = string.Join(Environment.NewLine, src.Excludes);
        body.Children.Add(_excludes);

        // --- harmonogram
        body.Children.Add(Header("Harmonogram"));
        body.Children.Add(_scheduleOn);
        var sched = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(26, 6, 0, 0) };
        _kind.Items.Add("codziennie");
        _kind.Items.Add("co tydzień");
        _kind.Items.Add("przy logowaniu");
        foreach (var d in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday })
            _day.Items.Add(new ComboBoxItem { Content = SyncSchedule.DayName(d), Tag = d });
        var s = src.Schedule ?? new SyncSchedule();
        _scheduleOn.IsChecked = src.Schedule != null;
        _kind.SelectedIndex = (int)s.Kind;
        _time.Text = $"{s.ParsedTime().Hour:00}:{s.ParsedTime().Minute:00}";
        _day.SelectedItem = _day.Items.Cast<ComboBoxItem>().First(i => (DayOfWeek)i.Tag == s.Day);
        var at = Label("o", size: 14);
        at.VerticalAlignment = VerticalAlignment.Center;
        at.Margin = new Thickness(10, 0, 6, 0);
        _day.Margin = new Thickness(10, 0, 0, 0);
        sched.Children.Add(_kind);
        sched.Children.Add(_day);
        sched.Children.Add(at);
        sched.Children.Add(_time);
        body.Children.Add(sched);
        _scheduleWarn = Label("", size: 13);
        _scheduleWarn.Margin = new Thickness(26, 6, 0, 0);
        _scheduleWarn.Foreground = new SolidColorBrush(Color.FromRgb(0xD9, 0x82, 0x2B));
        body.Children.Add(_scheduleWarn);
        _scheduleOn.Checked += (_, _) => UpdateHelp();
        _scheduleOn.Unchecked += (_, _) => UpdateHelp();
        _kind.SelectionChanged += (_, _) => UpdateHelp();

        // --- przyciski
        _error = Label("", size: 13);
        _error.Foreground = Brushes.IndianRed;
        _error.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var save = new Button { Content = isNew ? "Utwórz" : "Zapisz", MinWidth = 100, IsDefault = true };
        save.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        save.Foreground = Brushes.White;
        var cancel = new Button { Content = "Anuluj", MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => Save();
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);

        SetBody(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        UpdateHelp();
        Loaded += (_, _) =>
        {
            if (isNew && _pairBoxes[0].Left.Text.Length == 0) _pairBoxes[0].Left.Focus();
            else _name.Focus();
        };
    }

    SyncMode Mode => (SyncMode)_modes.First(r => r.IsChecked == true).Tag;

    static TextBlock Header(string text)
    {
        var t = Label(text);
        t.FontWeight = FontWeights.SemiBold;
        t.Margin = new Thickness(0, 14, 0, 6);
        return t;
    }

    void UpdateHelp()
    {
        if (_modes == null || _modeHelp == null) return;
        _modeHelp.Text = SyncRunner.ModeDescription(Mode) + " Usunięte i nadpisane pliki trafiają do Kosza.";
        bool on = _scheduleOn.IsChecked == true;
        _kind.IsEnabled = _time.IsEnabled = _day.IsEnabled = on;
        _day.Visibility = _kind.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        _time.Visibility = _kind.SelectedIndex == 2 ? Visibility.Collapsed : Visibility.Visible;
        _scheduleWarn.Text = on && Mode != SyncMode.Update
            ? "Uwaga: z harmonogramu synchronizacja biegnie bez podglądu i bez pytania, a usuwa pliki (do Kosza). Zabezpieczenia: para jest pomijana, gdy folder źródłowy nie istnieje albo jest nagle pusty."
            : "";
        _scheduleWarn.Visibility = _scheduleWarn.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void AddPair(string left, string right)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var l = new TextBox { Text = left, ToolTip = "Lewy folder" };
        var r = new TextBox { Text = right, ToolTip = "Prawy folder" };
        Button Browse(TextBox target)
        {
            var b = new Button { Content = "…", Margin = new Thickness(4, 0, 0, 0), ToolTip = "Wybierz folder" };
            b.Click += (_, _) =>
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Wybierz folder" };
                if (Directory.Exists(target.Text)) dlg.InitialDirectory = target.Text;
                if (dlg.ShowDialog(this) == true)
                {
                    target.Text = dlg.FolderName;
                    if (_name.Text.Trim().Length == 0 && target == l) _name.Text = Path.GetFileName(dlg.FolderName.TrimEnd('\\')) is { Length: > 0 } n ? n : dlg.FolderName;
                }
            };
            return b;
        }
        var arrow = new TextBlock { Text = "→", Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 16 };
        arrow.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var remove = new Button { Content = "✕", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Usuń parę" };
        var entry = (l, r);
        remove.Click += (_, _) =>
        {
            if (_pairBoxes.Count <= 1)
            {
                l.Text = r.Text = "";
                return;
            }
            _pairBoxes.Remove(entry);
            _pairs.Children.Remove(grid);
        };

        void Put(UIElement e, int col)
        {
            Grid.SetColumn(e, col);
            grid.Children.Add(e);
        }
        Put(l, 0);
        Put(Browse(l), 1);
        Put(arrow, 2);
        Put(r, 3);
        Put(Browse(r), 4);
        Put(remove, 5);
        _pairs.Children.Add(grid);
        _pairBoxes.Add(entry);
    }

    void Save()
    {
        var pairs = _pairBoxes
            .Select(p => new SyncPair { Left = p.Left.Text.Trim().Trim('"'), Right = p.Right.Text.Trim().Trim('"') })
            .Where(p => p.Left.Length > 0 || p.Right.Length > 0)
            .ToList();
        string? error = null;
        if (pairs.Count == 0) error = "Podaj co najmniej jedną parę folderów.";
        else if (pairs.Any(p => p.Left.Length == 0 || p.Right.Length == 0)) error = "Każda para potrzebuje lewego i prawego folderu.";
        else if (pairs.Any(p => !Path.IsPathFullyQualified(p.Left) || !Path.IsPathFullyQualified(p.Right))) error = "Podaj pełne ścieżki (np. C:\\Users\\...\\Dokumenty).";
        else if (pairs.Any(p => PathUtil.IsSameOrInside(p.Left, p.Right) || PathUtil.IsSameOrInside(p.Right, p.Left))) error = "Foldery w parze nie mogą leżeć jeden w drugim.";
        else if (pairs.Any(p => !Directory.Exists(p.Left))) error = "Lewy folder nie istnieje: " + pairs.First(p => !Directory.Exists(p.Left)).Left;

        SyncSchedule? schedule = null;
        if (error == null && _scheduleOn.IsChecked == true)
        {
            schedule = new SyncSchedule
            {
                Kind = (SyncScheduleKind)Math.Max(0, _kind.SelectedIndex),
                Time = _time.Text.Trim(),
                Day = (DayOfWeek)((ComboBoxItem)_day.SelectedItem).Tag,
            };
            var t = System.Text.RegularExpressions.Regex.Match(schedule.Time, @"^(\d{1,2})[:.](\d{2})$");
            if (schedule.Kind != SyncScheduleKind.AtLogon &&
                (!t.Success || int.Parse(t.Groups[1].Value) > 23 || int.Parse(t.Groups[2].Value) > 59))
                error = "Godzina w formacie GG:MM, np. 21:00.";
            else if (t.Success)
                schedule.Time = $"{int.Parse(t.Groups[1].Value):00}:{t.Groups[2].Value}";
        }
        if (error != null)
        {
            _error.Text = error;
            return;
        }

        var name = _name.Text.Trim();
        if (name.Length == 0) name = Path.GetFileName(pairs[0].Left.TrimEnd('\\')) is { Length: > 0 } n ? n : pairs[0].Left;
        Result = new SyncJob
        {
            Id = Result.Id,
            Name = name,
            Mode = Mode,
            Pairs = pairs,
            Excludes = _excludes.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            Schedule = schedule,
        };
        DialogResult = true;
    }
}
