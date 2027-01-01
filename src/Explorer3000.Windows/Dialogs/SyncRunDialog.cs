using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Explorer3000.Controls;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Explorer3000.Dialogs;

/// <summary>
/// Uruchomienie zadania z panelu: analiza → podgląd zmian (ile skopiuje, nadpisze, usunie) → synchronizacja
/// z postępem → podsumowanie. Zadanie jest zablokowane przez cały czas, więc harmonogram go nie zdubluje.
/// </summary>
public sealed class SyncRunDialog : DialogBase
{
    readonly SyncJob _job;
    /// <summary>Bez podglądu (kolejka). Po świadomym pominięciu zabezpieczenia okno przechodzi w tryb z podglądem.</summary>
    bool _skipPreview;
    /// <summary>Zabezpieczenia świadomie pominięte w tym oknie („Synchronizuj mimo to”).</summary>
    SyncOverride _overrides;
    /// <summary>D35: „przed” raz na okno (także po ponownej analizie), „po” raz - gdy „przed” się udało albo go nie ma.</summary>
    readonly List<SyncLogItem> _hookLog = new();
    readonly RunHooksState _hooks = new();
    /// <summary>„Usuń mimo to” po wstrzymaniu w kolejce: nowa analiza od razu z usunięciami.</summary>
    bool _releaseDeletes;
    /// <summary>Zgłoszenie do <see cref="Operations.Busy"/>: zamknięcie programu pyta, zamiast uciąć przebieg.</summary>
    IDisposable? _busy;
    readonly TextBlock _title;
    /// <summary>Które foldery, a w trakcie pracy: który plik.</summary>
    readonly Controls.WorkPlace _where = new();
    readonly ProgressBar _bar = new() { Height = 6, MinHeight = 6, IsIndeterminate = true, Maximum = 1000 };
    readonly Slot _barPlace;
    /// <summary>Pod tytułem: wyjaśnienie, podgląd zmian, postęp albo to, co się nie udało.</summary>
    readonly Variants _content;
    readonly TextBlock _explain;
    readonly Controls.SyncProgressPanel _progress = new(graphHeight: 212);
    readonly Controls.SyncPreviewPanel _preview;
    /// <summary>Obok tytułu podglądu: ile miejsca potrzeba i ile jest wolne.</summary>
    readonly TextBlock _room = Steady.Room(Pieces.Text("", 14), new SyncRoom("", 9999L << 30, 1).Text, new SyncRoom("", 9999L << 30, null).Text);
    List<SyncRoom> _rooms = [];
    readonly Controls.ErrorList _errors = new();
    readonly System.Windows.Controls.Border _errorsBox;
    /// <summary>„Synchronizuj” przed wykonaniem, „Pokaż raport” po nim: nigdy razem, więc w jednym miejscu.</summary>
    readonly Variants _next;
    readonly Button _primary;
    readonly Button _report;
    readonly Button _cancel;
    static readonly Brush AlertBrush = Look.Alert;
    CancellationTokenSource _cts = new();
    IDisposable? _lock;
    SyncPlan? _plan;
    bool _running;

    /// <summary>Wynik do odświeżenia panelu (null = nic nie zrobiono).</summary>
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
    public bool IsDone => _finished && !_running && !_again;
    /// <summary>„Spróbuj ponownie” w tym samym oknie: na ekranie jest nowa analiza, a nie wynik.</summary>
    bool _again;

    /// <summary>W kolejce: okno zakończone bez błędów (albo bez zmian) zamyka się samo po chwili.</summary>
    public bool AutoCloseOnSuccess { get; init; }

