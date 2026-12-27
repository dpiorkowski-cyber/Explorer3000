using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
    readonly TextBlock _info;
    readonly ProgressBar _bar = new() { Height = 6, Margin = new Thickness(0, 10, 0, 0) };
    readonly ListBox _list = new() { MaxHeight = 320, Margin = new Thickness(0, 12, 0, 0), FontFamily = new FontFamily("Consolas"), FontSize = 12, Visibility = Visibility.Collapsed };
    readonly Button _primary = new() { MinWidth = 130, IsDefault = true, Visibility = Visibility.Collapsed };
    readonly Button _cancel = new() { Content = L.T("Anuluj"), MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
    readonly Button _report = new() { Content = L.T("Pokaż raport"), MinWidth = 120, Visibility = Visibility.Collapsed, ToolTip = L.T("Podsumowanie i dziennik: co po kolei zrobiono") };
    readonly Button _override = new()
    {
        Content = L.T("Synchronizuj mimo to"),
        MinWidth = 130,
        Margin = new Thickness(0, 0, 8, 0),
        Visibility = Visibility.Collapsed,
        ToolTip = L.T("Pusta strona albo inny folder celu jest zamierzony - przeanalizuj jeszcze raz bez tego zabezpieczenia"),
    };
    readonly Button _deleteAnyway = new()
    {
        Content = L.T("Usuń mimo to"),
        MinWidth = 120,
        Margin = new Thickness(0, 0, 8, 0),
        Visibility = Visibility.Collapsed,
        ToolTip = L.T("Usunięcia są zamierzone - pokaż listę zmian razem z nimi"),
    };
    static readonly Brush AlertBrush = Look.Alert;
    readonly Controls.SyncProgressPanel _progress = new() { Visibility = Visibility.Collapsed };
    readonly Controls.SyncPreviewPanel _preview = new() { Visibility = Visibility.Collapsed };
    readonly CancellationTokenSource _cts = new();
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
    public bool IsDone => _finished && !_running;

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

    public SyncRunDialog(SyncJob job, bool skipPreview = false) : base(L.T($"Synchronizacja: {job.Name}"), 980)
    {
        _job = job;
        _skipPreview = skipPreview;
        SizeToContent = SizeToContent.Height;
        // Okno nie blokuje programu (otwierane przez Show), więc ma własny przycisk na pasku zadań.
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _title = Label(L.T("Analiza folderów…"));
        _title.FontWeight = FontWeights.SemiBold;
        _title.FontSize = 15;
        _info = Label(job.IsFolders ? SyncRunner.PairsText(job)
            : $"{SyncBackups.KindName(job.Kind)}: {SyncBackups.Describe(job)}", secondary: true, size: 13);
        _info.Margin = new Thickness(0, 6, 0, 0);
        _bar.IsIndeterminate = true;

        _primary.SetResourceReference(BackgroundProperty, "E3AccentBrush");
        _primary.Foreground = Look.OnAccent;
        _primary.Click += (_, _) => Primary();
        _cancel.Click += (_, _) =>
        {
            if (_running) _cts.Cancel();
            else Close();
        };

        _override.Click += async (_, _) =>
        {
            if (_plan == null) return;
            var why = new List<string>();
            if (_plan.Pairs.Any(p => p.Overridable && p.Block == SyncBlock.EmptySide))
                why.Add(L.T("Zabezpieczenie zatrzymało synchronizację, bo jedna strona jest pusta. Tak bywa przy odłączonym dysku - wtedy synchronizacja usunęłaby wszystko po drugiej stronie (do Kosza)."));
            if (_plan.Pairs.Any(p => p.Overridable && p.Block == SyncBlock.TargetIdentity))
                why.Add(L.T("Zabezpieczenie zatrzymało synchronizację, bo folder celu nie wygląda na zapamiętany cel (brak znacznika, inny dysk albo brak folderu). Tak bywa, gdy dysk nie jest podłączony albo zamontowany - wtedy kopia trafiłaby na dysk systemowy. Jeśli to właściwy folder (np. nowy dysk kopii), po udanej synchronizacji zostanie zapamiętany jako cel."));
            if (MessageBox.Show(this,
                    string.Join("\n\n", why) + "\n\n" + L.T("Kontynuować, bo to zamierzone? Przed wykonaniem zobaczysz listę zmian."),
                    L.T("Synchronizuj mimo to"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            _overrides = _plan.Overrides(_overrides);
            await ReanalyzeAsync();
        };

        // „Usuń mimo to”: zmiany par wstrzymanych limitem usuwania wracają do planu (bez ponownej analizy).
        _deleteAnyway.Click += async (_, _) =>
        {
            if (_plan == null || _running) return;
            var held = _plan.Pairs.Where(p => p.Fatal != null && p.Block == SyncBlock.DeleteThreshold).ToList();
            int del = held.Sum(p => p.DeleteFiles), total = held.Sum(p => p.TargetFiles);
            if (MessageBox.Show(this,
                    L.T($"Synchronizacja usunie {del} z {total} plików w celu ({100.0 * del / Math.Max(1, total):0.#}%), a limit zadania to {_job.MaxDeletePercent}%. Tak bywa, gdy pliki w źródle zostały usunięte przez pomyłkę albo zaszyfrowane.")
                    + "\n\n" + (_job.Versioning ? L.T("Usunięte pliki trafią do folderu wersji.") : L.T("Usunięte pliki trafią do Kosza."))
                    + " " + L.T("Pokazać listę zmian razem z usunięciami? Synchronizacja zacznie się dopiero po „Synchronizuj”."),
                    L.T("Usuń mimo to"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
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
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        _report.Click += (_, _) =>
        {
            if (Result == null) return;
            new ReportDialog(L.T($"Raport: {_job.Name}"), SyncReport.Markdown(_job, Result, scheduled: false), _entry?.ReportPath).Show();
        };
        buttons.Children.Add(_report);
        buttons.Children.Add(_override);
        buttons.Children.Add(_deleteAnyway);
        buttons.Children.Add(_primary);
        buttons.Children.Add(_cancel);

        // Podgląd zmian, potem postęp i wynik.
        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 20), MinHeight = job.IsFolders ? 540 : 330 };
        body.Children.Add(_title);
        body.Children.Add(_info);
        body.Children.Add(_bar);
        body.Children.Add(_progress);
        body.Children.Add(_preview);
        body.Children.Add(_list);
        body.Children.Add(buttons);
        SetBody(body);

        // Długi komunikat zawija się zamiast wychodzić poza okno.
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        var line = new FrameworkElementFactory(typeof(TextBlock));
        line.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        line.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        _list.ItemTemplate = new DataTemplate { VisualTree = line };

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
                _cts.Cancel();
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

    /// <summary>Ponowna analiza po świadomym pominięciu zabezpieczenia - zawsze z listą zmian przed wykonaniem.</summary>
    async Task ReanalyzeAsync()
    {
        _skipPreview = false;
        if (_hooks.RestartIfAfterRan()) _hookLog.Clear(); // kolejka uruchomiła już „po”: od nowa z „przed”
        _primary.Visibility = Visibility.Collapsed;
        _override.Visibility = Visibility.Collapsed;
        _deleteAnyway.Visibility = Visibility.Collapsed;
        _title.ClearValue(TextBlock.ForegroundProperty);
        _title.Text = L.T("Analiza folderów…");
        _list.Visibility = Visibility.Collapsed;
        _preview.Visibility = Visibility.Collapsed;
        _bar.Visibility = Visibility.Visible;
        _bar.IsIndeterminate = true;
        ReleaseLock();
        await AnalyzeAsync();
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
                    _bar.Maximum = 1000;
                    _bar.Value = e2.Fraction * 1000;
                }
                _info.Text = L.T($"Lewa: {p.LeftFiles:N0} plików, {Fmt.Size(p.LeftBytes)}    Prawa: {p.RightFiles:N0} plików, {Fmt.Size(p.RightBytes)}\n{p.Current}");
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
            RunAfterDetached("errors");
            Done(L.T("Analiza się nie udała"), new[] { ex.Message });
            return;
        }
        SetRunning(false);
        _cancel.Content = L.T("Anuluj");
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
        try { result = await Task.Run(() => SyncEngine.Execute(plan, new WindowsSyncTrash(), null, CancellationToken.None)); }
        catch (Exception ex)
        {
            result = new SyncResult();
            result.Errors.Add(ex.Message);
        }
        await AfterHookAsync(result);
        SetRunning(false);
        Result = result;
        _entry = SyncRunner.Record(_job, result, scheduled: false);
        ReleaseLock(); // skończone: otwarte okno z wynikiem nie może blokować harmonogramu
        _report.Visibility = Visibility.Visible;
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
            consent = MessageBox.Show(this, SyncRunner.MarkQuestion(roots) + "\n\n" + L.T("Tak - oznacz.  Nie - nie pytaj więcej.  Anuluj - nie teraz (zapytaj po ponownym uruchomieniu programu)."),
                L.T("Oznaczyć folder celu?"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
            {
                MessageBoxResult.Yes => true,
                MessageBoxResult.No => false,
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
        _bar.IsIndeterminate = false;
        _bar.Value = 0;
        _bar.Visibility = Visibility.Collapsed;

        var parts = new List<string>();
        if (plan.Copies > 0) parts.Add(L.T($"skopiuje {plan.Copies}"));
        if (plan.Overwrites > 0) parts.Add(L.T($"zaktualizuje {plan.Overwrites}"));
        // Kosz wyłączony albo za mały na plik: Windows usunie na stałe - nie piszemy wtedy „do Kosza”.
        var bins = RecycleBinReader.ForPreview();
        int gone = SyncRecycleCheck.Find(plan, bins).Count(g => g.Action.IsDelete);
        if (plan.Deletes > 0)
            parts.Add(plan.Job.Versioning ? L.T($"usunie {plan.Deletes} (do folderu wersji)")
                : gone == 0 ? L.T($"usunie {plan.Deletes} (do Kosza)")
                : gone < plan.Deletes ? L.T($"usunie {plan.Deletes} (część na stałe)")
                : L.T($"usunie {plan.Deletes} (na stałe)"));
        if (plan.CreatedDirs > 0) parts.Add(L.T($"utworzy folderów {plan.CreatedDirs}"));
        if (plan.CopyBytes > 0) parts.Add(Fmt.Size(plan.CopyBytes));
        // Pominięta para (zabezpieczenie) to nie „zsynchronizowane” - tytuł musi to mówić wprost.
        int skipped = plan.Pairs.Count(p => p.Fatal != null);
        _title.Text = skipped > 0
            ? (skipped == plan.Pairs.Count ? L.T("Wstrzymano - nic nie zostanie zrobione") : L.T($"Wstrzymano {skipped} z {plan.Pairs.Count} par folderów"))
              + (plan.HasChanges ? L.T($". Pozostałe: {string.Join(", ", parts)}") : "")
            : plan.HasChanges ? L.T($"Zmiany: {string.Join(", ", parts)}") : SyncPreview.IdleTitle(plan);
        if (skipped > 0) _title.Foreground = AlertBrush;
        else _title.ClearValue(TextBlock.ForegroundProperty);
        _override.Visibility = plan.CanOverride ? Visibility.Visible : Visibility.Collapsed;
        _deleteAnyway.Visibility = plan.DeleteLimitHit ? Visibility.Visible : Visibility.Collapsed;

        // Podsumowanie po ludzku (z wstrzymanymi parami, konfliktami i błędami odczytu), filtr i lista zmian.
        _list.Visibility = Visibility.Collapsed;
        _preview.Show(plan, bins);
        _preview.Visibility = Visibility.Visible;

        if (plan.HasChanges)
        {
            _primary.Content = L.T("Synchronizuj");
            _primary.Visibility = Visibility.Visible;
            _primary.Focus();
        }
        else
        {
            _cancel.Content = L.T("Zamknij");
        }
    }

    async void Primary()
    {
        if (_plan == null || _running) return;
        if (_primary.Content as string == L.T("Zamknij")) // tekst przycisku w języku interfejsu
        {
            Close();
            return;
        }
        if (_hooks.RestartIfAfterRan())
        {
            // Kolejka wstrzymała część par i uruchomiła już „po”: reszta też idzie od nowa z „przed”.
            _hookLog.Clear();
            await ReanalyzeAsync();
            return;
        }

        SetRunning(true);
        _primary.Visibility = Visibility.Collapsed;
        _override.Visibility = Visibility.Collapsed;
        _deleteAnyway.Visibility = Visibility.Collapsed;
        _cancel.Content = L.T("Przerwij");
        _list.Visibility = Visibility.Collapsed;
        _preview.Visibility = Visibility.Collapsed;
        _bar.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        _progress.Start();
        Look.TwoLines(_info, on: true);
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

    /// <summary>E7: kopia innego rodzaju - bez podglądu, z postępem w opisie i raportem po zakończeniu.</summary>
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
        if (_progress.Visibility == Visibility.Visible) Look.TwoLines(_info, on: false);
        _info.Text = ""; // czas i prędkości pokazuje panel postępu
        _bar.Visibility = Visibility.Collapsed;
        _list.Items.Clear();
        foreach (var e in errors?.Take(1000) ?? Enumerable.Empty<string>()) _list.Items.Add(SystemMessages.Explain(e));
        _list.Visibility = _list.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _primary.Visibility = Visibility.Collapsed;
        _override.Visibility = Visibility.Collapsed;
        _deleteAnyway.Visibility = Visibility.Collapsed;
        _report.Visibility = Result != null ? Visibility.Visible : Visibility.Collapsed;
        _cancel.Content = L.T("Zamknij");
        _cancel.IsDefault = true;
        _cancel.Focus();
        Finish(success: Result is { Ok: true, Cancelled: false } && _list.Items.Count == 0);
    }
}
