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
public sealed partial class SyncJobDialog : DialogBase
{
    public SyncJob Result { get; private set; }

    readonly TextBox _name = new();
    readonly RadioButton[] _modes;
    readonly TextBlock _modeHelp;
    readonly StackPanel _pairs = new();
    readonly List<(TextBox Left, TextBox Right)> _pairBoxes = new();
    readonly CheckBox _hourShift = new();
    readonly TextBox _excludes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinLines = 4, MaxLines = 8, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };
    readonly TextBox _includes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinLines = 2, MaxLines = 6, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };
    readonly RadioButton _toTrash = new() { GroupName = "deleted" };
    readonly RadioButton _toVersions = new() { GroupName = "deleted" };
    readonly StackPanel _versionsPanel = new() { Margin = new Thickness(24, 0, 0, 0) };
    readonly TextBox _versionsFolder = new();
    readonly TextBox _keepDays = new() { Width = 60 };
    readonly ComboBox _retention = new() { MinWidth = 300 };
    readonly TextBox _versionsMaxGb = new() { Width = 60 };
    readonly TextBox _maxDelete = new() { Width = 50 };
    readonly TextBox _staleDays = new() { Width = 50 };
    readonly CheckBox _markTargets = new();
    readonly ComboBox _verify = new() { MinWidth = 160 };
    readonly Expander _filtersExp = new();
    readonly Expander _optionsExp = new();
    readonly TextBlock _filtersSummary = new();
    readonly TextBlock _optionsSummary = new();
    readonly StackPanel _schedules = new();
    readonly List<ScheduleRow> _scheduleRows = new();
    readonly TextBlock _noSchedule;
    readonly TextBlock _scheduleWarn;
    readonly TextBlock _error;
    readonly IReadOnlyList<string> _targets;
    readonly IReadOnlyList<SyncJob> _otherJobs;
    readonly TextBlock _overlapWarn;
    static readonly Brush WarnBrush = Look.Alert;
    /// <summary>Wynik „wstrzymano (zabezpieczenie)” - inny niż błąd.</summary>
    internal static readonly Brush HeldBrush = Look.Held;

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

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20), MinHeight = 700 }; // tyle samo dla każdego rodzaju zadania

        // --- nazwa
        body.Children.Add(Header(L.T("Nazwa")));
        _name.Text = src.Name;
        body.Children.Add(_name);
        AddKindSelector(body, src);
        int folderFrom = body.Children.Count;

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

        // --- filtry i opcje usuwania: zwijane sekcje (okno nie puchnie), podsumowanie w nagłówku
        var filters = new StackPanel();
        var options = new StackPanel();

        // --- wykluczenia
        filters.Children.Add(Header(L.T("Wykluczenia (jedno w wierszu, składnia FreeFileSync)")));
        var exHelp = Label(L.T(@"\Folder\ - folder w korzeniu pary,  *\thumbs.db - plik w każdym miejscu,  *.tmp - po rozszerzeniu"), secondary: true, size: 12);
        exHelp.Margin = new Thickness(0, 0, 0, 4);
        filters.Children.Add(exHelp);
        _excludes.Text = string.Join(Environment.NewLine, src.Excludes);
        filters.Children.Add(_excludes);

        // --- uwzględnij
        filters.Children.Add(Header(L.T("Uwzględnij tylko (puste = wszystko)")));
        var inHelp = Label(L.T(@"*.jpg - tylko zdjęcia JPG,  \Dokumenty\ - tylko ten folder z zawartością. Wykluczenia działają dalej; reszta plików nie jest ani kopiowana, ani usuwana."), secondary: true, size: 12);
        inHelp.Margin = new Thickness(0, 0, 0, 4);
        filters.Children.Add(inHelp);
        _includes.Text = string.Join(Environment.NewLine, src.Includes);
        filters.Children.Add(_includes);

        // --- usunięte i zastąpione pliki: kosz albo wersje
        options.Children.Add(Header(L.T("Usunięte i zastąpione pliki")));
        _toTrash.Content = L.T("Do kosza");
        _toVersions.Content = L.T("Do folderu wersji (z datą w nazwie)");
        _toVersions.ToolTip = L.T("Jak „Wersjonowanie” w FreeFileSync: każda wersja pliku zostaje obok poprzednich, np. plan.xlsx 2026-12-17 153012.xlsx");
        _toTrash.IsChecked = !src.Versioning;
        _toVersions.IsChecked = src.Versioning;
        _toTrash.Margin = new Thickness(0, 0, 18, 0);
        _toTrash.Checked += (_, _) => UpdateHelp();
        _toVersions.Checked += (_, _) => UpdateHelp();
        options.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _toTrash, _toVersions } });
        var vGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        vGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        vGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        vGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var vLabel = Label(L.T("Folder wersji:"), size: 13);
        vLabel.VerticalAlignment = VerticalAlignment.Center;
        vLabel.Margin = new Thickness(0, 0, 8, 0);
        _versionsFolder.Text = src.VersioningFolder ?? "";
        _versionsFolder.ToolTip = L.T($"Puste = folder {SyncVersions.Name} w każdym synchronizowanym folderze");
        var vBrowse = new Button { Content = "…", Margin = new Thickness(4, 0, 0, 0), ToolTip = L.T("Wybierz folder") };
        vBrowse.Click += (_, _) =>
        {
            if (FolderPickerDialog.Pick(this, L.T("Folder wersji"), _versionsFolder.Text, allowRemote: false) is { } folder)
                _versionsFolder.Text = folder;
        };
        Grid.SetColumn(_versionsFolder, 1);
        Grid.SetColumn(vBrowse, 2);
        vGrid.Children.Add(vLabel);
        vGrid.Children.Add(_versionsFolder);
        vGrid.Children.Add(vBrowse);
        var keepRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var keepLabel = Label(L.T("Przechowuj wersje:"), size: 13);
        keepLabel.VerticalAlignment = VerticalAlignment.Center;
        // Retencja: „7 dziennych, 4 tygodniowe, 6 miesięcznych” (nowe zadania) albo liczba dni (zadania sprzed 1.5).
        _retention.Items.Add(L.T($"{src.VersionKeepDaily} dziennych, {src.VersionKeepWeekly} tygodniowe, {src.VersionKeepMonthly} miesięcznych"));
        _retention.Items.Add(L.T("Przez liczbę dni"));
        _retention.SelectedIndex = src.VersionGfs || (isNew && job == null) ? 0 : 1;
        _retention.Margin = new Thickness(8, 0, 0, 0);
        _keepDays.Text = src.VersionKeepDays.ToString();
        _keepDays.Margin = new Thickness(8, 0, 8, 0);
        var keepUnit = Label(L.T("dni (0 = bez limitu)"), secondary: true, size: 13);
        keepUnit.VerticalAlignment = VerticalAlignment.Center;
        void RetentionChanged()
        {
            var v = _retention.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            _keepDays.Visibility = v;
            keepUnit.Visibility = v;
        }
        _retention.SelectionChanged += (_, _) => { RetentionChanged(); UpdateSummaries(); };
        RetentionChanged();
        keepRow.Children.Add(keepLabel);
        keepRow.Children.Add(_retention);
        keepRow.Children.Add(_keepDays);
        keepRow.Children.Add(keepUnit);
        var vMaxRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var vMaxLabel = Label(L.T("Najwyżej"), size: 13);
        vMaxLabel.VerticalAlignment = VerticalAlignment.Center;
        _versionsMaxGb.Text = src.VersionMaxMB == 0 ? "0" : (src.VersionMaxMB / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        _versionsMaxGb.Margin = new Thickness(8, 0, 8, 0);
        var vMaxUnit = Label(L.T("GB na wersje (0 = bez limitu; nadmiar - najstarsze usuwane)"), secondary: true, size: 13);
        vMaxUnit.VerticalAlignment = VerticalAlignment.Center;
        vMaxRow.Children.Add(vMaxLabel);
        vMaxRow.Children.Add(_versionsMaxGb);
        vMaxRow.Children.Add(vMaxUnit);
        var vHelp = Label(L.T($"Puste pole = folder {SyncVersions.Name} w synchronizowanym folderze (synchronizacja go pomija). We wskazanym folderze, i w domyślnym wspólnym dla kilku zadań, każde zadanie ma własny podfolder. Na serwerze (SFTP / FTP) bez zmian: kosz synchronizacji w folderze pary."), secondary: true, size: 12);
        vHelp.Margin = new Thickness(0, 4, 0, 0);
        _versionsPanel.Children.Add(vGrid);
        _versionsPanel.Children.Add(keepRow);
        _versionsPanel.Children.Add(vMaxRow);
        _versionsPanel.Children.Add(vHelp);
        options.Children.Add(_versionsPanel);
        if (!isNew)
        {
            var versionsBtn = new Button { Content = L.T("Wersje…"), Margin = new Thickness(0, 8, 0, 0), ToolTip = L.T("Przeglądanie i przywracanie wersji plików tego zadania (zapisane ustawienia)") };
            versionsBtn.Click += (_, _) => SyncVersionsDialog.ShowFor(src);
            options.Children.Add(versionsBtn);
        }

        // --- zabezpieczenia (4.2, 4.4): limit usuwania i znacznik folderu celu
        options.Children.Add(Header(L.T("Zabezpieczenia")));
        var maxRow = new StackPanel { Orientation = Orientation.Horizontal };
        var maxLabel = Label(L.T("Wstrzymaj, gdy synchronizacja usunęłaby więcej niż"), size: 13);
        maxLabel.VerticalAlignment = VerticalAlignment.Center;
        _maxDelete.Text = src.MaxDeletePercent.ToString();
        _maxDelete.Margin = new Thickness(8, 0, 8, 0);
        var maxUnit = Label(L.T("% plików w celu (0 = bez limitu)"), secondary: true, size: 13);
        maxUnit.VerticalAlignment = VerticalAlignment.Center;
        maxRow.Children.Add(maxLabel);
        maxRow.Children.Add(_maxDelete);
        maxRow.Children.Add(maxUnit);
        options.Children.Add(maxRow);
        var maxHelp = Label(L.T($"Chroni przed skasowaniem kopii, gdy w źródle zniknie dużo plików (pomyłka, zaszyfrowanie). Z okna synchronizacji można świadomie pominąć („Usuń mimo to”), z harmonogramu para jest wstrzymywana. W obustronnej każda strona liczy się osobno. Cele z mniej niż {SyncJob.DeleteLimitMinFiles} plikami nie są sprawdzane."), secondary: true, size: 12);
        maxHelp.Margin = new Thickness(0, 4, 0, 0);
        options.Children.Add(maxHelp);
        // 4.7: ostrzeżenie „kopia nieaktualna” (panel, powiadomienie).
        var staleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var staleLabel = Label(L.T("Ostrzegaj, gdy nie ma udanej kopii od"), size: 13);
        staleLabel.VerticalAlignment = VerticalAlignment.Center;
        _staleDays.Text = src.StaleAfterDays.ToString();
        _staleDays.Margin = new Thickness(8, 0, 8, 0);
        var staleUnit = Label(L.T("dni (0 = według harmonogramu)"), secondary: true, size: 13);
        staleUnit.VerticalAlignment = VerticalAlignment.Center;
        staleRow.Children.Add(staleLabel);
        staleRow.Children.Add(_staleDays);
        staleRow.Children.Add(staleUnit);
        options.Children.Add(staleRow);
        _markTargets.IsChecked = src.MarkTargets == true;
        _markTargets.Content = L.F("Oznacz folder docelowy znacznikiem ({0})", SyncTargets.MarkerName); // stała w $"" dałaby gotowy napis bez klucza
        _markTargets.ToolTip = L.T("Przed każdą synchronizacją program sprawdza, czy znacznik jest na miejscu. Niepodłączony albo niezamontowany dysk (pusty folder w jego miejscu) albo inny dysk wstrzymuje synchronizację zamiast kopiować wszystko na dysk systemowy.");
        _markTargets.Margin = new Thickness(0, 8, 0, 0);
        options.Children.Add(_markTargets);
        int marked = src.Pairs.Count(p => p.LeftTarget?.Marker != null) + src.Pairs.Count(p => p.RightTarget?.Marker != null);
        var markHelp = Label((marked > 0 ? L.T($"Oznaczone foldery: {marked}. ") : "")
            + L.T("Znacznik powstaje w istniejących folderach celu przy zapisie, w nowych - po pierwszej udanej synchronizacji. Odznaczenie zapomina znaczniki (pliki zostają w folderach)."), secondary: true, size: 12);
        markHelp.Margin = new Thickness(0, 4, 0, 0);
        options.Children.Add(markHelp);

        // --- porównanie czasu
        _hourShift.IsChecked = src.IgnoreHourShift;
        _hourShift.Content = L.T("Różnica dokładnie o godzinę to ten sam plik");
        _hourShift.ToolTip = L.T("Pendrive FAT/exFAT używany na komputerach w różnych strefach albo po zmianie czasu: bez tego wszystkie pliki wyglądają na zmienione. Dla dysków FAT/exFAT działa zawsze.");
        _hourShift.Margin = new Thickness(0, 10, 0, 0);
        options.Children.Add(_hourShift);

        // --- weryfikacja po kopiowaniu (4.8)
        var verifyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var verifyLabel = Label(L.T("Weryfikacja po kopiowaniu:"), size: 13);
        verifyLabel.VerticalAlignment = VerticalAlignment.Center;
        verifyLabel.Margin = new Thickness(0, 0, 8, 0);
        _verify.ItemsSource = SyncVerification.Choices.Select(SyncVerification.Label).ToList();
        _verify.SelectedIndex = Array.IndexOf(SyncVerification.Choices, src.Verify);
        verifyRow.Children.Add(verifyLabel);
        verifyRow.Children.Add(_verify);
        options.Children.Add(verifyRow);
        var verifyHelp = Label(SyncVerification.Hint, secondary: true, size: 12);
        verifyHelp.Margin = new Thickness(0, 4, 0, 0);
        options.Children.Add(verifyHelp);
        AddRcloneOptions(options, src);

        body.Children.Add(Section(_filtersExp, L.T("Filtry"), _filtersSummary, filters));
        body.Children.Add(Section(_optionsExp, L.T("Usuwanie i porównanie"), _optionsSummary, options));
        MarkFolderControls(body, folderFrom);
        AddHooksSection(body, src);
        _excludes.TextChanged += (_, _) => UpdateSummaries();
        _includes.TextChanged += (_, _) => UpdateSummaries();
        _keepDays.TextChanged += (_, _) => UpdateSummaries();
        _versionsMaxGb.TextChanged += (_, _) => UpdateSummaries();
        _maxDelete.TextChanged += (_, _) => UpdateSummaries();
        _hourShift.Checked += (_, _) => UpdateSummaries();
        _hourShift.Unchecked += (_, _) => UpdateSummaries();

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
        _error.Foreground = Look.Error;
        _error.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var save = new Button { Content = isNew ? L.T("Utwórz") : L.T("Zapisz"), MinWidth = 100, IsDefault = true };
        save.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        save.Foreground = Look.OnAccent;
        var cancel = new Button { Content = L.T("Anuluj"), MinWidth = 100, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) => Save();
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        body.Children.Add(buttons);

        SetBody(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        UpdateHelp();
        UpdateKind();
        Loaded += (_, _) =>
        {
            if (isNew && !IsBackupKind && _pairBoxes[0].Left.Text.Length == 0) _pairBoxes[0].Left.Focus();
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

    /// <summary>Zwijana sekcja: tytuł jak nagłówki sekcji, obok szare podsumowanie zawartości.</summary>
    static Expander Section(Expander exp, string title, TextBlock summary, UIElement content)
    {
        var head = new TextBlock { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
        head.Inlines.Add(new System.Windows.Documents.Run(title) { FontWeight = FontWeights.SemiBold });
        head.Inlines.Add(new System.Windows.Documents.Run("   "));
        summary.FontSize = 13;
        summary.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        head.Inlines.Add(new System.Windows.Documents.InlineUIContainer(summary) { BaselineAlignment = BaselineAlignment.Center });
        exp.Header = head;
        exp.Content = content;
        exp.Margin = new Thickness(0, 14, 0, 0);
        exp.HorizontalAlignment = HorizontalAlignment.Stretch;
        return exp;
    }

    static int Lines(TextBox box) => box.Text.Split('\n').Count(x => x.Trim().Length > 0);

    void UpdateSummaries()
    {
        _filtersSummary.Text = SyncRunner.FiltersSummary(Lines(_excludes), Lines(_includes));
        _optionsSummary.Text = SyncRunner.OptionsSummary(_toVersions.IsChecked == true, _keepDays.Text, _hourShift.IsChecked == true, _maxDelete.Text,
            gfs: _retention.SelectedIndex == 0 ? _retention.SelectedItem as string : null);
    }

    void UpdateHelp()
    {
        if (_modes == null || _modeHelp == null || _scheduleWarn == null) return;
        bool versions = _toVersions.IsChecked == true;
        _modeHelp.Text = SyncRunner.ModeDescription(Mode) + (versions ? L.T(" Usunięte i nadpisane pliki trafiają do folderu wersji.") : L.T(" Usunięte i nadpisane pliki trafiają do Kosza."));
        _versionsPanel.Visibility = versions ? Visibility.Visible : Visibility.Collapsed;
        UpdateSummaries();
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
            ? L.T("Uwaga: z harmonogramu synchronizacja biegnie bez podglądu i bez pytania, a usuwa pliki (do Kosza). Zabezpieczenia: para jest wstrzymywana, gdy folder źródłowy nie istnieje, gdy jedna strona jest nagle pusta, gdy cel jest niedostępny (niepodłączony dysk, brak folderu celu) albo gdy usunięcie przekroczyłoby limit.")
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
            t.Inlines.Add(new System.Windows.Documents.Run(e.StatusText) { Foreground = e.Status == "OK" ? Look.Ok : e.Status == SyncReport.Held ? HeldBrush : WarnBrush });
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
        UIElement Pickers(TextBox target) => new StackPanel { Orientation = Orientation.Horizontal, Children = { Browse(target), RcloneButton(target) } };
        Put(Pickers(l), 1);
        Put(arrow, 2);
        Put(r, 3);
        Put(Pickers(r), 4);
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
        if (IsBackupKind) pairs.Clear(); // kopia innego rodzaju: bez par folderów
        string? error = IsBackupKind ? null : SyncRunner.PairsError(pairs,
            L.T("Podaj pełne ścieżki (np. C:\\Users\\...\\Dokumenty), adresy folderów na serwerze (np. sftp://ja@serwer:22/kopie) albo remote rclone (np. rclone:proton:Kopie)."));
        var (backup, backupError) = ReadBackup();
        error ??= backupError;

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
        int keepDays = 30;
        bool versioning = _toVersions.IsChecked == true;
        bool gfs = _retention.SelectedIndex == 0;
        if (error == null && versioning && !gfs && (!int.TryParse(_keepDays.Text.Trim(), out keepDays) || keepDays < 0))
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

        var name = _name.Text.Trim();
        if (name.Length == 0) name = backup != null ? SyncBackups.KindName(SelectedKind) : SyncRunner.FolderName(pairs[0].Left);
        var folder = _versionsFolder.Text.Trim().Trim('"');
        var job = new SyncJob
        {
            Id = Result.Id,
            CreatedUtc = Result.CreatedUtc ?? DateTime.UtcNow,
            Group = Result.Group,
            Name = name,
            Mode = Mode,
            Pairs = pairs,
            Excludes = _excludes.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            Includes = _includes.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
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
            RunOnTargetMount = Result.RunOnTargetMount, // opcja tylko na Linuksie - Windows jej nie gubi
            Before = before,
            After = after,
            Sensitive = _sensitive.IsChecked == true,
            RcloneTpsLimit = tps,
            RcloneCheckers = checkers,
            Kind = SelectedKind,
            Backup = backup,
            SnapshotSource = Result.SnapshotSource, // opcja tylko na Linuksie - Windows jej nie gubi
        };
        SyncTargets.CarryOver(Result, job);
        job.KeepUnknown(Result);
        if ((SyncBackups.SettingsError(job) ?? SaveBackupSecret(job)) is { } backupProblem)
        {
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
        if (!BackupFolder.Offer(this, job))
        {
            _error.Text = L.T("Nie ma folderu na kopię. Wybierz inny albo pozwól go utworzyć.");
            return;
        }
        if (job.MarkTargets == false) SyncTargets.Forget(job);
        else if (job.MarkTargets == true && SyncTargets.Mark(job) is { Count: > 0 } markErrors)
            MessageBox.Show(this, L.T("Nie udało się zapisać znacznika celu (spróbuje ponownie przy synchronizacji):\n") + string.Join("\n", markErrors),
                L.T("Znacznik celu"), MessageBoxButton.OK, MessageBoxImage.Warning);
        Result = job;
        DialogResult = true;
    }
}