    void Finish(bool success)
    {
        if (_finished) return;
        _finished = true;
        Finished?.Invoke(success && AutoCloseOnSuccess);
        if (success && AutoCloseOnSuccess && IsLoaded)
        {
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (!_running) Close();
            };
            t.Start();
        }
    }

    public SyncRunDialog(SyncJob job, bool skipPreview = false) : base(L.T($"Synchronizacja: {job.Name}"), 1000)
    {
        _job = job;
        _skipPreview = skipPreview;
        SizeToContent = SizeToContent.Height;
        // Okno nie blokuje programu (otwierane przez Show), więc ma własny przycisk na pasku zadań.
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _title = Steady.Line(Label(L.T("Analiza folderów…"), size: 15));
        _title.FontWeight = FontWeights.SemiBold;
        _where.Margin = new Thickness(0, 4, 0, 8);
        _where.Show(Folders());
        if (job.Pairs.Count > 2) _where.ToolTip = string.Join("\n", job.Pairs.Select(p => $"{p.Left} {SyncRunner.PairArrow(job.Mode)} {p.Right}"));
        _explain = Steady.Lines(Label("", secondary: true), 3);
        _explain.TextAlignment = TextAlignment.Center;
        _explain.VerticalAlignment = VerticalAlignment.Center;
        _explain.Margin = new Thickness(80, 0, 80, 0);
        _errorsBox = Card(_errors, new Thickness(12, 8, 12, 8));
        _preview = new Controls.SyncPreviewPanel(job.Versioning);
        _content = new Variants(_explain, _progress, _preview, _errorsBox) { Height = job.IsFolders ? 484 : 230, Margin = new Thickness(0, 10, 0, 0) };
        Status.Clear();

        _primary = Primary(L.T("Synchronizuj"), Run);
        _report = Button(L.T("Pokaż raport"), () =>
        {
            if (Result == null) return;
            new ReportDialog(L.T($"Raport: {_job.Name}"), SyncReport.Markdown(_job, Result, scheduled: false), _entry?.ReportPath).Show();
        });
        _report.ToolTip = L.T("Podsumowanie i dziennik: co po kolei zrobiono");
        _next = new Variants(_primary, _report);
        _cancel = Steady.Captions(Button(L.T("Przerwij"), () =>
        {
            if (_running) Stop();
            else Close();
        }), L.T("Przerwij"), L.T("Przerywanie…"), L.T("Anuluj"), L.T("Zamknij"));

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20) };
        var head = new DockPanel();
        DockPanel.SetDock(_room, Dock.Right);
        _room.Margin = new Thickness(20, 0, 0, 0);
        _room.VerticalAlignment = VerticalAlignment.Center;
        _room.TextAlignment = TextAlignment.Right;
        head.Children.Add(_room);
        head.Children.Add(_title);
        body.Children.Add(head);
        body.Children.Add(_where);
        body.Children.Add(_barPlace = new Slot(_bar, shown: true));
        body.Children.Add(_content);
        body.Children.Add(Buttons(_next, _cancel));
        SetBody(body);
        Working(job.IsFolders ? L.T("Analiza folderów…") : L.T("Kopia…"));

        Loaded += async (_, _) =>
        {
            // Kolejka nie pyta, a folder zakładamy przed poleceniem „przed”.
            if (!AutoCloseOnSuccess) BackupFolder.Offer(this, _job);
            await AnalyzeAsync();
        };
        Closing += (_, e) =>
        {
            if (_running)
            {
                e.Cancel = true; // najpierw przerwij, okno zamknie się po zatrzymaniu
                Stop();
            }
        };
        Closed += (_, _) =>
        {
            _progress.Stop();
            RunAfterDetached("cancelled"); // zamknięte bez wykonania (podgląd anulowany, błąd analizy)
            ReleaseLock();
            UpdateBusy();
            Finish(success: false);
        };
    }

    /// <summary>Skąd i dokąd, w dwóch liniach. Przy kilku parach dwie pierwsze, a reszta w dymku.</summary>
    string Folders()
    {
        if (!_job.IsFolders) return $"{SyncBackups.KindName(_job.Kind)}\n{SyncBackups.Describe(_job)}";
        var pairs = _job.Pairs;
        if (pairs.Count == 1)
            return SyncRunner.PairArrow(_job.Mode) != "→" ? L.T($"Lewa:   {pairs[0].Left}\nPrawa: {pairs[0].Right}") : L.T($"Z:   {pairs[0].Left}\nDo: {pairs[0].Right}");
        var lines = pairs.Take(2).Select(p => $"{p.Left} {SyncRunner.PairArrow(_job.Mode)} {p.Right}").ToList();
        if (pairs.Count > 2) lines[1] += L.T($"   (i jeszcze par: {pairs.Count - 2})");
        return string.Join("\n", lines);
    }

    /// <summary>Etap bez własnego widoku (analiza, polecenie, kopia): tytuł, pasek i jedno zdanie o tym, co się dzieje.</summary>
    void Working(string title)
    {
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _title.Text = title;
        _bar.IsIndeterminate = true;
        _barPlace.Shown = true;
        _explain.Text = !_job.IsFolders ? L.T("Program robi kopię. Możesz w tym czasie dalej pracować, także w głównym oknie programu.")
            : _skipPreview ? L.T("Program porównuje foldery po obu stronach, a potem od razu zacznie synchronizację.")
            : L.T("Program porównuje foldery po obu stronach. Niczego jeszcze nie zmienia: najpierw pokaże listę zmian.");
        _content.Show(_explain);
        ShowRoom(false);
        _next.Show(null);
        Status.Clear();
    }

    /// <summary>Przerwanie na życzenie: bieżący plik albo polecenie jeszcze się kończy, więc widać, że program to robi.</summary>
    void Stop()
    {
        _cts.Cancel();
        _cancel.Content = L.T("Przerywanie…");
        _cancel.IsEnabled = false;
    }

    async void Override()
    {
        if (_plan == null) return;
        var why = new List<string>();
        if (_plan.Pairs.Any(p => p.Overridable && p.Block == SyncBlock.EmptySide))
            why.Add(L.T("Zabezpieczenie zatrzymało synchronizację, bo jedna strona jest pusta. Tak bywa przy odłączonym dysku - wtedy synchronizacja usunęłaby wszystko po drugiej stronie (do Kosza)."));
        if (_plan.Pairs.Any(p => p.Overridable && p.Block == SyncBlock.TargetIdentity))
            why.Add(L.T("Zabezpieczenie zatrzymało synchronizację, bo folder celu nie wygląda na zapamiętany cel (brak znacznika, inny dysk albo brak folderu). Tak bywa, gdy dysk nie jest podłączony albo zamontowany - wtedy kopia trafiłaby na dysk systemowy. Jeśli to właściwy folder (np. nowy dysk kopii), po udanej synchronizacji zostanie zapamiętany jako cel."));
        if (ChoiceDialog.Ask(this, L.T("Synchronizuj mimo to"),
                string.Join("\n\n", why) + "\n\n" + L.T("Kontynuować, bo to zamierzone? Przed wykonaniem zobaczysz listę zmian."),
                L.T("Kontynuuj"), L.T("Anuluj")) != 0)
            return;
        _overrides = _plan.Overrides(_overrides);
        await ReanalyzeAsync();
    }

    /// <summary>„Usuń mimo to”: zmiany par wstrzymanych limitem usuwania wracają do planu (bez ponownej analizy).</summary>
    async void DeleteAnyway()
    {
        if (_plan == null || _running) return;
        var held = _plan.Pairs.Where(p => p.Fatal != null && p.Block == SyncBlock.DeleteThreshold).ToList();
        int del = held.Sum(p => p.DeleteFiles), total = held.Sum(p => p.TargetFiles);
        if (ChoiceDialog.Ask(this, L.T("Usuń mimo to"),
                L.T($"Synchronizacja usunie {del} z {total} plików w celu ({100.0 * del / Math.Max(1, total):0.#}%), a limit zadania to {_job.MaxDeletePercent}%. Tak bywa, gdy pliki w źródle zostały usunięte przez pomyłkę albo zaszyfrowane.")
                + "\n\n" + (_job.Versioning ? L.T("Usunięte pliki trafią do folderu wersji.") : L.T("Usunięte pliki trafią do Kosza."))
                + " " + L.T("Pokazać listę zmian razem z usunięciami? Synchronizacja zacznie się dopiero po „Synchronizuj”."),
                L.T("Usuń mimo to"), L.T("Anuluj")) != 0)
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

    void SetRunning(bool running)
    {
        _running = running;
        _cancel.IsEnabled = true;
        if (running) _cancel.Content = L.T("Przerwij");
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
        if (_running) Stop();
        else Close(); // podgląd: zamknięcie uruchamia „po”
    }

    void ReleaseLock()
    {
        _lock?.Dispose();
        _lock = null;
    }

    /// <summary>Od nowa w tym samym oknie: pominięte zabezpieczenie, podłączony dysk, zainstalowany program. Zawsze z listą zmian przed wykonaniem.</summary>
    async Task ReanalyzeAsync()
    {
        _skipPreview = false;
        _again = true;
        _cancel.IsDefault = false;
        if (_cts.IsCancellationRequested) _cts = new CancellationTokenSource();
        if (_hooks.RestartIfAfterRan()) _hookLog.Clear(); // kolejka uruchomiła już „po”: od nowa z „przed”
        _where.Show(Folders());
        Working(_job.IsFolders ? L.T("Analiza folderów…") : L.T("Kopia…"));
        ReleaseLock();
        await AnalyzeAsync();
    }

    async Task AnalyzeAsync()
    {
        _lock = SyncRunner.TryLock(_job);
        if (_lock == null)
        {
            Done(L.T("To zadanie już trwa (np. uruchomione z harmonogramu)."), []);
            Status.Warn(L.T("Poczekaj, aż tamto uruchomienie się skończy, i spróbuj ponownie."), Retry);
            return;
        }
        if (_hooks.NeedsBefore && _job.Before is { IsSet: true } before)
        {
            SetRunning(true);
            _title.Text = L.T("Polecenie przed synchronizacją…");
            _where.Show(before.Program);
            var held = await Task.Run(() => SyncHooks.RunBefore(_job, _hookLog, _cts.Token));
            SetRunning(false);
            _where.Show(Folders());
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
            _title.Text = L.T("Analiza folderów…");
            var started = System.Diagnostics.Stopwatch.StartNew();
            var last = SyncRunner.LoadScanStats(_job);
            var scan = new Progress<SyncScanProgress>(p =>
            {
                if (!_running || _cts.IsCancellationRequested) return;
                var est = SyncRunner.ScanEstimate(last, p.TotalFiles, started.Elapsed);
                _title.Text = L.T($"Analiza folderów… {SyncSpeedMeter.Clock(started.Elapsed)}")
                    + (est is { } e ? $" · {e.Fraction:P0}" + (e.Remaining is { } r ? L.T($" · zostało ok. {SyncSpeedMeter.Clock(r)}") : "") : "")
                    + (p.Pairs > 1 ? L.T($" (para {p.Pair} z {p.Pairs})") : "");
                if (est is { } e2)
                {
                    _bar.IsIndeterminate = false;
                    _bar.Value = e2.Fraction * 1000;
                }
                _where.Show(L.T($"Lewa: {p.LeftFiles:N0} plików, {Fmt.Size(p.LeftBytes)}    Prawa: {p.RightFiles:N0} plików, {Fmt.Size(p.RightBytes)}\n{p.Current}"));
            });
            // Kolejka (bez podglądu) działa jak harmonogram: brakującego folderu celu nie tworzy.
            var options = new SyncPlanOptions(Interactive: !_skipPreview, _overrides);
            _plan = await Task.Run(() => SyncEngine.Plan(_job, options, _cts.Token, scan));
            SyncRunner.SaveScanStats(_job, _plan);
            if (_releaseDeletes)
            {
                _releaseDeletes = false;
                _plan.ReleaseDeleteLimit();
            }
            _where.Show(Folders());
            _rooms = await Task.Run(() => SyncRoom.Of(_plan));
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
            RunAfterDetached("errors");
            Done(L.T("Analiza się nie udała"), [ex.Message]);
            return;
        }
        SetRunning(false);
        ShowPreview();
        if (!_plan.HasChanges && !_plan.Fatals.Any())
        {
            await RecordUpToDateAsync();
            if (_skipPreview) Finish(success: Result?.Ok == true);
        }
        else if (_skipPreview && !_plan.Fatals.Any()) Run();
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
        try { result = await Task.Run(() => SyncEngine.Execute(plan, new WindowsSyncTrash(), null, CancellationToken.None)); }
        catch (Exception ex)
        {
            result = new SyncResult();
            result.Errors.Add(ex.Message);
        }
        await AfterHookAsync(result);
        SetRunning(false);
        _cancel.Content = L.T("Zamknij");
        Result = result;
        _entry = SyncRunner.Record(_job, result, scheduled: false);
        if (!result.Ok)
        {
            // Foldery są takie same, ale nie udało się np. polecenie „po”: bez tego okno mówiło, że wszystko gra.
            Done(result.Headline(), result.Errors);
            return;
        }
        ReleaseLock(); // skończone: otwarte okno z wynikiem nie może blokować harmonogramu
        _again = false;
        _title.Text = SyncPreview.IdleTitle(plan);
        _next.Show(_report);
        AfterSuccess(result);
    }

    /// <summary>
    /// Po udanej synchronizacji: pytanie o oznaczenie folderów celu (raz na zadanie, tylko z podglądem) albo ciche
    /// oznaczenie, gdy użytkownik już się zgodził; po świadomie pominiętym zabezpieczeniu - nowy znacznik.
    /// </summary>
    void AfterSuccess(SyncResult result)
    {
        if (!result.Ok) return;
        bool? consent = null;
        if (!_skipPreview && SyncTargets.ShouldAsk(_job))
        {
            var roots = SyncTargets.Unmarked(_job).Select(u => u.Root).ToList();
            consent = ChoiceDialog.Ask(this, L.T("Pilnować folderu docelowego?"), SyncRunner.MarkQuestion(roots), L.T("Pilnuj"), L.T("Nie, nie pytaj więcej"), L.T("Nie teraz")) switch
            {
                0 => true,
                1 => false,
                _ => null,
            };
            if (consent == null) SyncTargets.Postpone(_job);
        }
        if (!SyncTargets.AfterRun(_job, consent, out var errors)) return;
        JobChanged?.Invoke();
        if (errors.Count > 0)
            MessageBox.Show(this, L.T("Nie udało się zapisać znacznika celu:\n") + string.Join("\n", errors), L.T("Znacznik celu"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void ShowPreview()
    {
        var plan = _plan!;
        _barPlace.Shown = false;
        // Pominięta para (zabezpieczenie) to nie „zsynchronizowane” - tytuł musi to mówić wprost.
        int skipped = plan.Pairs.Count(p => p.Fatal != null);
        _title.Text = skipped > 0
            ? (skipped == plan.Pairs.Count ? L.T("Wstrzymano - nic nie zostanie zrobione") : L.T($"Wstrzymano {skipped} z {plan.Pairs.Count} par folderów"))
            : plan.HasChanges ? L.T("Podgląd zmian") : SyncPreview.IdleTitle(plan);
        ShowRoom(true);
        if (skipped > 0) _title.Foreground = AlertBrush;
        else _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        // Ostrzeżenia (wstrzymane pary, konflikty, błędy odczytu, pliki bez Kosza), kafelki z liczbami i lista zmian.
        _preview.Show(plan, RecycleBinReader.ForPreview());
        _content.Show(_preview);
        if (skipped > 0) ShowHeld(plan);
        else if (plan.HasChanges) Status.Info(L.T("To tylko podgląd, nic się jeszcze nie zmieniło. Sprawdź listę i kliknij „Synchronizuj” albo „Anuluj”."));
        else Status.Clear();

        _next.Show(plan.HasChanges ? _primary : null);
        _cancel.Content = plan.HasChanges ? L.T("Anuluj") : L.T("Zamknij");
        if (plan.HasChanges) _primary.Focus();
    }

    /// <summary>Najciaśniejszy dysk; pozostałe w dymku.</summary>
    void ShowRoom(bool shown)
    {
        shown &= _rooms.Count > 0;
        _room.Text = shown ? _rooms[0].Text : "";
        if (_rooms.Any(r => r.Short)) _room.Foreground = Look.Error;
        else _room.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _room.ToolTip = !shown ? null : string.Join("\n", _rooms.Select(r => $"{r.Folder}: {r.Text}"));
    }

    /// <summary>Wstrzymane pary: powód stoi w podsumowaniu, tu jest to, co można z nim zrobić.</summary>
    void ShowHeld(SyncPlan plan)
    {
        var ways = new List<(string, Action)>();
        if (plan.CanOverride) ways.Add((L.T("Synchronizuj mimo to"), Override));
        if (plan.DeleteLimitHit) ways.Add((L.T("Usuń mimo to"), DeleteAnyway));
        bool safety = ways.Count > 0;
        ways.Add(Retry);
        Status.Warn(safety
            ? L.T("Program wstrzymał synchronizację, żeby nie stracić plików. Kontynuuj tylko wtedy, gdy opisana wyżej sytuacja jest zamierzona.")
            : L.T("Usuń powód opisany wyżej, na przykład podłącz dysk, i spróbuj ponownie."), [.. ways]);
    }

    (string, Action) Retry => (L.T("Spróbuj ponownie"), () => _ = ReanalyzeAsync());

    async void Run()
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
        _next.Show(null);
        Status.Clear();
        _progress.Start();
        _content.Show(_progress);
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _title.Text = L.T("Synchronizacja…");
        ShowRoom(false);

        var progress = new LatestProgress<SyncProgress>(p =>
        {
            if (!_running) return;
            double frac = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.ItemsTotal > 0 ? (double)p.ItemsDone / p.ItemsTotal : 0;
            _title.Text = L.T($"Synchronizacja… {Math.Clamp(frac, 0, 1):P0}");
            _progress.Report(p);
            _where.Show(p.Describe()); // skąd i dokąd
        });

        SyncResult result;
        try
        {
            var plan = _plan;
            result = await Task.Run(() => SyncEngine.Execute(plan, new WindowsSyncTrash(), progress, _cts.Token));
        }
        catch (Exception ex)
        {
            result = new SyncResult();
            result.Errors.Add(ex.Message);
        }
        await AfterHookAsync(result);
        SetRunning(false);
        Result = result;
        _progress.Finish(result);
        _entry = SyncRunner.Record(_job, result, scheduled: false);
        Done(result.Headline(), result.Errors);
        AfterSuccess(result);
    }

    /// <summary>Opis postępu kopii, a pasek pokazuje ten sam procent, co napis. Bez procentu jeździ w kółko.</summary>
    void ShowBackupProgress(string text)
    {
        if (!_running) return;
        _where.Show($"{SyncBackups.KindName(_job.Kind)}\n{text}");
        var done = SyncBackups.Fraction(text);
        _bar.IsIndeterminate = done == null;
        _bar.Value = (done ?? 0) * 1000;
    }

    /// <summary>E7: kopia innego rodzaju - bez podglądu, z postępem w opisie i raportem po zakończeniu.</summary>
    async Task RunBackupAsync()
    {
        SetRunning(true);
        _title.Text = L.T("Kopia…");
        var progress = new Progress<string>(ShowBackupProgress);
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
            _where.Show(after.Program);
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

    void Done(string title, IReadOnlyList<string> errors)
    {
        ReleaseLock(); // skończone: otwarte okno z wynikiem nie może blokować harmonogramu
        _again = false;
        bool ok = errors.Count == 0 && Result is { Cancelled: false };
        ShowRoom(false);
        _title.Text = title;
        if (!ok) _title.Foreground = AlertBrush;
        _where.Show(Folders()); // czas i prędkości pokazuje panel postępu
        _barPlace.Shown = false;
        if (errors.Count > 0)
        {
            var missing = Result?.MissingProgram;
            _errors.Show(errors);
            _content.Show(_errorsBox);
            if (missing == null) Status.Error(L.T("Popraw to, co jest na liście, i spróbuj ponownie. To, co już się udało, zostaje."), Retry);
            else
            {
                var ways = new List<(string, Action)>();
                if (SystemPackages.InstallHint(missing) is { } command)
                    ways.Add((L.T("Kopiuj polecenie"), () => ShareUi.CopyText(command, L.T("Skopiowano polecenie. Wklej je w terminalu."))));
                ways.Add(Retry);
                Status.Error(L.T("Kopia nie ruszyła, bo brakuje programu. Zainstaluj go, a potem kliknij „Spróbuj ponownie”."), [.. ways]);
            }
        }
        else if (Result?.Cancelled == true)
        {
            if (_content.Current != _progress) _explain.Text = "";
            Status.Warn(_job.IsFolders ? L.T("Synchronizacja została przerwana. To, co już skopiowano, zostaje, a następne uruchomienie dokończy resztę.")
                : L.T("Kopia została przerwana i jest niepełna. Uruchom ją jeszcze raz, żeby powstała cała."), Retry);
        }
        else if (ok && !_job.IsFolders)
        {
            _explain.Text = L.T("Kopia jest gotowa. Co do niej trafiło, pokazuje raport.");
            Status.Clear();
        }
        else
        {
            if (_content.Current != _progress) _explain.Text = "";
            Status.Clear();
        }
        _next.Show(Result != null ? _report : null);
        _cancel.Content = L.T("Zamknij");
        _cancel.IsDefault = true;
        _cancel.Focus();
        Finish(success: ok);
    }
}
