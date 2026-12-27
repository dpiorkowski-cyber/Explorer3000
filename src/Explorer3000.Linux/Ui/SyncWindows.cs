using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Kreator i edycja zadania synchronizacji (jak na Windows): nazwa, rodzaj, pary folderów, wykluczenia i dowolnie
/// wiele terminów automatycznego uruchamiania. Zmienia zadanie dopiero po „Zapisz”.
/// </summary>
public sealed partial class SyncJobWindow : DialogWindow
{
    public SyncJob Result { get; private set; }

    readonly TextBox _name = new();
    readonly RadioButton[] _modes;
    readonly TextBlock _modeHelp = Look.Text("", 13, muted: true);
    readonly StackPanel _pairs = new() { Spacing = 8 };
    readonly List<(TextBox Left, TextBox Right)> _pairBoxes = new();
    readonly TextBox _excludes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 90, MaxHeight = 160, FontFamily = new FontFamily("monospace") };
    readonly CheckBox _hourShift = new();
    readonly TextBox _includes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 56, MaxHeight = 130, FontFamily = new FontFamily("monospace") };
    readonly RadioButton _toTrash = new() { GroupName = "deleted" };
    readonly RadioButton _toVersions = new() { GroupName = "deleted" };
    readonly StackPanel _versionsPanel = new() { Spacing = 6, Margin = new Thickness(24, 4, 0, 0) };
    readonly TextBox _versionsFolder = new();
    readonly TextBox _keepDays = new() { Width = 70 };
    readonly ComboBox _retention = new() { MinWidth = 330 };
    readonly TextBox _versionsMaxGb = new() { Width = 70 };
    readonly TextBox _maxDelete = new() { Width = 60 };
    readonly TextBox _staleDays = new() { Width = 60 };
    readonly CheckBox _markTargets = new();
    readonly ComboBox _verify = new() { MinWidth = 160 };
    readonly Expander _filtersExp = new();
    readonly Expander _optionsExp = new();
    readonly TextBlock _filtersSummary = Look.Text("", 13, muted: true);
    readonly TextBlock _optionsSummary = Look.Text("", 13, muted: true);
    readonly StackPanel _schedules = new() { Spacing = 6 };
    readonly List<ScheduleRow> _scheduleRows = new();
    readonly TextBlock _noSchedule = Look.Text(L.T("Tylko ręcznie (▶ w panelu)."), 13, muted: true);
    readonly TextBlock _scheduleWarn = Look.Text("", 13);
    readonly TextBlock _error = Look.Text("", 13);
    readonly IReadOnlyList<string> _targets;
    readonly IReadOnlyList<SyncJob> _otherJobs;
    readonly TextBlock _overlapWarn = Look.Text("", 13);

    sealed record ScheduleRow(Control Row, ComboBox Kind, ComboBox Day, TextBlock At, TextBox Time, ComboBox Interval);

    static readonly DayOfWeek[] Days = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
    // Kolejność pozycji w liście rodzajów (nie wartości enuma).
    static readonly SyncScheduleKind[] Kinds = { SyncScheduleKind.Daily, SyncScheduleKind.Weekly, SyncScheduleKind.Interval, SyncScheduleKind.AtLogon };

    /// <param name="allJobs">Wszystkie zadania (ostrzeżenie, gdy inne zapisuje do tego samego folderu).</param>
    public SyncJobWindow(SyncJob? job, bool isNew, IReadOnlyList<string> targets, IReadOnlyList<SyncJob>? allJobs = null) : base(isNew ? L.T("Nowe zadanie synchronizacji") : L.T("Zadanie synchronizacji"), 800)
    {
        _otherJobs = allJobs ?? Array.Empty<SyncJob>();
        _overlapWarn.Foreground = Look.Alert;
        _overlapWarn.TextWrapping = TextWrapping.Wrap;
        _overlapWarn.IsVisible = false;
        var src = job ?? new SyncJob { Excludes = SyncJob.DefaultExcludes() };
        Result = src;
        _targets = targets;
        MaxHeight = 900;
        Body.MinHeight = 700; // tyle samo dla każdego rodzaju zadania

        Body.Children.Add(Header(L.T("Nazwa")));
        _name.Text = src.Name;
        Body.Children.Add(_name);
        AddKindSelector(src);
        int folderFrom = Body.Children.Count;

        Body.Children.Add(Header(L.T("Rodzaj synchronizacji")));
        var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        _modes = SyncRunner.Modes.Select(m =>
        {
            var rb = new RadioButton
            {
                Content = SyncRunner.ModeTitle(m),
                Tag = m,
                GroupName = "mode",
                IsChecked = src.Mode == m,
            };
            rb.IsCheckedChanged += (_, _) => UpdateHelp();
            modeRow.Children.Add(rb);
            return rb;
        }).ToArray();
        Body.Children.Add(modeRow);
        Body.Children.Add(_modeHelp);

        Body.Children.Add(Header(L.T("Foldery (lewy → prawy)")));
        Body.Children.Add(_pairs);
        foreach (var p in src.Pairs) AddPair(p.Left, p.Right);
        if (_pairBoxes.Count == 0) AddPair("", "");
        Body.Children.Add(Look.Button(L.T("+ Dodaj parę folderów"), () => AddPair("", "")));
        Body.Children.Add(_overlapWarn);

        // Filtry i opcje usuwania: zwijane sekcje (okno nie puchnie), podsumowanie w nagłówku.
        var filters = new StackPanel { Spacing = 6 };
        var options = new StackPanel { Spacing = 6 };
        filters.Children.Add(Header(L.T("Wykluczenia (jedno w wierszu, składnia FreeFileSync)")));
        filters.Children.Add(Look.Text(L.T(@"/Folder/ - folder w korzeniu pary,  */.cache/ - folder w każdym miejscu,  *.tmp - po rozszerzeniu"), 12, muted: true));
        _excludes.Text = string.Join("\n", src.Excludes);
        filters.Children.Add(_excludes);

        filters.Children.Add(Header(L.T("Uwzględnij tylko (puste = wszystko)")));
        filters.Children.Add(Look.Text(L.T(@"*.jpg - tylko zdjęcia JPG,  /Dokumenty/ - tylko ten folder z zawartością. Wykluczenia działają dalej; reszta plików nie jest ani kopiowana, ani usuwana."), 12, muted: true));
        _includes.Text = string.Join("\n", src.Includes);
        filters.Children.Add(_includes);

        options.Children.Add(Header(L.T("Usunięte i zastąpione pliki")));
        _toTrash.Content = L.T("Do kosza");
        _toVersions.Content = L.T("Do folderu wersji (z datą w nazwie)");
        ToolTip.SetTip(_toVersions, L.T("Jak „Wersjonowanie” w FreeFileSync: każda wersja pliku zostaje obok poprzednich, np. plan.xlsx 2026-12-17 153012.xlsx"));
        _toTrash.IsChecked = !src.Versioning;
        _toVersions.IsChecked = src.Versioning;
        _toTrash.IsCheckedChanged += (_, _) => UpdateHelp();
        _toVersions.IsCheckedChanged += (_, _) => UpdateHelp();
        options.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { _toTrash, _toVersions } });
        _versionsFolder.Text = src.VersioningFolder ?? "";
        _versionsFolder.PlaceholderText = L.T($"puste = {SyncVersions.Name} w synchronizowanym folderze");
        var vBrowse = Look.Button("…", async () =>
        {
            if (await FolderPickerWindow.PickAsync(this, L.T("Folder wersji"), _versionsFolder.Text) is { } p) _versionsFolder.Text = p;
        }, L.T("Wybierz folder"));
        vBrowse.Margin = new Thickness(6, 0, 0, 0);
        var vLabel = Look.Text(L.T("Folder wersji:"), 13);
        vLabel.VerticalAlignment = VerticalAlignment.Center;
        vLabel.Margin = new Thickness(0, 0, 8, 0);
        var vRow = new DockPanel();
        DockPanel.SetDock(vLabel, Dock.Left);
        DockPanel.SetDock(vBrowse, Dock.Right);
        vRow.Children.Add(vLabel);
        vRow.Children.Add(vBrowse);
        vRow.Children.Add(_versionsFolder);
        _keepDays.Text = src.VersionKeepDays.ToString();
        // Retencja: „7 dziennych, 4 tygodniowe, 6 miesięcznych” (nowe zadania) albo liczba dni (zadania sprzed 1.5).
        _retention.ItemsSource = new[]
        {
            L.T($"{src.VersionKeepDaily} dziennych, {src.VersionKeepWeekly} tygodniowe, {src.VersionKeepMonthly} miesięcznych"),
            L.T("Przez liczbę dni"),
        };
        _retention.SelectedIndex = src.VersionGfs || (isNew && job == null) ? 0 : 1;
        var retLabel = Look.Text(L.T("Przechowuj wersje:"), 13);
        retLabel.VerticalAlignment = VerticalAlignment.Center;
        var keepUnit = Look.Text(L.T("dni (0 = bez limitu)"), 13, muted: true);
        keepUnit.VerticalAlignment = VerticalAlignment.Center;
        var daysRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _keepDays, keepUnit } };
        void RetentionChanged() => daysRow.IsVisible = _retention.SelectedIndex == 1;
        _retention.SelectionChanged += (_, _) => { RetentionChanged(); UpdateSummaries(); };
        RetentionChanged();
        _versionsMaxGb.Text = src.VersionMaxMB == 0 ? "0" : (src.VersionMaxMB / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        var vMaxLabel = Look.Text(L.T("Najwyżej"), 13);
        vMaxLabel.VerticalAlignment = VerticalAlignment.Center;
        var vMaxUnit = Look.Text(L.T("GB na wersje (0 = bez limitu; nadmiar - najstarsze usuwane)"), 13, muted: true);
        vMaxUnit.VerticalAlignment = VerticalAlignment.Center;
        _versionsPanel.Children.Add(vRow);
        _versionsPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { retLabel, _retention, daysRow } });
        _versionsPanel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { vMaxLabel, _versionsMaxGb, vMaxUnit } });
        var vHelp = Look.Text(L.T($"Puste pole = folder {SyncVersions.Name} w synchronizowanym folderze (synchronizacja go pomija). We wskazanym folderze, i w domyślnym wspólnym dla kilku zadań, każde zadanie ma własny podfolder. Na serwerze (SFTP / FTP) bez zmian: kosz synchronizacji w folderze pary."), 12, muted: true);
        vHelp.TextWrapping = TextWrapping.Wrap;
        _versionsPanel.Children.Add(vHelp);
        options.Children.Add(_versionsPanel);
        if (!isNew)
        {
            var versionsBtn = Look.Button(L.T("Wersje…"), () => SyncVersionsWindow.ShowFor(src), L.T("Przeglądanie i przywracanie wersji plików tego zadania (zapisane ustawienia)"));
            versionsBtn.HorizontalAlignment = HorizontalAlignment.Left;
            options.Children.Add(versionsBtn);
        }

        // Zabezpieczenia (4.2, 4.4): limit usuwania i znacznik folderu celu.
        options.Children.Add(Header(L.T("Zabezpieczenia")));
        _maxDelete.Text = src.MaxDeletePercent.ToString();
        var maxLabel = Look.Text(L.T("Wstrzymaj, gdy synchronizacja usunęłaby więcej niż"), 13);
        maxLabel.VerticalAlignment = VerticalAlignment.Center;
        var maxUnit = Look.Text(L.T("% plików w celu (0 = bez limitu)"), 13, muted: true);
        maxUnit.VerticalAlignment = VerticalAlignment.Center;
        options.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { maxLabel, _maxDelete, maxUnit } });
        var maxHelp = Look.Text(L.T($"Chroni przed skasowaniem kopii, gdy w źródle zniknie dużo plików (pomyłka, zaszyfrowanie). Z okna synchronizacji można świadomie pominąć („Usuń mimo to”), z harmonogramu para jest wstrzymywana. W obustronnej każda strona liczy się osobno. Cele z mniej niż {SyncJob.DeleteLimitMinFiles} plikami nie są sprawdzane."), 12, muted: true);
        maxHelp.TextWrapping = TextWrapping.Wrap;
        // 4.7: ostrzeżenie „kopia nieaktualna” (panel, powiadomienie).
        _staleDays.Text = src.StaleAfterDays.ToString();
        var staleLabel = Look.Text(L.T("Ostrzegaj, gdy nie ma udanej kopii od"), 13);
        staleLabel.VerticalAlignment = VerticalAlignment.Center;
        var staleUnit = Look.Text(L.T("dni (0 = według harmonogramu)"), 13, muted: true);
        staleUnit.VerticalAlignment = VerticalAlignment.Center;
        var staleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { staleLabel, _staleDays, staleUnit } };
        options.Children.Add(maxHelp);
        options.Children.Add(staleRow);
        _markTargets.IsChecked = src.MarkTargets == true;
        _markTargets.Content = L.F("Oznacz folder docelowy znacznikiem ({0})", SyncTargets.MarkerName); // stała w $"" dałaby gotowy napis bez klucza
        ToolTip.SetTip(_markTargets, L.T("Przed każdą synchronizacją program sprawdza, czy znacznik jest na miejscu. Niepodłączony albo niezamontowany dysk (pusty folder w jego miejscu) albo inny dysk wstrzymuje synchronizację zamiast kopiować wszystko na dysk systemowy."));
        options.Children.Add(_markTargets);
        int marked = src.Pairs.Count(p => p.LeftTarget?.Marker != null) + src.Pairs.Count(p => p.RightTarget?.Marker != null);
        var markHelp = Look.Text((marked > 0 ? L.T($"Oznaczone foldery: {marked}. ") : "")
            + L.T("Znacznik powstaje w istniejących folderach celu przy zapisie, w nowych - po pierwszej udanej synchronizacji. Odznaczenie zapomina znaczniki (pliki zostają w folderach)."), 12, muted: true);
        markHelp.TextWrapping = TextWrapping.Wrap;
        options.Children.Add(markHelp);

        _hourShift.IsChecked = src.IgnoreHourShift;
        _hourShift.Content = L.T("Różnica dokładnie o godzinę to ten sam plik");
        ToolTip.SetTip(_hourShift, L.T("Pendrive FAT/exFAT używany na komputerach w różnych strefach albo po zmianie czasu: bez tego wszystkie pliki wyglądają na zmienione. Dla dysków FAT/exFAT działa zawsze."));
        options.Children.Add(_hourShift);

        // Weryfikacja po kopiowaniu (4.8).
        var verifyLabel = Look.Text(L.T("Weryfikacja po kopiowaniu:"), 13);
        verifyLabel.VerticalAlignment = VerticalAlignment.Center;
        _verify.ItemsSource = SyncVerification.Choices.Select(SyncVerification.Label).ToList();
        _verify.SelectedIndex = Array.IndexOf(SyncVerification.Choices, src.Verify);
        options.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0), Children = { verifyLabel, _verify } });
        var verifyHelp = Look.Text(SyncVerification.Hint, 12, muted: true);
        verifyHelp.TextWrapping = TextWrapping.Wrap;
        options.Children.Add(verifyHelp);
        AddRcloneOptions(options, src);
        AddSnapshotOption(options, src);

        Body.Children.Add(Section(_filtersExp, L.T("Filtry"), _filtersSummary, filters));
        Body.Children.Add(Section(_optionsExp, L.T("Usuwanie i porównanie"), _optionsSummary, options));
        MarkFolderControls(folderFrom);
        AddHooksSection(src);
        _excludes.TextChanged += (_, _) => UpdateSummaries();
        _includes.TextChanged += (_, _) => UpdateSummaries();
        _keepDays.TextChanged += (_, _) => UpdateSummaries();
        _versionsMaxGb.TextChanged += (_, _) => UpdateSummaries();
        _maxDelete.TextChanged += (_, _) => UpdateSummaries();
        _hourShift.IsCheckedChanged += (_, _) => UpdateSummaries();

        // Nagłówek mówi, czego program faktycznie użyje na tym komputerze (cron tylko bez systemd użytkownika).
        Body.Children.Add(Header(SyncScheduler.SystemdAvailable() ? L.T("Harmonogram (timery systemd)") : L.T("Harmonogram (crontab)")));
        var how = Look.Text(SyncScheduler.SystemdAvailable()
            ? L.T("Termin przegapiony, bo komputer był wyłączony, wykona się raz po włączeniu. „Przy logowaniu”: autostart pulpitu. Po wylogowaniu - opcja w ⚙ Ustawieniach synchronizacji.")
            : L.T("Brak systemd użytkownika: terminy przez crontab (przegapione, gdy komputer był wyłączony, nie są nadrabiane). „Przy logowaniu”: autostart pulpitu."), 12, muted: true);
        how.TextWrapping = TextWrapping.Wrap;
        Body.Children.Add(how);
        Body.Children.Add(_noSchedule);
        Body.Children.Add(_schedules);
        foreach (var s in src.Schedules) AddSchedule(s);
        var addSchedule = Look.Button(L.T("+ Dodaj termin"), () =>
        {
            AddSchedule(new SyncSchedule());
            UpdateHelp();
        }, L.T("Np. codziennie o 12:00 i dodatkowo co 15 minut"));
        addSchedule.HorizontalAlignment = HorizontalAlignment.Left;
        Body.Children.Add(addSchedule);
        _scheduleWarn.Foreground = Look.Alert;
        Body.Children.Add(_scheduleWarn);
        AddMountOption(src);

        // Historia tego zadania (z tych samych wpisów co okno „Historia synchronizacji”).
        if (!isNew) AddHistory(src);

        _error.Foreground = Look.Error;
        Body.Children.Add(_error);

        AddButton(isNew ? L.T("Utwórz") : L.T("Zapisz"), Save, primary: true);
        AddButton(L.T("Anuluj"), () => Close(false));
        UpdateHelp();
        UpdateKind();
        Opened += (_, _) =>
        {
            if (isNew && !IsBackupKind && string.IsNullOrEmpty(_pairBoxes[0].Left.Text)) _pairBoxes[0].Left.Focus();
            else _name.Focus();
        };
    }

    SyncMode Mode => (SyncMode)_modes.First(r => r.IsChecked == true).Tag!;

    static TextBlock Header(string text)
    {
        var t = Look.Text(text, 14, bold: true);
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    /// <summary>Zwijana sekcja: tytuł jak nagłówki sekcji, obok szare podsumowanie zawartości.</summary>
    static Expander Section(Expander exp, string title, TextBlock summary, Control content)
    {
        summary.VerticalAlignment = VerticalAlignment.Center;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        head.Children.Add(Look.Text(title, 14, bold: true));
        head.Children.Add(summary);
        exp.Header = head;
        exp.Content = content;
        exp.HorizontalAlignment = HorizontalAlignment.Stretch;
        exp.Margin = new Thickness(0, 8, 0, 0);
        return exp;
    }

    static int Lines(TextBox box) => (box.Text ?? "").Split('\n').Count(x => x.Trim().Length > 0);

    void UpdateSummaries()
    {
        _filtersSummary.Text = SyncRunner.FiltersSummary(Lines(_excludes), Lines(_includes));
        _optionsSummary.Text = SyncRunner.OptionsSummary(_toVersions.IsChecked == true, _keepDays.Text ?? "", _hourShift.IsChecked == true, _maxDelete.Text ?? "",
            gfs: _retention.SelectedIndex == 0 ? (_retention.SelectedItem as string) : null);
    }

    static SyncScheduleKind KindOf(ScheduleRow r) => Kinds[Math.Max(0, r.Kind.SelectedIndex)];

    void UpdateHelp()
    {
        if (_modes == null) return;
        bool versions = _toVersions.IsChecked == true;
        _modeHelp.Text = SyncRunner.ModeDescription(Mode) + (versions ? L.T(" Usunięte i nadpisane pliki trafiają do folderu wersji.") : L.T(" Usunięte i nadpisane pliki trafiają do kosza."));
        _versionsPanel.IsVisible = versions;
        UpdateSummaries();
        foreach (var r in _scheduleRows)
        {
            var kind = KindOf(r);
            r.Day.IsVisible = kind == SyncScheduleKind.Weekly;
            r.At.IsVisible = r.Time.IsVisible = kind is SyncScheduleKind.Daily or SyncScheduleKind.Weekly;
            r.Interval.IsVisible = kind == SyncScheduleKind.Interval;
        }
        bool on = _scheduleRows.Count > 0;
        _noSchedule.IsVisible = !on;
        _scheduleWarn.Text = on && Mode is SyncMode.Mirror or SyncMode.TwoWay
            ? L.T("Uwaga: z harmonogramu synchronizacja biegnie bez podglądu i bez pytania, a usuwa pliki (do kosza). Zabezpieczenia: para jest wstrzymywana, gdy folder źródłowy nie istnieje, gdy jedna strona jest nagle pusta, gdy cel jest niedostępny (niezamontowany dysk, brak folderu celu) albo gdy usunięcie przekroczyłoby limit.")
            : "";
        _scheduleWarn.IsVisible = _scheduleWarn.Text.Length > 0;
        UpdateOverlap();
    }

    /// <summary>Ostrzeżenie, gdy inne zadanie zapisuje do tego samego folderu (albo jeden leży w drugim).</summary>
    void UpdateOverlap()
    {
        if (_modes == null) return;
        var pairs = _pairBoxes.Select(p => new SyncPair { Left = (p.Left.Text ?? "").Trim().Trim('"'), Right = (p.Right.Text ?? "").Trim().Trim('"') });
        var text = SyncOverlap.Warning(SyncOverlap.Find(Result.Id, Mode, pairs, _otherJobs));
        _overlapWarn.Text = text ?? "";
        _overlapWarn.IsVisible = text != null;
    }

    /// <summary>
    /// Ostatnie uruchomienie ręczne i z harmonogramu (status, podsumowanie, raport), kilka najnowszych
    /// i odnośnik do okna historii z filtrem na to zadanie.
    /// </summary>
    void AddHistory(SyncJob job)
    {
        Body.Children.Add(Header(L.T("Historia tego zadania")));
        var (manual, scheduled, recent) = SyncHistoryFilter.ForJob(SyncHistory.Load(), job.Id, 5);
        Control Line(string label, SyncHistoryEntry? e, bool bold)
        {
            var row = new WrapPanel();
            if (label.Length > 0) row.Children.Add(Look.Text(label, 13, bold: true));
            if (e == null)
            {
                row.Children.Add(Look.Text(L.T("jeszcze nie było"), 13));
                return row;
            }
            row.Children.Add(Look.Text(e.StartedText + " · ", bold ? 13 : 12));
            var status = Look.Text(e.StatusText, bold ? 13 : 12);
            status.Foreground = e.Status == "OK" ? Look.Ok : e.Status == SyncReport.Held ? Look.Held : Look.Alert;
            row.Children.Add(status);
            row.Children.Add(Look.Text(" · " + L.T($"pliki: {e.FilesText}") + (bold && e.SizeText.Length > 0 ? ", " + e.SizeText : "") + (bold ? " · " + e.DurationText : "") + "  ", bold ? 13 : 12));
            row.Children.Add(Link(L.T("Podsumowanie"), () => SyncHistoryWindow.ShowSummary(e), e.HasReport));
            row.Children.Add(Link(L.T("Raport"), () => SyncHistoryWindow.OpenReport(e), e.HasReport));
            return row;
        }
        Body.Children.Add(Line(L.T("Ostatnio ręcznie: "), manual, true));
        Body.Children.Add(Line(L.T("Ostatnio z harmonogramu: "), scheduled, true));
        if (recent.Count > 0)
        {
            Body.Children.Add(Look.Text(L.T("Ostatnie uruchomienia"), 12, muted: true));
            foreach (var e in recent) Body.Children.Add(Line("", e, false));
        }
        var all = Link(L.T("Cała historia tego zadania…"), () => SyncHistoryWindow.ShowSingle(job.Id), true);
        all.HorizontalAlignment = HorizontalAlignment.Left;
        Body.Children.Add(all);
    }

    /// <summary>Odnośnik jak w oknie historii (przycisk bez tła w kolorze akcentu).</summary>
    static Button Link(string text, Action click, bool enabled)
    {
        var b = new Button
        {
            Content = text, Padding = new Thickness(4, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Look.Accent, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand), IsEnabled = enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        b.Click += (_, _) => click();
        return b;
    }

    void AddSchedule(SyncSchedule s)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var kind = new ComboBox
        {
            MinWidth = 190,
            ItemsSource = Kinds.Select(k => k switch
            {
                SyncScheduleKind.Daily => L.T("codziennie"),
                SyncScheduleKind.Weekly => L.T("co tydzień"),
                SyncScheduleKind.Interval => L.T("co X godzin / minut"),
                _ => L.T("przy logowaniu"),
            }).ToList(),
            SelectedIndex = Array.IndexOf(Kinds, s.Kind),
        };
        var day = new ComboBox { MinWidth = 130, ItemsSource = Days.Select(SyncSchedule.DayName).ToList(), SelectedIndex = Array.IndexOf(Days, s.Day) };
        var at = Look.Text(L.T("o")); // „o 21:00”
        at.VerticalAlignment = VerticalAlignment.Center;
        var (h, m) = s.ParsedTime();
        var time = new TextBox { Width = 70, Text = $"{h:00}:{m:00}" };
        var interval = new ComboBox
        {
            MinWidth = 150,
            ItemsSource = SyncSchedule.IntervalChoices.Select(SyncSchedule.IntervalLabel).ToList(),
            SelectedIndex = Array.IndexOf(SyncSchedule.IntervalChoices, s.ValidInterval()),
        };
        ScheduleRow? row = null;
        var remove = Look.Button("✕", () =>
        {
            _scheduleRows.Remove(row!);
            _schedules.Children.Remove(panel);
            UpdateHelp();
        }, L.T("Usuń termin"));

        panel.Children.Add(kind);
        panel.Children.Add(day);
        panel.Children.Add(at);
        panel.Children.Add(time);
        panel.Children.Add(interval);
        panel.Children.Add(remove);
        row = new ScheduleRow(panel, kind, day, at, time, interval);
        kind.SelectionChanged += (_, _) => UpdateHelp();
        _schedules.Children.Add(panel);
        _scheduleRows.Add(row);
    }

    void AddPair(string left, string right)
    {
        var outer = new StackPanel { Spacing = 4 };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,*,Auto,Auto") };
        outer.Children.Add(grid);
        var l = new TextBox { Text = left, PlaceholderText = L.T("lewy folder") };
        var r = new TextBox { Text = right, PlaceholderText = L.T("prawy folder") };
        l.TextChanged += (_, _) => UpdateOverlap();
        r.TextChanged += (_, _) => UpdateOverlap();
        void Picked(TextBox target, string folder)
        {
            target.Text = folder;
            if (string.IsNullOrWhiteSpace(_name.Text) && target == l) _name.Text = SyncRunner.FolderName(folder);
        }
        // Własne okno wyboru: dyski, znane foldery, przypięte i serwery z Hostów.
        Button Browse(TextBox target) => Look.Button("…", async () =>
        {
            if (await FolderPickerWindow.PickAsync(this, L.T("Wybierz folder"), target.Text, allowRemote: true) is { } folder)
                Picked(target, folder);
        }, L.T("Wybierz folder na dysku albo na serwerze"));
        // Między folderami: zamiana stron (kierunek kopii czyta się z kolejności: lewy → prawy).
        var arrow = Look.Button("⇄", () => (l.Text, r.Text) = (r.Text, l.Text), L.T("Zamień lewy i prawy folder miejscami"));
        arrow.VerticalAlignment = VerticalAlignment.Center;
        var entry = (l, r);
        var remove = Look.Button("✕", () =>
        {
            if (_pairBoxes.Count <= 1)
            {
                l.Text = r.Text = "";
                return;
            }
            _pairBoxes.Remove(entry);
            _pairs.Children.Remove(outer);
        }, L.T("Usuń parę"));
        void Put(Control c, int col, double leftMargin = 0, double rightMargin = 0)
        {
            Grid.SetColumn(c, col);
            c.Margin = new Thickness(leftMargin, 0, rightMargin, 0);
            grid.Children.Add(c);
        }
        Control Pickers(TextBox target) => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Browse(target), RcloneButton(target) } };
        Put(l, 0);
        Put(Pickers(l), 1, 4);
        Put(arrow, 2, 10, 10);
        Put(r, 3);
        Put(Pickers(r), 4, 4);
        Put(remove, 5, 6);

        // Szybki wybór prawej strony: domyślne katalogi kopii z ustawień synchronizacji (⚙ w panelu).
        if (_targets.Count > 0)
        {
            var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
            var lbl = Look.Text(L.T("Kopia do:"), 12, muted: true);
            lbl.VerticalAlignment = VerticalAlignment.Center;
            quick.Children.Add(lbl);
            foreach (var t in _targets)
            {
                var b = Look.Button(t, () =>
                {
                    var leftPath = (l.Text ?? "").Trim().Trim('"', '\'');
                    if (leftPath.Length == 0)
                    {
                        _error.Text = L.T("Najpierw wybierz lewy folder.");
                        return;
                    }
                    if (leftPath.StartsWith('~')) leftPath = KnownPaths.Profile + leftPath[1..];
                    r.Text = SyncRunner.TargetFor(leftPath, t);
                    _error.Text = "";
                }, L.T($"Prawy folder = {t}/<nazwa lewego folderu>"));
                b.FontSize = 12;
                quick.Children.Add(b);
            }
            outer.Children.Add(quick);
        }
        _pairs.Children.Add(outer);
        _pairBoxes.Add(entry);
    }

    bool _saving;

    async void Save()
    {
        if (_saving) return;
        _saving = true;
        try { await SaveAsync(); }
        finally { _saving = false; }
    }

    async Task SaveAsync()
    {
        var pairs = _pairBoxes
            .Select(p => new SyncPair { Left = (p.Left.Text ?? "").Trim().Trim('"', '\''), Right = (p.Right.Text ?? "").Trim().Trim('"', '\'') })
            .Where(p => p.Left.Length > 0 || p.Right.Length > 0)
            .ToList();
        foreach (var p in pairs)
        {
            if (p.Left.StartsWith('~')) p.Left = KnownPaths.Profile + p.Left[1..];
            if (p.Right.StartsWith('~')) p.Right = KnownPaths.Profile + p.Right[1..];
        }
        if (IsBackupKind) pairs.Clear(); // kopia innego rodzaju: bez par folderów
        string? error = IsBackupKind ? null : SyncRunner.PairsError(pairs,
            L.T("Podaj pełne ścieżki (np. /home/ja/Dokumenty), adresy folderów na serwerze (np. sftp://ja@serwer:22/kopie) albo remote rclone (np. rclone:proton:Kopie)."));
        var (backup, backupError) = ReadBackup();
        error ??= backupError;

        var schedules = new List<SyncSchedule>();
        foreach (var r in _scheduleRows)
        {
            if (error != null) break;
            var s = new SyncSchedule
            {
                Kind = KindOf(r),
                Day = Days[Math.Max(0, r.Day.SelectedIndex)],
                IntervalMinutes = SyncSchedule.IntervalChoices[Math.Max(0, r.Interval.SelectedIndex)],
            };
            if (s.Kind is SyncScheduleKind.Daily or SyncScheduleKind.Weekly)
            {
                var t = Regex.Match((r.Time.Text ?? "").Trim(), @"^(\d{1,2})[:.](\d{2})$");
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
        int keepDays = 30;
        bool versioning = _toVersions.IsChecked == true;
        bool gfs = _retention.SelectedIndex == 0;
        if (error == null && versioning && !gfs && (!int.TryParse((_keepDays.Text ?? "").Trim(), out keepDays) || keepDays < 0))
        {
            error = L.T("Liczba dni przechowywania wersji: liczba całkowita, 0 = bez limitu.");
            _optionsExp.IsExpanded = true;
        }
        if (!versioning || gfs) keepDays = Result.VersionKeepDays;
        long? maxMb = SyncRunner.ParseVersionsGb(_versionsMaxGb.Text);
        if (error == null && versioning && maxMb == null)
        {
            error = L.T("Rozmiar wersji: liczba GB (np. 50 albo 2.5), 0 = bez limitu.");
            _optionsExp.IsExpanded = true;
        }
        int staleDays = 0;
        if (error == null && !(int.TryParse((_staleDays.Text ?? "").Trim(), out staleDays) && staleDays is >= 0 and <= 3650))
        {
            error = L.T("Ostrzeżenie o nieaktualnej kopii: liczba dni (0 = według harmonogramu).");
            _optionsExp.IsExpanded = true;
        }
        int? maxDelete = SyncRunner.ParseDeletePercent(_maxDelete.Text);
        if (error == null && maxDelete == null)
        {
            error = L.T("Limit usuwania: liczba od 0 do 100 (0 = bez limitu).");
            _optionsExp.IsExpanded = true;
        }
        var (tps, checkers, rcloneError) = ReadRcloneOptions();
        if (error == null && rcloneError != null)
        {
            error = rcloneError;
            _optionsExp.IsExpanded = true;
        }
        var (before, beforeError) = ReadHook(_before, L.T("Polecenie przed"));
        var (after, afterError) = ReadHook(_after, L.T("Polecenie po"));
        if (error == null && (beforeError ?? afterError) is { } hookError)
        {
            error = hookError;
            _hooksExp.IsExpanded = true;
        }
        if (error != null)
        {
            _error.Text = error;
            return;
        }

        var name = (_name.Text ?? "").Trim();
        if (name.Length == 0) name = backup?.App is { Project.Length: > 0 } app ? L.F("Aplikacja {0}", app.Project)
            : backup != null ? SyncBackups.KindName(SelectedKind) + (backup.Source.Length > 0 ? " " + SyncRunner.FolderName(backup.Source) : "") : SyncRunner.FolderName(pairs[0].Left);
        var folder = (_versionsFolder.Text ?? "").Trim().Trim('"', '\'');
        if (folder.StartsWith('~')) folder = KnownPaths.Profile + folder[1..];
        var job = new SyncJob
        {
            Id = Result.Id,
            CreatedUtc = Result.CreatedUtc ?? DateTime.UtcNow,
            Group = Result.Group,
            Name = name,
            Mode = Mode,
            Pairs = pairs,
            Excludes = (_excludes.Text ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            Includes = (_includes.Text ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            Versioning = versioning,
            VersioningFolder = folder.Length > 0 ? folder : null,
            VersionKeepDays = keepDays,
            VersionGfs = versioning ? gfs : Result.VersionGfs,
            VersionKeepDaily = Result.VersionKeepDaily,
            VersionKeepWeekly = Result.VersionKeepWeekly,
            VersionKeepMonthly = Result.VersionKeepMonthly,
            VersionMaxMB = versioning ? maxMb ?? 0 : Result.VersionMaxMB,
            Schedules = schedules,
            IgnoreHourShift = _hourShift.IsChecked == true,
            Verify = SyncVerification.Choices[Math.Max(0, _verify.SelectedIndex)],
            MaxDeletePercent = maxDelete ?? SyncJob.DefaultMaxDeletePercent,
            StaleAfterDays = staleDays,
            // Niezaznaczone pole przy zadaniu, o które jeszcze nie pytano, zostawia pytanie po pierwszej synchronizacji.
            MarkTargets = _markTargets.IsChecked == true ? true : Result.MarkTargets == null ? null : false,
            RunOnTargetMount = _onMount.IsChecked == true,
            Before = before,
            After = after,
            Sensitive = _sensitive.IsChecked == true,
            RcloneTpsLimit = tps,
            RcloneCheckers = checkers,
            Kind = SelectedKind,
            Backup = backup,
            SnapshotSource = !IsBackupKind && _snapshotSource.IsChecked == true,
        };
        SyncTargets.CarryOver(Result, job);
        job.KeepUnknown(Result);
        if ((SyncBackups.SettingsError(job) ?? BtrfsSourceSnapshot.Problem(job) ?? SaveBackupSecret(job)) is { } backupProblem)
        {
            if (job.SnapshotSource) _optionsExp.IsExpanded = true;
            _error.Text = backupProblem;
            return;
        }
        if (SensitiveError(job) is { } leak)
        {
            _optionsExp.IsExpanded = true;
            _error.Text = leak;
            return;
        }
        if (SyncVersions.Problem(job) is { } vErr)
        {
            _optionsExp.IsExpanded = true;
            _error.Text = vErr;
            return;
        }
        if (!await BackupFolder.OfferAsync(this, job))
        {
            _error.Text = L.T("Nie ma folderu na kopię. Wybierz inny albo pozwól go utworzyć.");
            return;
        }
        if (job.MarkTargets == false) SyncTargets.Forget(job);
        else if (job.MarkTargets == true && SyncTargets.Mark(job) is { Count: > 0 } markErrors)
            Dispatcher.UIThread.Post(() => App.Ops.Warn(L.T("Nie udało się zapisać znacznika celu (spróbuje ponownie przy synchronizacji):\n") + string.Join("\n", markErrors)));
        Result = job;
        Close(true);
    }
}

/// <summary>Ustawienia synchronizacji (⚙ w panelu): dwa domyślne katalogi kopii.</summary>
public sealed class SyncSettingsWindow : DialogWindow
{
    public List<string> Targets { get; private set; } = new();
    readonly TextBox[] _boxes = new TextBox[2];
    readonly TextBlock _error = Look.Text("", 13);

    public SyncSettingsWindow(IReadOnlyList<string> targets, bool? linger) : base(L.T("Ustawienia synchronizacji"), 640)
    {
        Body.Children.Add(Look.Text(L.T("Domyślne katalogi kopii"), 14, bold: true));
        var help = Look.Text(L.T("Prawy klik na folderze → „Dodaj do synchronizacji” proponuje kopię do pierwszego katalogu, np. /media/backup/Dokumenty. W kreatorze zadania oba są pod ręką jako przyciski „Kopia do:”."), 13, muted: true);
        help.TextWrapping = TextWrapping.Wrap;
        Body.Children.Add(help);
        for (int i = 0; i < 2; i++)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("80,*,Auto") };
            var lbl = Look.Text(i == 0 ? L.T("Pierwszy") : L.T("Drugi"), 13);
            lbl.VerticalAlignment = VerticalAlignment.Center;
            var box = new TextBox { Text = i < targets.Count ? targets[i] : "", PlaceholderText = L.T("folder") };
            var browse = Look.Button("…", async () =>
            {
                if (await FolderPickerWindow.PickAsync(this, L.T("Domyślny katalog kopii"), box.Text) is { } path) box.Text = path;
            }, L.T("Wybierz folder"));
            browse.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(box, 1);
            Grid.SetColumn(browse, 2);
            grid.Children.Add(lbl);
            grid.Children.Add(box);
            grid.Children.Add(browse);
            Body.Children.Add(grid);
            _boxes[i] = box;
        }
        // Harmonogram po wylogowaniu: timery systemd użytkownika działają tylko z jego menedżerem usług.
        _linger = linger;
        if (_linger is bool on)
        {
            var title = Look.Text(L.T("Harmonogram"), 14, bold: true);
            title.Margin = new Thickness(0, 12, 0, 0);
            Body.Children.Add(title);
            _lingerBox.IsChecked = on;
            _lingerBox.Content = L.T("Synchronizuj z harmonogramu także po wylogowaniu");
            Body.Children.Add(_lingerBox);
            var lingerHelp = Look.Text(L.T("Zaplanowane synchronizacje działają jako timery systemd użytkownika, czyli tylko wtedy, gdy jesteś zalogowany. Ta opcja (loginctl enable-linger) uruchamia je od startu komputera, także bez logowania. Ustawienie systemu, nie programu. Po wylogowaniu nie ma pulpitu: brak powiadomień, a pliki z dysków podłączanych przy logowaniu (np. pendrive, gvfs) mogą być niedostępne."), 12, muted: true);
            lingerHelp.TextWrapping = TextWrapping.Wrap;
            Body.Children.Add(lingerHelp);
        }

        _error.Foreground = Look.Error;
        Body.Children.Add(_error);
        AddButton(L.T("Zapisz"), Save, primary: true);
        AddButton(L.T("Anuluj"), () => Close(false));
    }

    readonly CheckBox _lingerBox = new();
    readonly bool? _linger;

    async void Save()
    {
        var list = _boxes.Select(b => (b.Text ?? "").Trim().Trim('"', '\'')).Where(t => t.Length > 0)
            .Select(t => t.StartsWith('~') ? KnownPaths.Profile + t[1..] : t).ToList();
        if (list.FirstOrDefault(t => !Path.IsPathFullyQualified(t)) is { } bad)
        {
            _error.Text = L.T("Podaj pełną ścieżkę: ") + bad;
            return;
        }
        if (_linger is bool before && _lingerBox.IsChecked == true != before)
        {
            // System może zapytać o hasło, więc nie w wątku okna: program stałby do odpowiedzi.
            bool after = !before;
            Body.IsEnabled = false;
            try
            {
                await Task.Run(() => SyncScheduler.SetLinger(after));
            }
            catch (Exception ex)
            {
                _error.Text = L.T("Nie udało się zmienić ustawienia „po wylogowaniu”: ") + ex.Message;
                return;
            }
            finally { Body.IsEnabled = true; }
        }
        Targets = list.Distinct().ToList();
        Close(true);
    }
}

/// <summary>Uruchomienie zadania z panelu: analiza → podgląd zmian → synchronizacja z postępem → podsumowanie.</summary>
public sealed class SyncRunWindow : DialogWindow
{
    readonly SyncJob _job;
    /// <summary>Bez podglądu (kolejka). Po świadomym pominięciu zabezpieczenia okno przechodzi w tryb z podglądem.</summary>
    bool _skipPreview;
    readonly TextBlock _title = Look.Text(L.T("Analiza folderów…"), 15, bold: true);
    readonly TextBlock _info;
    readonly ProgressBar _bar = new() { Height = 6, IsIndeterminate = true, Minimum = 0, Maximum = 1000 };
    readonly ListBox _list = new()
    {
        MaxHeight = 320, FontFamily = new FontFamily("monospace"), FontSize = 12, IsVisible = false,
        ItemTemplate = new FuncDataTemplate<string>((t, _) => new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap }),
    };
    readonly MissingProgramsPanel _missing = new(L.T("Zainstaluj i uruchom kopię"));
    readonly SyncProgressPanel _progress = new() { IsVisible = false };
    readonly SyncPreviewPanel _preview = new() { IsVisible = false };
    readonly Button _override;
    readonly Button _deleteAnyway;
    readonly Button _report;
    readonly Button _primary;
    readonly Button _cancel;
    readonly CancellationTokenSource _cts = new();
    IDisposable? _lock;
    SyncPlan? _plan;
    bool _running;
    /// <summary>Zabezpieczenia świadomie pominięte w tym oknie („Synchronizuj mimo to”).</summary>
    SyncOverride _overrides;
    /// <summary>D35: „przed” raz na okno (także po ponownej analizie), „po” raz - gdy „przed” się udało albo go nie ma.</summary>
    readonly List<SyncLogItem> _hookLog = new();
    readonly RunHooksState _hooks = new();
    /// <summary>„Usuń mimo to” po wstrzymaniu w kolejce: nowa analiza od razu z usunięciami.</summary>
    bool _releaseDeletes;
    /// <summary>Zgłoszenie do <see cref="Ops.Busy"/>: zamknięcie programu pyta, zamiast uciąć przebieg.</summary>
    IDisposable? _busy;
    /// <summary>E5: migawka źródła na czas tego okna (usuwana po wykonaniu, przy ponownej analizie i przy zamknięciu).</summary>
    BtrfsSourceSnapshot? _snap;

    void ReleaseSnapshot()
    {
        if (_snap is not { } s) return;
        _snap = null;
        _ = Task.Run(s.Release);
    }

    public SyncResult? Result { get; private set; }

    /// <summary>Zadanie się zmieniło (oznaczone cele) - właściciel zapisuje konfigurację.</summary>
    public event Action? JobChanged;
    /// <summary>Wpis w historii z plikiem pełnego raportu.</summary>
    SyncHistoryEntry? _entry;

    /// <summary>
    /// Zadanie skończyło pracę (wykonane, nic do zrobienia, wstrzymane zabezpieczeniem, błąd albo zamknięte okno).
    /// Kolejka „uruchom wszystkie” startuje wtedy następne zadanie.
    /// </summary>
    /// <remarks>Argument: true = bez błędów (okno w kolejce zamknie się samo za chwilę).</remarks>
    public event Action<bool>? Finished;
    bool _finished;

    /// <summary>Przebieg skończony, na ekranie wynik: ▶ może zacząć od nowa w świeżym oknie.</summary>
    public bool IsDone => _finished && !_running;

    /// <summary>W kolejce: okno zakończone bez błędów (albo bez zmian) zamyka się samo po chwili.</summary>
    public bool AutoCloseOnSuccess { get; init; }

    void Finish(bool success)
    {
        if (_finished) return;
        _finished = true;
        Finished?.Invoke(success && AutoCloseOnSuccess);
        if (success && AutoCloseOnSuccess && IsVisible)
            DispatcherTimer.RunOnce(() =>
            {
                if (!_running) Close();
            }, TimeSpan.FromSeconds(2));
    }

    public SyncRunWindow(SyncJob job, bool skipPreview) : base(L.T($"Synchronizacja: {job.Name}"), 1000)
    {
        _job = job;
        _skipPreview = skipPreview;
        // Okno nie blokuje programu (otwierane przez Show), więc ma własny przycisk na pasku zadań.
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Body.MinHeight = job.IsFolders ? 540 : 330; // podgląd zmian, potem postęp i wynik
        _info = Look.Text(job.IsFolders ? SyncRunner.PairsText(job)
            : $"{SyncBackups.KindName(job.Kind)}: {SyncBackups.Describe(job)}", 13, muted: true);
        if (!job.IsFolders) _title.Text = L.T("Kopia…");
        Body.Children.Add(_title);
        Body.Children.Add(_info);
        Body.Children.Add(_bar);
        Body.Children.Add(_progress);
        Body.Children.Add(_preview);
        Body.Children.Add(_list);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled); // długi komunikat się zawija
        Body.Children.Add(_missing);
        _missing.Installed += () => _ = ReanalyzeAsync();
        _override = AddButton(L.T("Synchronizuj mimo to"), Override);
        ToolTip.SetTip(_override, L.T("Pusta strona albo inny folder celu jest zamierzony - przeanalizuj jeszcze raz bez tego zabezpieczenia"));
        _override.IsVisible = false;
        _deleteAnyway = AddButton(L.T("Usuń mimo to"), DeleteAnyway);
        ToolTip.SetTip(_deleteAnyway, L.T("Usunięcia są zamierzone - pokaż listę zmian razem z nimi"));
        _deleteAnyway.IsVisible = false;
        _report = AddButton(L.T("Pokaż raport"), () =>
        {
            if (Result != null)
                new ReportWindow(L.T($"Raport: {_job.Name}"), SyncReport.Markdown(_job, Result, scheduled: false), _entry?.ReportPath).Show();
        });
        ToolTip.SetTip(_report, L.T("Podsumowanie i dziennik: co po kolei zrobiono"));
        _report.IsVisible = false;
        _primary = AddButton(L.T("Synchronizuj"), Primary, primary: true);
        _primary.IsVisible = false;
        _cancel = AddButton(L.T("Przerwij"), () =>
        {
            if (_running) _cts.Cancel();
            else Close();
        });
        Opened += async (_, _) =>
        {
            // Pytanie o folder przed poleceniem „przed” (np. zatrzymana usługa nie czeka na odpowiedź); kolejka nie pyta.
            if (!AutoCloseOnSuccess) await BackupFolder.OfferAsync(this, _job);
            await AnalyzeAsync();
        };
        Closing += (_, e) =>
        {
            if (_running)
            {
                e.Cancel = true;
                _cts.Cancel();
            }
        };
        Closed += (_, _) =>
        {
            _progress.Stop();
            ReleaseSnapshot();
            RunAfterDetached("cancelled"); // zamknięte bez wykonania (podgląd anulowany, błąd analizy)
            ReleaseLock();
            UpdateBusy();
            Finish(success: false);
        };
    }

    void SetRunning(bool running)
    {
        _running = running;
        UpdateBusy();
    }

    /// <summary>Trwa przebieg albo „po” dopiero czeka (np. usługa zatrzymana): zamknięcie programu ma zapytać.</summary>
    void UpdateBusy()
    {
        if (_running || _hooks.AfterPending(_job)) _busy ??= App.Ops.Busy(Interrupt);
        else
        {
            _busy?.Dispose();
            _busy = null;
        }
    }

    /// <summary>„Przerwij i zamknij” przy zamykaniu programu.</summary>
    void Interrupt()
    {
        if (_running) _cts.Cancel();
        else Close(); // podgląd: zamknięcie uruchamia „po”
    }

    void ReleaseLock()
    {
        _lock?.Dispose();
        _lock = null;
    }

    async void Override()
    {
        if (_plan == null) return;
        var why = new List<string>();
        if (_plan.Pairs.Any(p => p.Overridable && p.Block == SyncBlock.EmptySide))
            why.Add(L.T("Zabezpieczenie zatrzymało synchronizację, bo jedna strona jest pusta. Tak bywa przy odłączonym dysku - wtedy synchronizacja usunęłaby wszystko po drugiej stronie (do kosza)."));
        if (_plan.Pairs.Any(p => p.Overridable && p.Block == SyncBlock.TargetIdentity))
            why.Add(L.T("Zabezpieczenie zatrzymało synchronizację, bo folder celu nie wygląda na zapamiętany cel (brak znacznika, inny dysk albo brak folderu). Tak bywa, gdy dysk nie jest podłączony albo zamontowany - wtedy kopia trafiłaby na dysk systemowy. Jeśli to właściwy folder (np. nowy dysk kopii), po udanej synchronizacji zostanie zapamiętany jako cel."));
        if (!await Dialogs.Confirm(this, L.T("Synchronizuj mimo to"),
                string.Join("\n\n", why) + "\n\n" + L.T("Kontynuować, bo to zamierzone? Przed wykonaniem zobaczysz listę zmian."),
                L.T("Kontynuuj"), L.T("Anuluj")))
            return;
        _overrides = _plan.Overrides(_overrides);
        await ReanalyzeAsync();
    }

    /// <summary>Ponowna analiza po świadomym pominięciu zabezpieczenia - zawsze z listą zmian przed wykonaniem.</summary>
    async Task ReanalyzeAsync()
    {
        _skipPreview = false;
        if (_hooks.RestartIfAfterRan()) _hookLog.Clear(); // kolejka uruchomiła już „po”: od nowa z „przed”
        _primary.IsVisible = false;
        _override.IsVisible = false;
        _deleteAnyway.IsVisible = false;
        _title.ClearValue(TextBlock.ForegroundProperty); // null wyłącza kolor z motywu (tytuł znikał)
        _title.Text = _job.IsFolders ? L.T("Analiza folderów…") : L.T("Kopia…");
        _info.Foreground = Look.Muted;
        _missing.IsVisible = false;
        _report.IsVisible = false;
        _list.IsVisible = false;
        _preview.IsVisible = false;
        _bar.IsVisible = true;
        _bar.IsIndeterminate = true;
        ReleaseLock();
        await AnalyzeAsync();
    }

    /// <summary>„Usuń mimo to”: zmiany par wstrzymanych limitem usuwania wracają do planu (bez ponownej analizy).</summary>
    async void DeleteAnyway()
    {
        if (_plan == null || _running) return;
        var held = _plan.Pairs.Where(p => p.Fatal != null && p.Block == SyncBlock.DeleteThreshold).ToList();
        int del = held.Sum(p => p.DeleteFiles), total = held.Sum(p => p.TargetFiles);
        if (!await Dialogs.Confirm(this, L.T("Usuń mimo to"),
                L.T($"Synchronizacja usunie {del} z {total} plików w celu ({100.0 * del / Math.Max(1, total):0.#}%), a limit zadania to {_job.MaxDeletePercent}%. Tak bywa, gdy pliki w źródle zostały usunięte przez pomyłkę albo zaszyfrowane.")
                + "\n\n" + (_job.Versioning ? L.T("Usunięte pliki trafią do folderu wersji.") : L.T("Usunięte pliki trafią do kosza."))
                + " " + L.T("Pokazać listę zmian razem z usunięciami? Synchronizacja zacznie się dopiero po „Synchronizuj”."),
                L.T("Usuń mimo to"), L.T("Anuluj")))
            return;
        if (_hooks.RestartIfAfterRan())
        {
            _hookLog.Clear();
            _releaseDeletes = true;
            await ReanalyzeAsync();
            return;
        }
        _plan.ReleaseDeleteLimit();
        ShowPreview();
    }

    async Task AnalyzeAsync()
    {
        _lock = SyncRunner.TryLock(_job);
        if (_lock == null)
        {
            Done(L.T("To zadanie już trwa (np. uruchomione z harmonogramu)."), null);
            return;
        }
        if (_hooks.NeedsBefore && _job.Before is { IsSet: true } before)
        {
            SetRunning(true);
            _cancel.Content = L.T("Przerwij");
            _title.Text = L.T("Polecenie przed synchronizacją…");
            _info.Text = before.Program;
            var held = await Task.Run(() => SyncHooks.RunBefore(_job, _hookLog, _cts.Token));
            SetRunning(false);
            if (held != null)
            {
                Result = held;
                _entry = SyncRunner.Record(_job, held, scheduled: false);
                Done(held.Cancelled ? L.T("Przerwano polecenie przed synchronizacją") : L.T("Wstrzymano: polecenie przed synchronizacją się nie udało"), held.Errors);
                return;
            }
        }
        _hooks.BeforeDone();
        UpdateBusy();
        if (!_job.IsFolders)
        {
            await RunBackupAsync();
            return;
        }
        try
        {
            SetRunning(true);
            _cancel.Content = L.T("Przerwij");
            var runJob = _job;
            if (_job.SnapshotSource)
            {
                ReleaseSnapshot(); // ponowna analiza: nowa migawka
                _title.Text = L.T("Migawka źródła (btrfs)…");
                var taken = await Task.Run(() => BtrfsSourceSnapshot.Take(_job, _cts.Token));
                _snap = taken.Snapshot;
                runJob = taken.Job;
            }
            var started = System.Diagnostics.Stopwatch.StartNew();
            var last = SyncRunner.LoadScanStats(_job);
            var scan = new Progress<SyncScanProgress>(p =>
            {
                if (!_running) return;
                var est = SyncRunner.ScanEstimate(last, p.TotalFiles, started.Elapsed);
                _title.Text = L.T($"Analiza folderów… {SyncSpeedMeter.Clock(started.Elapsed)}")
                    + (est is { } e ? $" · {e.Fraction:P0}" + (e.Remaining is { } r ? L.T($" · zostało ok. {SyncSpeedMeter.Clock(r)}") : "") : "")
                    + (p.Pairs > 1 ? L.T($" (para {p.Pair} z {p.Pairs})") : "");
                if (est is { } e2)
                {
                    _bar.IsIndeterminate = false;
                    _bar.Value = e2.Fraction * 1000;
                }
                _info.Text = L.T($"Lewa: {p.LeftFiles:N0} plików, {Fmt.Size(p.LeftBytes)}    Prawa: {p.RightFiles:N0} plików, {Fmt.Size(p.RightBytes)}\n{p.Current}");
            });
            // Kolejka (bez podglądu) działa jak harmonogram: brakującego folderu celu nie tworzy.
            var options = new SyncPlanOptions(Interactive: !_skipPreview, _overrides);
            _plan = await Task.Run(() => SyncEngine.Plan(runJob, options, _cts.Token, scan));
            SyncRunner.SaveScanStats(_job, _plan);
            if (_releaseDeletes)
            {
                _releaseDeletes = false;
                _plan.ReleaseDeleteLimit();
            }
            _info.Text = SyncRunner.PairsText(_job);
        }
        catch (OperationCanceledException)
        {
            SetRunning(false);
            Close();
            return;
        }
        catch (Exception ex)
        {
            SetRunning(false);
            ReleaseSnapshot();
            RunAfterDetached("errors");
            Done(L.T("Analiza się nie udała"), new[] { ex.Message });
            return;
        }
        SetRunning(false);
        ShowPreview();
        if (!_plan.HasChanges && !_plan.Fatals.Any())
        {
            await RecordUpToDateAsync();
            if (_skipPreview) Finish(success: Result?.Ok == true);
        }
        else if (_skipPreview && !_plan.Fatals.Any()) Primary();
        else if (_skipPreview)
        {
            RunAfterDetached("held");
            Finish(success: false); // wstrzymane zabezpieczeniem
        }
    }

    /// <summary>
    /// Analiza doszła do końca i nie ma nic do zrobienia: wykonuje pusty plan (zapis stanu, jak harmonogram)
    /// i zapisuje uruchomienie („bez zmian”) w statusie, historii i logu - „Ostatnio” pokazuje tę chwilę.
    /// </summary>
    async Task RecordUpToDateAsync()
    {
        var plan = _plan!;
        SetRunning(true);
        SyncResult result;
        try { result = await Task.Run(() => SyncEngine.Execute(plan, new LinuxSyncTrash(), null, CancellationToken.None)); }
        catch (Exception ex)
        {
            result = new SyncResult();
            result.Errors.Add(ex.Message);
        }
        await ReleaseSnapshotInto(result);
        await AfterHookAsync(result);
        SetRunning(false);
        Result = result;
        _entry = SyncRunner.Record(_job, result, scheduled: false);
        ReleaseLock(); // skończone: otwarte okno z wynikiem nie może blokować harmonogramu
        _report.IsVisible = true;
        await AfterSuccessAsync(result);
    }

    /// <summary>
    /// Po udanej synchronizacji: pytanie o oznaczenie folderów celu (raz na zadanie, tylko z podglądem) albo ciche
    /// oznaczenie, gdy użytkownik już się zgodził; po świadomie pominiętym zabezpieczeniu - nowy znacznik.
    /// </summary>
    async Task AfterSuccessAsync(SyncResult result)
    {
        if (!result.Ok) return;
        bool? consent = null;
        if (!_skipPreview && SyncTargets.ShouldAsk(_job))
        {
            var roots = SyncTargets.Unmarked(_job).Select(u => u.Root).ToList();
            int choice = await Dialogs.Choose(this, L.T("Oznaczyć folder celu?"), SyncRunner.MarkQuestion(roots),
                L.T("Oznacz"), L.T("Nie teraz"), L.T("Nie, nie pytaj więcej"));
            consent = choice switch { 0 => true, 2 => false, _ => null };
            if (consent == null) SyncTargets.Postpone(_job);
        }
        if (!SyncTargets.AfterRun(_job, consent, out var errors)) return;
        JobChanged?.Invoke();
        if (errors.Count > 0)
            await Dialogs.Info(this, L.T("Znacznik celu"), L.T("Nie udało się zapisać znacznika celu:\n") + string.Join("\n", errors));
    }

    void ShowPreview()
    {
        var plan = _plan!;
        _bar.IsVisible = false;
        var parts = new List<string>();
        if (plan.Copies > 0) parts.Add(L.T($"skopiuje {plan.Copies}"));
        if (plan.Overwrites > 0) parts.Add(L.T($"zaktualizuje {plan.Overwrites}"));
        if (plan.Deletes > 0) parts.Add(plan.Job.Versioning ? L.T($"usunie {plan.Deletes} (do folderu wersji)") : L.T($"usunie {plan.Deletes} (do kosza)"));
        if (plan.CreatedDirs > 0) parts.Add(L.T($"utworzy folderów {plan.CreatedDirs}"));
        if (plan.CopyBytes > 0) parts.Add(Fmt.Size(plan.CopyBytes));
        // Pominięta para (zabezpieczenie) to nie „zsynchronizowane” - tytuł musi to mówić wprost.
        int skipped = plan.Pairs.Count(p => p.Fatal != null);
        _title.Text = skipped > 0
            ? (skipped == plan.Pairs.Count ? L.T("Wstrzymano - nic nie zostanie zrobione") : L.T($"Wstrzymano {skipped} z {plan.Pairs.Count} par folderów"))
              + (plan.HasChanges ? L.T($". Pozostałe: {string.Join(", ", parts)}") : "")
            : plan.HasChanges ? L.T($"Zmiany: {string.Join(", ", parts)}") : SyncPreview.IdleTitle(plan);
        if (skipped > 0) _title.Foreground = Look.Alert;
        else _title.ClearValue(TextBlock.ForegroundProperty);
        _override.IsVisible = plan.CanOverride;
        _deleteAnyway.IsVisible = plan.DeleteLimitHit;

        // Podsumowanie po ludzku (z wstrzymanymi parami, konfliktami i błędami odczytu), filtr i lista zmian.
        _list.IsVisible = false;
        _preview.Show(plan);
        _preview.IsVisible = true;

        _primary.IsVisible = plan.HasChanges;
        _cancel.Content = plan.HasChanges ? L.T("Anuluj") : L.T("Zamknij");
        if (plan.HasChanges) _primary.Focus();
    }

    async void Primary()
    {
        if (_plan == null || _running) return;
        if (_hooks.RestartIfAfterRan())
        {
            // Kolejka wstrzymała część par i uruchomiła już „po”: reszta też idzie od nowa z „przed”.
            _hookLog.Clear();
            await ReanalyzeAsync();
            return;
        }
        SetRunning(true);
        _primary.IsVisible = false;
        _override.IsVisible = false;
        _deleteAnyway.IsVisible = false;
        _cancel.Content = L.T("Przerwij");
        _list.IsVisible = false;
        _preview.IsVisible = false;
        _bar.IsVisible = false;
        _progress.IsVisible = true;
        _progress.Start();
        Look.TwoLines(_info, on: true);
        _info.Foreground = Look.Muted;
        _title.ClearValue(TextBlock.ForegroundProperty); // null wyłącza kolor z motywu (tytuł znikał)
        _title.Text = L.T("Synchronizacja…");

        var progress = new LatestProgress<SyncProgress>(p =>
        {
            if (!_running) return;
            double frac = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.ItemsTotal > 0 ? (double)p.ItemsDone / p.ItemsTotal : 0;
            _title.Text = L.T($"Synchronizacja… {Math.Clamp(frac, 0, 1):P0}");
            _progress.Report(p);
            _info.Text = p.Describe(); // skąd i dokąd
        });

        SyncResult result;
        try
        {
            var plan = _plan;
            result = await Task.Run(() => SyncEngine.Execute(plan, new LinuxSyncTrash(), progress, _cts.Token));
        }
        catch (Exception ex)
        {
            result = new SyncResult();
            result.Errors.Add(ex.Message);
        }
        await ReleaseSnapshotInto(result);
        await AfterHookAsync(result);
        SetRunning(false);
        Result = result;
        _progress.Finish(result);
        _entry = SyncRunner.Record(_job, result, scheduled: false);
        Done(result.Headline(), result.Errors);
        await AfterSuccessAsync(result);
    }

    /// <summary>Migawka źródła usuwana po wykonaniu; błąd usunięcia trafia do wyniku.</summary>
    async Task ReleaseSnapshotInto(SyncResult result)
    {
        if (_snap is not { } s) return;
        _snap = null;
        if (await Task.Run(s.Release) is { } err) result.Errors.Add(err);
    }

    /// <summary>E5-E7: kopia innego rodzaju - bez podglądu, z postępem w opisie i raportem po zakończeniu.</summary>
    async Task RunBackupAsync()
    {
        SetRunning(true);
        _cancel.Content = L.T("Przerwij");
        _title.Text = L.T("Kopia…");
        var progress = new Progress<string>(t =>
        {
            if (_running) _info.Text = t;
        });
        var job = _job;
        var result = await Task.Run(() => SyncBackups.Run(job, _cts.Token, progress));
        await AfterHookAsync(result);
        SetRunning(false);
        Result = result;
        _entry = SyncRunner.Record(_job, result, scheduled: false);
        Done(result.Headline(), result.Errors);
    }

    /// <summary>„Po” na końcu wykonania (dopisuje do wyniku dziennik „przed” i „po”).</summary>
    async Task AfterHookAsync(SyncResult result)
    {
        if (!_hooks.TakeAfter()) return;
        if (_job.After is { IsSet: true } after)
        {
            _title.Text = L.T("Polecenie po synchronizacji…");
            _info.Text = after.Program;
        }
        var log = _hookLog.ToList();
        await Task.Run(() => SyncHooks.RunAfter(_job, result, log));
    }

    /// <summary>„Po”, gdy okno kończy bez wykonania (anulowany podgląd, błąd analizy, wstrzymanie) - w tle, bez zapisu w historii.</summary>
    async void RunAfterDetached(string resultCode)
    {
        if (_job.After is not { IsSet: true } after || !_hooks.TakeAfter()) return;
        var job = _job;
        using var busy = App.Ops.Busy(); // zamknięcie programu poczeka na „po”
        UpdateBusy();
        try { await Task.Run(() => SyncHooks.Run(after, job, before: false, resultCode)); }
        catch { } // „async void”: błąd polecenia w tle nie może zamknąć programu
    }

    void Done(string title, IEnumerable<string>? errors)
    {
        ReleaseLock(); // skończone: otwarte okno z wynikiem nie może blokować harmonogramu
        _title.Text = title;
        if (_progress.IsVisible) Look.TwoLines(_info, on: false);
        _info.Text = ""; // czas i prędkości pokazuje panel postępu
        _info.Foreground = Look.Muted;
        _bar.IsVisible = false;
        var items = errors?.Take(1000).Select(SystemMessages.Explain).ToList() ?? new List<string>();
        if (Result?.MissingProgram is { } program) _missing.Show([program]);
        _list.ItemsSource = items;
        _list.IsVisible = items.Count > 0;
        _primary.IsVisible = false;
        _override.IsVisible = false;
        _deleteAnyway.IsVisible = false;
        _report.IsVisible = Result != null;
        _cancel.Content = L.T("Zamknij");
        _cancel.IsDefault = true;
        Dispatcher.UIThread.Post(() => _cancel.Focus());
        Finish(success: Result is { Ok: true, Cancelled: false } && items.Count == 0);
    }
}
