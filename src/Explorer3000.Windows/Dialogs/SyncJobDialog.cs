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
/// Kreator i edycja zadania synchronizacji: nazwa, rodzaj (z opisem), pary folderów, wykluczenia i terminy
/// automatycznego uruchamiania (dowolnie wiele). Zadanie zmienia się dopiero po „Zapisz” (praca na kopii).
/// </summary>
public sealed class SyncJobDialog : DialogBase
{
    public SyncJob Result { get; private set; }

    readonly TextBox _name = new();
    readonly RadioButton[] _modes;
    readonly TextBlock _modeHelp;
    readonly StackPanel _pairs = new();
    readonly List<(TextBox Left, TextBox Right)> _pairBoxes = new();
    readonly CheckBox _hourShift = new();
    readonly TextBox _excludes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinLines = 4, MaxLines = 8, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };
    readonly StackPanel _schedules = new();
    readonly List<ScheduleRow> _scheduleRows = new();
    readonly TextBlock _noSchedule;
    readonly TextBlock _scheduleWarn;
    readonly TextBlock _error;
    readonly IReadOnlyList<string> _targets;
    readonly IReadOnlyList<SyncJob> _otherJobs;
    readonly TextBlock _overlapWarn;
    static readonly Brush WarnBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x82, 0x2B));

    sealed record ScheduleRow(Grid Row, ComboBox Kind, ComboBox Day, TextBlock At, TextBox Time, ComboBox Interval);

    /// <param name="allJobs">Wszystkie zadania (ostrzeżenie, gdy inne zapisuje do tego samego folderu).</param>
    public SyncJobDialog(SyncJob? job, bool isNew, IReadOnlyList<string> targets, IReadOnlyList<SyncJob>? allJobs = null) : base(isNew ? L.T("Nowe zadanie synchronizacji") : L.T("Zadanie synchronizacji"), 760)
    {
        _otherJobs = allJobs ?? Array.Empty<SyncJob>();
        _overlapWarn = Label("", size: 13);
        _overlapWarn.Foreground = WarnBrush;
        _overlapWarn.Margin = new Thickness(0, 4, 0, 0);
        _overlapWarn.Visibility = Visibility.Collapsed;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        _targets = targets;
        var src = job ?? new SyncJob { Excludes = SyncJob.DefaultExcludes() };
        Result = src;

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };

        // --- nazwa
        body.Children.Add(Header(L.T("Nazwa")));
        _name.Text = src.Name;
        body.Children.Add(_name);

        // --- rodzaj
        body.Children.Add(Header(L.T("Rodzaj synchronizacji")));
        var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
        _modes = SyncRunner.Modes.Select(m =>
        {
            var rb = new RadioButton
            {
                Content = SyncRunner.ModeTitle(m),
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
        body.Children.Add(Header(L.T("Foldery (lewy → prawy)")));
        body.Children.Add(_pairs);
        foreach (var p in src.Pairs) AddPair(p.Left, p.Right);
        if (_pairBoxes.Count == 0) AddPair("", "");
        var addPair = new Button { Content = L.T("+ Dodaj parę folderów"), Margin = new Thickness(0, 4, 0, 0) };
        addPair.Click += (_, _) => AddPair("", "");
        body.Children.Add(addPair);
        body.Children.Add(_overlapWarn);

        // --- wykluczenia
        body.Children.Add(Header(L.T("Wykluczenia (jedno w wierszu, składnia FreeFileSync)")));
        var exHelp = Label(L.T(@"\Folder\ - folder w korzeniu pary,  *\thumbs.db - plik w każdym miejscu,  *.tmp - po rozszerzeniu"), secondary: true, size: 12);
        exHelp.Margin = new Thickness(0, 0, 0, 4);
        body.Children.Add(exHelp);
        _excludes.Text = string.Join(Environment.NewLine, src.Excludes);
        body.Children.Add(_excludes);

        // --- porównanie czasu
        _hourShift.IsChecked = src.IgnoreHourShift;
        _hourShift.Content = L.T("Różnica dokładnie o godzinę to ten sam plik");
        _hourShift.ToolTip = L.T("Pendrive FAT/exFAT używany na komputerach w różnych strefach albo po zmianie czasu: bez tego wszystkie pliki wyglądają na zmienione. Dla dysków FAT/exFAT działa zawsze.");
        _hourShift.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(_hourShift);

        // --- harmonogram
        body.Children.Add(Header(L.T("Harmonogram (Harmonogram zadań Windows)")));
        _noSchedule = Label(L.T("Tylko ręcznie (▶ w panelu)."), secondary: true, size: 13);
        body.Children.Add(_noSchedule);
        body.Children.Add(_schedules);
        foreach (var s in src.Schedules) AddSchedule(s);
        var addSchedule = new Button { Content = L.T("+ Dodaj termin"), Margin = new Thickness(0, 6, 0, 0), ToolTip = L.T("Np. codziennie o 12:00 i dodatkowo co 15 minut") };
        addSchedule.Click += (_, _) =>
        {
            AddSchedule(new SyncSchedule());
            UpdateHelp();
        };
        body.Children.Add(addSchedule);
        _scheduleWarn = Label("", size: 13);
        _scheduleWarn.Margin = new Thickness(0, 6, 0, 0);
        _scheduleWarn.Foreground = WarnBrush;
        body.Children.Add(_scheduleWarn);

        // --- historia tego zadania (z tych samych wpisów co okno „Historia synchronizacji”)
        if (!isNew) AddHistory(body, src);

        // --- przyciski
        _error = Label("", size: 13);
        _error.Foreground = Brushes.IndianRed;
        _error.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var save = new Button { Content = isNew ? L.T("Utwórz") : L.T("Zapisz"), MinWidth = 100, IsDefault = true };
        save.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        save.Foreground = Brushes.White;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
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
        if (_modes == null || _modeHelp == null || _scheduleWarn == null) return;
        _modeHelp.Text = SyncRunner.ModeDescription(Mode) + L.T(" Usunięte i nadpisane pliki trafiają do Kosza.");
        foreach (var r in _scheduleRows)
        {
            var kind = KindOf(r);
            r.Day.Visibility = kind == SyncScheduleKind.Weekly ? Visibility.Visible : Visibility.Collapsed;
            r.At.Visibility = r.Time.Visibility = kind is SyncScheduleKind.Daily or SyncScheduleKind.Weekly ? Visibility.Visible : Visibility.Collapsed;
            r.Interval.Visibility = kind == SyncScheduleKind.Interval ? Visibility.Visible : Visibility.Collapsed;
        }
        bool on = _scheduleRows.Count > 0;
        _noSchedule.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _scheduleWarn.Text = on && Mode is SyncMode.Mirror or SyncMode.TwoWay
            ? L.T("Uwaga: z harmonogramu synchronizacja biegnie bez podglądu i bez pytania, a usuwa pliki (do Kosza). Zabezpieczenia: para jest pomijana, gdy folder źródłowy nie istnieje albo gdy jedna strona jest nagle pusta.")
            : "";
        _scheduleWarn.Visibility = _scheduleWarn.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateOverlap();
    }

    /// <summary>Ostrzeżenie, gdy inne zadanie zapisuje do tego samego folderu (albo jeden leży w drugim).</summary>
    void UpdateOverlap()
    {
        if (_overlapWarn == null || _modes == null) return;
        var pairs = _pairBoxes.Select(p => new SyncPair { Left = p.Left.Text.Trim().Trim('"'), Right = p.Right.Text.Trim().Trim('"') });
        var text = SyncOverlap.Warning(SyncOverlap.Find(Result.Id, Mode, pairs, _otherJobs));
        _overlapWarn.Text = text ?? "";
        _overlapWarn.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Ostatnie uruchomienie ręczne i z harmonogramu (status, podsumowanie, raport), kilka najnowszych
    /// i odnośnik do okna historii z filtrem na to zadanie.
    /// </summary>
    void AddHistory(StackPanel body, SyncJob job)
    {
        body.Children.Add(Header(L.T("Historia tego zadania")));
        var (manual, scheduled, recent) = SyncHistoryFilter.ForJob(SyncHistory.Load(), job.Id, 5);

        TextBlock Line(string label, SyncHistoryEntry? e)
        {
            var t = Label("", size: 13);
            t.Margin = new Thickness(0, 0, 0, 4);
            t.Inlines.Add(new System.Windows.Documents.Run(label) { FontWeight = FontWeights.SemiBold });
            if (e == null)
            {
                t.Inlines.Add(new System.Windows.Documents.Run(L.T("jeszcze nie było")));
                return t;
            }
            t.Inlines.Add(new System.Windows.Documents.Run(e.StartedText + " · "));
            t.Inlines.Add(new System.Windows.Documents.Run(e.StatusText) { Foreground = e.Status == "OK" ? new SolidColorBrush(Color.FromRgb(0x3C, 0xA5, 0x5C)) : WarnBrush });
            t.Inlines.Add(new System.Windows.Documents.Run(" · " + L.T($"pliki: {e.FilesText}") + (e.SizeText.Length > 0 ? ", " + e.SizeText : "") + " · " + e.DurationText + "   "));
            AddLinks(t, e);
            return t;
        }
        body.Children.Add(Line(L.T("Ostatnio ręcznie: "), manual));
        body.Children.Add(Line(L.T("Ostatnio z harmonogramu: "), scheduled));

        if (recent.Count > 0)
        {
            var sub = Label(L.T("Ostatnie uruchomienia"), secondary: true, size: 12);
            sub.Margin = new Thickness(0, 6, 0, 2);
            body.Children.Add(sub);
            foreach (var e in recent)
            {
                var t = Label("", size: 12);
                t.Inlines.Add(new System.Windows.Documents.Run(e.StartedText + "  ·  " + e.StatusText + "  ·  " + L.T($"pliki: {e.FilesText}") + "   "));
                AddLinks(t, e);
                body.Children.Add(t);
            }
        }
        var all = Label("", size: 13);
        all.Margin = new Thickness(0, 6, 0, 0);
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(L.T("Cała historia tego zadania…")));
        link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "E3AccentBrush");
        link.Click += (_, _) => SyncHistoryDialog.ShowSingle(job.Id);
        all.Inlines.Add(link);
        body.Children.Add(all);
    }

    /// <summary>Odnośniki „Podsumowanie” i „Raport” wpisu (nieaktywne, gdy raport został już usunięty).</summary>
    static void AddLinks(TextBlock t, SyncHistoryEntry e)
    {
        System.Windows.Documents.Hyperlink Link(string text, Action click)
        {
            var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text)) { IsEnabled = e.HasReport };
            h.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "E3AccentBrush");
            h.Click += (_, _) => click();
            return h;
        }
        t.Inlines.Add(Link(L.T("Podsumowanie"), () => SyncHistoryDialog.ShowSummary(e)));
        t.Inlines.Add(new System.Windows.Documents.Run("  ·  "));
        t.Inlines.Add(Link(L.T("Raport"), () => SyncHistoryDialog.OpenReport(e)));
    }

    // Kolejność pozycji w liście rodzajów (nie wartości enuma).
    static readonly SyncScheduleKind[] Kinds = { SyncScheduleKind.Daily, SyncScheduleKind.Weekly, SyncScheduleKind.Interval, SyncScheduleKind.AtLogon };
    static SyncScheduleKind KindOf(ScheduleRow r) => Kinds[Math.Max(0, r.Kind.SelectedIndex)];

    void AddSchedule(SyncSchedule s)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        grid.Children.Add(panel);

        var kind = new ComboBox { MinWidth = 160 };
        foreach (var k in Kinds)
            kind.Items.Add(k switch { SyncScheduleKind.Daily => L.T("codziennie"), SyncScheduleKind.Weekly => L.T("co tydzień"), SyncScheduleKind.Interval => L.T("co X godzin / minut"), _ => L.T("przy logowaniu") });
        kind.SelectedIndex = Array.IndexOf(Kinds, s.Kind);

        var day = new ComboBox { MinWidth = 130, Margin = new Thickness(10, 0, 0, 0) };
        foreach (var d in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday })
            day.Items.Add(new ComboBoxItem { Content = SyncSchedule.DayName(d), Tag = d });
        day.SelectedItem = day.Items.Cast<ComboBoxItem>().First(i => (DayOfWeek)i.Tag == s.Day);

        var at = Label(L.T("o"), size: 14); // „o 21:00”
        at.VerticalAlignment = VerticalAlignment.Center;
        at.Margin = new Thickness(10, 0, 6, 0);
        var (h, m) = s.ParsedTime();
        var time = new TextBox { Width = 70, Text = $"{h:00}:{m:00}" };

        var interval = new ComboBox { MinWidth = 140, Margin = new Thickness(10, 0, 0, 0) };
        foreach (var c in SyncSchedule.IntervalChoices)
            interval.Items.Add(new ComboBoxItem { Content = SyncSchedule.IntervalLabel(c), Tag = c });
        int valid = s.ValidInterval();
        interval.SelectedItem = interval.Items.Cast<ComboBoxItem>().First(i => (int)i.Tag == valid);

        var remove = new Button { Content = "✕", Margin = new Thickness(10, 0, 0, 0), ToolTip = L.T("Usuń termin") };

        panel.Children.Add(kind);
        panel.Children.Add(day);
        panel.Children.Add(at);
        panel.Children.Add(time);
        panel.Children.Add(interval);
        panel.Children.Add(remove);

        var row = new ScheduleRow(grid, kind, day, at, time, interval);
        kind.SelectionChanged += (_, _) => UpdateHelp();
        remove.Click += (_, _) =>
        {
            _scheduleRows.Remove(row);
            _schedules.Children.Remove(grid);
            UpdateHelp();
        };
        _schedules.Children.Add(grid);
        _scheduleRows.Add(row);
    }

    void AddPair(string left, string right)
    {
        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outer.Children.Add(grid);

        var l = new TextBox { Text = left, ToolTip = L.T("Lewy folder") };
        var r = new TextBox { Text = right, ToolTip = L.T("Prawy folder") };
        l.TextChanged += (_, _) => UpdateOverlap();
        r.TextChanged += (_, _) => UpdateOverlap();
        void Picked(TextBox target, string folder)
        {
            target.Text = folder;
            if (_name.Text.Trim().Length == 0 && target == l) _name.Text = SyncRunner.FolderName(folder);
        }
        // Własne okno wyboru: dyski, przypięte i serwery z Hostów w jednym miejscu.
        Button Browse(TextBox target)
        {
            var b = new Button { Content = "…", Margin = new Thickness(4, 0, 0, 0), ToolTip = L.T("Wybierz folder na dysku albo na serwerze") };
            b.Click += (_, _) =>
            {
                if (FolderPickerDialog.Pick(this, L.T("Wybierz folder"), target.Text, allowRemote: true) is { } folder)
                    Picked(target, folder);
            };
            return b;
        }
        // Między folderami: zamiana stron (kierunek kopii czyta się z kolejności: lewy → prawy).
        var arrow = new Button { Content = "⇄", Margin = new Thickness(8, 0, 8, 0), MinWidth = 36, FontSize = 15, ToolTip = L.T("Zamień lewy i prawy folder miejscami") };
        arrow.Click += (_, _) => (l.Text, r.Text) = (r.Text, l.Text);
        var remove = new Button { Content = "✕", Margin = new Thickness(6, 0, 0, 0), ToolTip = L.T("Usuń parę") };
        var entry = (l, r);
        remove.Click += (_, _) =>
        {
            if (_pairBoxes.Count <= 1)
            {
                l.Text = r.Text = "";
                return;
            }
            _pairBoxes.Remove(entry);
            _pairs.Children.Remove(outer);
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

        // Szybki wybór prawej strony: domyślne katalogi kopii z ustawień synchronizacji (⚙ w panelu).
        if (_targets.Count > 0)
        {
            var quick = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
            var lbl = Label(L.T("Kopia do:"), secondary: true, size: 12);
            lbl.VerticalAlignment = VerticalAlignment.Center;
            quick.Children.Add(lbl);
            foreach (var t in _targets)
            {
                var b = new Button { Content = t, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 2, 8, 3), FontSize = 12, ToolTip = L.T($"Prawy folder = {t}\\<nazwa lewego folderu>") };
                b.Click += (_, _) =>
                {
                    var leftPath = l.Text.Trim().Trim('"');
                    if (leftPath.Length == 0)
                    {
                        _error.Text = L.T("Najpierw wybierz lewy folder.");
                        return;
                    }
                    r.Text = SyncRunner.TargetFor(leftPath, t);
                    _error.Text = "";
                };
                quick.Children.Add(b);
            }
            outer.Children.Add(quick);
        }

        _pairs.Children.Add(outer);
        _pairBoxes.Add(entry);
    }

    void Save()
    {
        var pairs = _pairBoxes
            .Select(p => new SyncPair { Left = p.Left.Text.Trim().Trim('"'), Right = p.Right.Text.Trim().Trim('"') })
            .Where(p => p.Left.Length > 0 || p.Right.Length > 0)
            .ToList();
        string? error = SyncRunner.PairsError(pairs,
            L.T("Podaj pełne ścieżki (np. C:\\Users\\...\\Dokumenty) albo adresy folderów na serwerze (np. sftp://ja@serwer:22/kopie)."));

        var schedules = new List<SyncSchedule>();
        foreach (var r in _scheduleRows)
        {
            if (error != null) break;
            var s = new SyncSchedule
            {
                Kind = KindOf(r),
                Day = (DayOfWeek)((ComboBoxItem)r.Day.SelectedItem).Tag,
                IntervalMinutes = (int)((ComboBoxItem)r.Interval.SelectedItem).Tag,
            };
            if (s.Kind is SyncScheduleKind.Daily or SyncScheduleKind.Weekly)
            {
                var t = System.Text.RegularExpressions.Regex.Match(r.Time.Text.Trim(), @"^(\d{1,2})[:.](\d{2})$");
                if (!t.Success || int.Parse(t.Groups[1].Value) > 23 || int.Parse(t.Groups[2].Value) > 59)
                {
                    error = L.T("Godzina w formacie GG:MM, np. 21:00.");
                    r.Time.Focus();
                    break;
                }
                s.Time = $"{int.Parse(t.Groups[1].Value):00}:{t.Groups[2].Value}";
            }
            // Ten sam termin dwa razy nic nie daje - pomijamy duplikat.
            if (!schedules.Any(x => x.Describe() == s.Describe())) schedules.Add(s);
        }
        if (error != null)
        {
            _error.Text = error;
            return;
        }

        var name = _name.Text.Trim();
        if (name.Length == 0) name = SyncRunner.FolderName(pairs[0].Left);
        Result = new SyncJob
        {
            Id = Result.Id,
            Group = Result.Group,
            Name = name,
            Mode = Mode,
            Pairs = pairs,
            Excludes = _excludes.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            Schedules = schedules,
            IgnoreHourShift = _hourShift.IsChecked == true,
        };
        DialogResult = true;
    }
}
