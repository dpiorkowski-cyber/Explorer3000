using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Ui;

/// <summary>Kreator i edycja zadania synchronizacji (jak na Windows). Zmienia zadanie dopiero po „Zapisz”.</summary>
public sealed class SyncJobWindow : DialogWindow
{
    public SyncJob Result { get; private set; }

    readonly TextBox _name = new();
    readonly RadioButton[] _modes;
    readonly TextBlock _modeHelp = Look.Text("", 13, muted: true);
    readonly StackPanel _pairs = new() { Spacing = 6 };
    readonly List<(TextBox Left, TextBox Right)> _pairBoxes = new();
    readonly TextBox _excludes = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 90, MaxHeight = 160, FontFamily = new FontFamily("monospace") };
    readonly CheckBox _scheduleOn = new() { Content = "Uruchamiaj automatycznie (crontab / autostart)" };
    readonly ComboBox _kind = new() { ItemsSource = new[] { "codziennie", "co tydzień", "przy logowaniu" }, MinWidth = 150 };
    readonly TextBox _time = new() { Width = 70 };
    readonly ComboBox _day = new() { MinWidth = 130 };
    readonly TextBlock _scheduleWarn = Look.Text("", 13);
    readonly TextBlock _error = Look.Text("", 13);

    static readonly DayOfWeek[] Days = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };

    public SyncJobWindow(SyncJob? job) : base(job == null ? "Nowe zadanie synchronizacji" : "Zadanie synchronizacji", 760)
    {
        bool isNew = job == null;
        var src = job ?? new SyncJob { Excludes = SyncJob.DefaultExcludes() };
        Result = src;
        MaxHeight = 900;

        Body.Children.Add(Header("Nazwa"));
        _name.Text = src.Name;
        Body.Children.Add(_name);

        Body.Children.Add(Header("Rodzaj synchronizacji"));
        var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18 };
        _modes = new[] { SyncMode.Mirror, SyncMode.TwoWay, SyncMode.Update }.Select(m =>
        {
            var rb = new RadioButton
            {
                Content = m switch { SyncMode.Mirror => "Lustrzana  →", SyncMode.TwoWay => "Obustronna  ⇄", _ => "Uaktualnij  ↗" },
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

        Body.Children.Add(Header("Foldery (lewy → prawy)"));
        Body.Children.Add(_pairs);
        foreach (var p in src.Pairs) AddPair(p.Left, p.Right);
        if (_pairBoxes.Count == 0) AddPair("", "");
        Body.Children.Add(Look.Button("+ Dodaj parę folderów", () => AddPair("", "")));

        Body.Children.Add(Header("Wykluczenia (jedno w wierszu, składnia FreeFileSync)"));
        Body.Children.Add(Look.Text(@"/Folder/ - folder w korzeniu pary,  */.cache/ - folder w każdym miejscu,  *.tmp - po rozszerzeniu", 12, muted: true));
        _excludes.Text = string.Join("\n", src.Excludes);
        Body.Children.Add(_excludes);

        Body.Children.Add(Header("Harmonogram"));
        Body.Children.Add(_scheduleOn);
        var s = src.Schedule ?? new SyncSchedule();
        _scheduleOn.IsChecked = src.Schedule != null;
        _kind.SelectedIndex = (int)s.Kind;
        _time.Text = $"{s.ParsedTime().Hour:00}:{s.ParsedTime().Minute:00}";
        _day.ItemsSource = Days.Select(SyncSchedule.DayName).ToList();
        _day.SelectedIndex = Array.IndexOf(Days, s.Day);
        var sched = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(26, 0, 0, 0) };
        sched.Children.Add(_kind);
        sched.Children.Add(_day);
        sched.Children.Add(Look.Text("o"));
        sched.Children.Add(_time);
        Body.Children.Add(sched);
        _scheduleWarn.Foreground = Look.Alert;
        _scheduleWarn.Margin = new Thickness(26, 0, 0, 0);
        Body.Children.Add(_scheduleWarn);
        _scheduleOn.IsCheckedChanged += (_, _) => UpdateHelp();
        _kind.SelectionChanged += (_, _) => UpdateHelp();

        _error.Foreground = Brushes.IndianRed;
        Body.Children.Add(_error);

        AddButton(isNew ? "Utwórz" : "Zapisz", Save, primary: true);
        AddButton("Anuluj", () => Close(false));
        UpdateHelp();
        Opened += (_, _) =>
        {
            if (isNew) _pairBoxes[0].Left.Focus();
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

    void UpdateHelp()
    {
        if (_modes == null) return;
        _modeHelp.Text = SyncRunner.ModeDescription(Mode) + " Usunięte i nadpisane pliki trafiają do kosza.";
        bool on = _scheduleOn.IsChecked == true;
        _kind.IsEnabled = _time.IsEnabled = _day.IsEnabled = on;
        _day.IsVisible = _kind.SelectedIndex == 1;
        _time.IsVisible = _kind.SelectedIndex != 2;
        _scheduleWarn.Text = on && Mode != SyncMode.Update
            ? "Uwaga: z harmonogramu synchronizacja biegnie bez podglądu i bez pytania, a usuwa pliki (do kosza). Zabezpieczenia: para jest pomijana, gdy folder źródłowy nie istnieje albo jest nagle pusty."
            : "";
        _scheduleWarn.IsVisible = _scheduleWarn.Text.Length > 0;
    }

    void AddPair(string left, string right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,*,Auto,Auto") };
        var l = new TextBox { Text = left, PlaceholderText = "lewy folder" };
        var r = new TextBox { Text = right, PlaceholderText = "prawy folder" };
        Button Browse(TextBox target) => Look.Button("…", async () =>
        {
            var storage = GetTopLevel(this)?.StorageProvider;
            if (storage == null) return;
            var opts = new FolderPickerOpenOptions { Title = "Wybierz folder", AllowMultiple = false };
            if (Directory.Exists(target.Text)) opts.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(target.Text!);
            var picked = await storage.OpenFolderPickerAsync(opts);
            var path = picked.FirstOrDefault()?.TryGetLocalPath();
            if (path == null) return;
            target.Text = path;
            if (string.IsNullOrWhiteSpace(_name.Text) && target == l) _name.Text = Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } n ? n : path;
        }, "Wybierz folder");
        var arrow = Look.Text("→", 16, muted: true);
        arrow.Margin = new Thickness(10, 0);
        var entry = (l, r);
        var remove = Look.Button("✕", () =>
        {
            if (_pairBoxes.Count <= 1)
            {
                l.Text = r.Text = "";
                return;
            }
            _pairBoxes.Remove(entry);
            _pairs.Children.Remove(grid);
        }, "Usuń parę");
        void Put(Control c, int col, double left = 0)
        {
            Grid.SetColumn(c, col);
            c.Margin = new Thickness(left, 0, 0, 0);
            grid.Children.Add(c);
        }
        Put(l, 0);
        Put(Browse(l), 1, 4);
        Put(arrow, 2, 10);
        Put(r, 3);
        Put(Browse(r), 4, 4);
        Put(remove, 5, 6);
        _pairs.Children.Add(grid);
        _pairBoxes.Add(entry);
    }

    void Save()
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
        string? error = null;
        if (pairs.Count == 0) error = "Podaj co najmniej jedną parę folderów.";
        else if (pairs.Any(p => p.Left.Length == 0 || p.Right.Length == 0)) error = "Każda para potrzebuje lewego i prawego folderu.";
        else if (pairs.Any(p => !Path.IsPathFullyQualified(p.Left) || !Path.IsPathFullyQualified(p.Right))) error = "Podaj pełne ścieżki (np. /home/ja/Dokumenty).";
        else if (pairs.Any(p => PathUtil.IsSameOrInside(p.Left, p.Right) || PathUtil.IsSameOrInside(p.Right, p.Left))) error = "Foldery w parze nie mogą leżeć jeden w drugim.";
        else if (pairs.Any(p => !Directory.Exists(p.Left))) error = "Lewy folder nie istnieje: " + pairs.First(p => !Directory.Exists(p.Left)).Left;

        SyncSchedule? schedule = null;
        if (error == null && _scheduleOn.IsChecked == true)
        {
            schedule = new SyncSchedule
            {
                Kind = (SyncScheduleKind)Math.Max(0, _kind.SelectedIndex),
                Day = Days[Math.Max(0, _day.SelectedIndex)],
            };
            var t = Regex.Match((_time.Text ?? "").Trim(), @"^(\d{1,2})[:.](\d{2})$");
            if (schedule.Kind != SyncScheduleKind.AtLogon && (!t.Success || int.Parse(t.Groups[1].Value) > 23 || int.Parse(t.Groups[2].Value) > 59))
                error = "Godzina w formacie GG:MM, np. 21:00.";
            else if (t.Success)
                schedule.Time = $"{int.Parse(t.Groups[1].Value):00}:{t.Groups[2].Value}";
        }
        if (error != null)
        {
            _error.Text = error;
            return;
        }

        var name = (_name.Text ?? "").Trim();
        if (name.Length == 0) name = Path.GetFileName(pairs[0].Left.TrimEnd('/')) is { Length: > 0 } n ? n : pairs[0].Left;
        Result = new SyncJob
        {
            Id = Result.Id,
            Name = name,
            Mode = Mode,
            Pairs = pairs,
            Excludes = (_excludes.Text ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            Schedule = schedule,
        };
        Close(true);
    }
}

/// <summary>Uruchomienie zadania z panelu: analiza → podgląd zmian → synchronizacja z postępem → podsumowanie.</summary>
public sealed class SyncRunWindow : DialogWindow
{
    readonly SyncJob _job;
    readonly bool _skipPreview;
    readonly TextBlock _title = Look.Text("Analiza folderów…", 15, bold: true);
    readonly TextBlock _info;
    readonly ProgressBar _bar = new() { Height = 6, IsIndeterminate = true, Minimum = 0, Maximum = 1000 };
    readonly ListBox _list = new() { MaxHeight = 320, FontFamily = new FontFamily("monospace"), FontSize = 12, IsVisible = false };
    readonly Button _primary;
    readonly Button _cancel;
    readonly CancellationTokenSource _cts = new();
    IDisposable? _lock;
    SyncPlan? _plan;
    bool _running;

    public SyncResult? Result { get; private set; }

    public SyncRunWindow(SyncJob job, bool skipPreview) : base($"Synchronizacja: {job.Name}", 820)
    {
        _job = job;
        _skipPreview = skipPreview;
        _info = Look.Text($"{SyncRunner.ModeName(job.Mode)}: " + string.Join(", ", job.Pairs.Select(p => $"{p.Left} → {p.Right}")), 13, muted: true);
        Body.Children.Add(_title);
        Body.Children.Add(_info);
        Body.Children.Add(_bar);
        Body.Children.Add(_list);
        _primary = AddButton("Synchronizuj", Primary, primary: true);
        _primary.IsVisible = false;
        _cancel = AddButton("Przerwij", () =>
        {
            if (_running) _cts.Cancel();
            else Close();
        });
        Opened += async (_, _) => await AnalyzeAsync();
        Closing += (_, e) =>
        {
            if (_running)
            {
                e.Cancel = true;
                _cts.Cancel();
            }
        };
        Closed += (_, _) => _lock?.Dispose();
    }

    async Task AnalyzeAsync()
    {
        _lock = SyncRunner.TryLock(_job);
        if (_lock == null)
        {
            Done("To zadanie już trwa (np. uruchomione z harmonogramu).", null);
            return;
        }
        try
        {
            _running = true;
            _plan = await Task.Run(() => SyncEngine.Plan(_job, _cts.Token));
        }
        catch (OperationCanceledException)
        {
            _running = false;
            Close();
            return;
        }
        catch (Exception ex)
        {
            _running = false;
            Done("Analiza się nie udała", new[] { ex.Message });
            return;
        }
        _running = false;
        ShowPreview();
        if (_skipPreview && _plan.HasChanges && !_plan.Fatals.Any()) Primary();
    }

    void ShowPreview()
    {
        var plan = _plan!;
        _bar.IsVisible = false;
        var parts = new List<string>();
        if (plan.Copies > 0) parts.Add($"skopiuje {plan.Copies}");
        if (plan.Overwrites > 0) parts.Add($"zaktualizuje {plan.Overwrites}");
        if (plan.Deletes > 0) parts.Add($"usunie {plan.Deletes} (do kosza)");
        if (plan.CreatedDirs > 0) parts.Add($"utworzy folderów {plan.CreatedDirs}");
        if (plan.CopyBytes > 0) parts.Add(Fmt.Size(plan.CopyBytes));
        _title.Text = plan.HasChanges ? "Zmiany: " + string.Join(", ", parts) : "Foldery są zsynchronizowane - nie ma nic do zrobienia";

        var notes = new List<string>();
        notes.AddRange(plan.Fatals.Select(f => "⚠ " + f));
        if (plan.Conflicts > 0) notes.Add($"⚠ Konflikty do ręcznego rozstrzygnięcia (pominięte): {plan.Conflicts}");
        int scanErrors = plan.Pairs.Sum(p => p.ScanErrors.Count);
        if (scanErrors > 0) notes.Add($"⚠ Nie udało się odczytać: {scanErrors} (szczegóły na liście)");
        if (notes.Count > 0)
        {
            _info.Text = string.Join("\n", notes);
            _info.Foreground = Look.Alert;
        }

        var items = new List<string>();
        foreach (var pp in plan.Pairs)
        {
            if (plan.Pairs.Count > 1) items.Add($"── {pp.Pair.Left} → {pp.Pair.Right}");
            items.AddRange(pp.ScanErrors.Take(50).Select(e => "!  " + e));
            items.AddRange(pp.Actions.OrderBy(a => a.Kind == SyncActionKind.Conflict ? 0 : a.IsDelete ? 1 : 2).Take(2000).Select(Line));
            if (pp.Actions.Count > 2000) items.Add($"... i {pp.Actions.Count - 2000} więcej");
        }
        _list.ItemsSource = items;
        _list.IsVisible = items.Count > 0;

        _primary.IsVisible = plan.HasChanges;
        _cancel.Content = plan.HasChanges ? "Anuluj" : "Zamknij";
        if (plan.HasChanges) _primary.Focus();
    }

    static string Line(SyncAction a)
    {
        var sign = a.Kind switch
        {
            SyncActionKind.CopyToRight => a.Overwrite ? "→ zaktualizuj" : "→ kopiuj   ",
            SyncActionKind.CopyToLeft => a.Overwrite ? "← zaktualizuj" : "← kopiuj   ",
            SyncActionKind.CreateDirRight => "→ folder   ",
            SyncActionKind.CreateDirLeft => "← folder   ",
            SyncActionKind.DeleteRight => "✕ usuń z prawej",
            SyncActionKind.DeleteLeft => "✕ usuń z lewej",
            _ => "⚠ konflikt ",
        };
        var size = a.Bytes > 0 ? $"  ({Fmt.Size(a.Bytes)})" : "";
        var note = a.Note != null ? $"  - {a.Note}" : "";
        return $"{sign}  {a.Relative}{(a.IsDirectory ? "/" : "")}{size}{note}";
    }

    async void Primary()
    {
        if (_plan == null || _running) return;
        _running = true;
        _primary.IsVisible = false;
        _cancel.Content = "Przerwij";
        _list.IsVisible = false;
        _bar.IsVisible = true;
        _bar.IsIndeterminate = false;
        _info.Foreground = Look.Muted;
        _title.Text = "Synchronizacja…";

        var progress = new Progress<SyncProgress>(p =>
        {
            double frac = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.ItemsTotal > 0 ? (double)p.ItemsDone / p.ItemsTotal : 0;
            _bar.Value = Math.Clamp(frac, 0, 1) * 1000;
            _title.Text = $"Synchronizacja… {p.ItemsDone}/{p.ItemsTotal}" + (p.BytesTotal > 0 ? $", {Fmt.Size(p.BytesDone)} z {Fmt.Size(p.BytesTotal)}" : "");
            _info.Text = p.Current;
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
        _running = false;
        Result = result;
        SyncRunner.Record(_job, result, scheduled: false);
        Done(result.Cancelled ? "Przerwano: " + result.Summary()
            : result.Ok ? "Gotowe: " + result.Summary()
            : "Zakończono z błędami: " + result.Summary(), result.Errors);
    }

    void Done(string title, IEnumerable<string>? errors)
    {
        _title.Text = title;
        _info.Text = Result != null ? $"Czas: {Result.Duration.TotalSeconds:0.#} s" : "";
        _info.Foreground = Look.Muted;
        _bar.IsVisible = false;
        var items = errors?.Take(1000).ToList() ?? new List<string>();
        _list.ItemsSource = items;
        _list.IsVisible = items.Count > 0;
        _primary.IsVisible = false;
        _cancel.Content = "Zamknij";
        _cancel.IsDefault = true;
        Dispatcher.UIThread.Post(() => _cancel.Focus());
    }
}
