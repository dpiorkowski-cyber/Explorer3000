using Avalonia.Threading;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sync;

namespace Explorer3000.Linux.Services;

/// <summary>Ile z trwających operacji da się dokończyć po ponownym uruchomieniu programu.</summary>
public enum Resumable { None, Some, All }

/// <summary>Kopiowanie i przenoszenie: pytania, kolejka, dziennik do dokończenia po przerwaniu i wiersz w oknie operacji.</summary>
public sealed partial class Ops
{
    readonly OperationQueue _queue = new();
    readonly List<Task> _working = new();
    OperationsPanel? _panel;

    OperationsPanel Panel => _panel ??= new OperationsPanel(_w, _queue);

    /// <summary>Opisy operacji, które czytają albo zapisują dysk z tymi folderami (także czekających i wstrzymanych).</summary>
    public async Task<List<string>> WorkingOnAsync(IReadOnlyList<string> folders)
    {
        if (!_queue.Items.Any(o => !o.Quick)) return [];
        var disks = await Task.Run(() => PhysicalDisks.Limiting(folders));
        return _queue.Items.Where(o => !o.Quick && o.Disks.Overlaps(disks)).Select(o => o.Title).ToList();
    }

    public void ShowOperations() => Panel.Show();

    static string Noun(bool isMove) => TransferWords.Noun(TransferWords.Of(isMove));

    /// <summary>Co jedna operacja wie o sobie, od pytań o konflikty do podsumowania.</summary>
    /// <param name="Before">To, co zrobiono przed przerwaniem (operacja dokańczana).</param>
    /// <param name="Previous">Cofnięcie poprzedniej, nieudanej próby: zastępuje je wspólne.</param>
    sealed record Run(TransferPlan Plan, IReadOnlyList<string> Sources, string What, CancellationTokenSource Abort,
        UnfinishedTransfer? Before = null, UndoEntry? Previous = null)
    {
        /// <summary>Co zlecił użytkownik, gdy to nie zwykłe kopiowanie ani przenoszenie.</summary>
        public TransferKind Kind { get; init; } = TransferWords.Of(Plan.IsMove);
        /// <summary>Elementy z archiwum: ta operacja kończy wiersz zaczęty przy wypakowaniu.</summary>
        public ArchiveUi.Extracted? Extracted { get; init; }
        /// <summary>Nazwa celu do pokazania, gdy sama nazwa folderu nic nie mówi.</summary>
        public string? Place { get; init; }
        /// <summary>Dostaje wynik, zanim powstanie podsumowanie.</summary>
        public Action<TransferResult>? Done { get; init; }
        /// <summary>Gotowa kopia staje na miejscu tego pliku, a on idzie do kosza (<see cref="FileVersions.PutInPlace"/>).</summary>
        public string? InPlaceOf { get; init; }
    }

    /// <returns>True, gdy wszystko zostało przeniesione albo skopiowane (nic nie pominięto, nie przerwano, bez błędów).</returns>
    public async Task<bool> TransferAsync(IReadOnlyList<string> sources, string targetDir, bool isMove, bool temporarySource = false, ArchiveUi.Extracted? extracted = null)
    {
        if (sources.Count == 0) return true;
        // Archiwa są tylko do odczytu (decyzja D1): do archiwum nic nie trafia, z archiwum tylko kopia (wypakowanie
        // do folderu roboczego, potem droga zwykłej operacji: konflikty, postęp i Cofnij).
        if (Archives.IsInside(targetDir))
        {
            Warn(ArchiveReadOnlyText);
            return false;
        }
        var fromArchive = sources.Where(Archives.IsEntry).ToList();
        if (fromArchive.Count > 0)
        {
            // Mieszana partia: elementy z dysku idą zwykłą drogą, wypakowanie dotyczy tylko tych z archiwum.
            bool rest = fromArchive.Count == sources.Count || await TransferAsync(sources.Where(s => !Archives.IsEntry(s)).ToList(), targetDir, isMove);
            if (await ArchiveUi.ExtractToTempAsync(fromArchive, targetDir) is not { } unpacked) return false;
            // Folderu roboczego po operacji nie ma, a Cofnij ma działać.
            try { return await TransferAsync(unpacked.Paths, targetDir, isMove: false, temporarySource: true, unpacked) && rest; }
            finally
            {
                if (!unpacked.Row.IsFinished) Panel.Remove(unpacked.Row); // zrezygnowano przy pytaniu o konflikty
                await Task.Run(() => ArchiveUi.TryDelete(unpacked.Temp));
            }
        }
        if (RemoteTransfer.Involves(sources, targetDir)) return await TransferRemoteAsync(sources, targetDir, isMove, extracted);
        if (isMove) sources = PathUtil.TopLevel(sources); // element z przenoszonego folderu idzie razem z nim
        if (!Directory.Exists(targetDir))
        {
            Warn(L.T("Folder docelowy nie istnieje."));
            return false;
        }
        var kind = extracted != null ? TransferKind.Extract : TransferWords.Of(isMove);
        Status(L.T($"{TransferWords.Noun(kind)}: przygotowanie..."));

        // Od tej chwili operacja trwa (przeglądanie dużego drzewa też): zamknięcie programu najpierw zapyta.
        var abort = extracted?.Abort ?? new CancellationTokenSource();
        using var busy = Busy(abort.Cancel);

        TransferPlan plan;
        try
        {
            plan = await Task.Run(() => Transfer.Plan(sources, targetDir, isMove, abort.Token, keepLinks: temporarySource));
            // W przenoszonym folderze jest podłączony dysk albo serwer: przenieść resztę czy nic.
            if (plan.Mounted.Count > 0)
            {
                if (!_w.IsVisible) _w.Show();
                if (!await Dialogs.Confirm(_w, L.T("Podłączony dysk w przenoszonym folderze"), Transfer.MountedQuestion(plan.Mounted),
                        L.T("Przenieś resztę, dysk zostaw"), L.T("Anuluj")) || abort.IsCancellationRequested)
                {
                    Status(L.T("Anulowano"));
                    return false;
                }
                plan = await Task.Run(() => Transfer.Plan(sources, targetDir, isMove, abort.Token, leaveMounted: true));
            }
            plan.TemporarySource = temporarySource;
            plan.TakesSource = extracted is { Beside: true };
        }
        catch (OperationCanceledException)
        {
            Status(L.T("Anulowano"));
            return false;
        }
        catch (Exception ex)
        {
            Status(L.T("Gotowe"));
            Warn(ex.Message);
            return false;
        }
        if (plan.IsEmpty)
        {
            Status(L.T("Nic do zrobienia"));
            return false;
        }
        if (!await AskConflictsAsync(plan, plan.Steps.Where(s => s.IsConflict).ToList(), abort.Token)) return false;

        string what = sources.Count == 1 ? L.T($"„{Path.GetFileName(sources[0].TrimEnd('/'))}”") : Fmt.Count(sources.Count);
        return await RunAsync(new Run(plan, sources, what, abort) { Kind = kind, Extracted = extracted });
    }

    /// <returns>False: anulowano (też wtedy, gdy przerwanie przyszło przy otwartym oknie konfliktów, np. z zamykania programu).</returns>
    async Task<bool> AskConflictsAsync(TransferPlan plan, List<TransferStep> conflicts, CancellationToken abort)
    {
        plan.Trash = Trash.ForReplaced(); // dokańczana operacja: czy z niego korzystać, wie jej dziennik
        if (conflicts.Count == 0) return !abort.IsCancellationRequested || Cancelled();
        // Okno schowane w tle w czasie przygotowań: pytanie o zastąpienie musi się pokazać.
        if (!_w.IsVisible) _w.Show();
        var (room, instant) = await Task.Run(() => (Trash.RoomFor(plan.TargetDir), Transfer.IsInstant(plan)));
        long others = await ConflictTable.OthersAsync(plan, conflicts, TimeSpan.FromMilliseconds(400), abort);
        var table = new ConflictTable(conflicts, plan.Steps.Count, plan.TargetDir, room, App.Config.KeepReplaced, others, instant);
        if (await ConflictDialog.AskAsync(_w, plan, table) && !abort.IsCancellationRequested) return true;
        return Cancelled();
    }

    bool Cancelled()
    {
        Status(L.T("Anulowano"));
        return false;
    }

    /// <summary>
    /// Kiedy pokazać okno operacji (⚙ „Okno postępu kopiowania…”): zawsze, nigdy albo według kryteriów (rozmiar i liczba
    /// plików po policzeniu, a przy wolnym dysku i czekaniu w kolejce po 2 s).
    /// </summary>
    DispatcherTimer ShowWhenSlow(OperationRow row)
    {
        var mode = App.Config.TransferProgress;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(AppConfig.TransferProgressSlowSeconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Panel.ShowFor(row);
        };
        if (mode == TransferProgressMode.Always) Panel.ShowFor(row);
        else if (mode == TransferProgressMode.Criteria) timer.Start();
        return timer;
    }

    /// <summary>Pasek stanu przy jednej operacji mówi o niej, przy kilku, ile ich jest: inaczej opisy migałyby na zmianę.</summary>
    void StatusOf(string text)
    {
        int count = Panel.Rows.Count(r => !r.IsFinished);
        Status(count > 1 ? L.T($"Operacje na plikach: {count}") : text);
    }

    async Task<bool> RunAsync(Run run)
    {
        var (plan, sources, what, abort, before, previous) = run;
        string noun = TransferWords.Noun(run.Kind), targetName = run.Place ?? PathUtil.DisplayName(plan.TargetDir);
        var selection = _w.SelectionIn(plan.TargetDir);
        var row = run.Extracted?.Row ?? Panel.Add(noun, what, targetName, abort);
        var showTimer = ShowWhenSlow(row);
        var progress = new LatestProgress<SyncProgress>(p =>
        {
            if (row.IsFinished) return;
            row.Report(run.Extracted is { } from ? p with { Current = from.Shown(p.Current) } : p);
            Panel.Progressed();
            StatusOf($"{noun}: {p.ItemsDone}/{p.ItemsTotal}");
        });

        TransferResult result;
        TransferJournal? journal = null;
        QueuedOperation? op = null;
        try
        {
            journal = row.Journal = await Task.Run(() => before != null ? before.Continue(plan) : TransferJournal.Start(plan, sources, what));
            var (size, disks, instant) = await Task.Run(() => (Transfer.Measure(plan, abort.Token), Transfer.DisksOf(plan), Transfer.IsInstant(plan)));
            if (!instant && App.Config.TransferProgressMeets(size.Bytes, size.Items)) Panel.ShowFor(row);
            op = _queue.Add(row.Heading, disks, quick: instant || Transfer.IsSmall(size.Bytes, size.Items), abort);
            row.Queued(op);
            if (!op.HasStarted) StatusOf(L.T($"{noun}: czeka, aż skończy się operacja na tym samym dysku"));
            await op.WaitTurnAsync();
            row.Started();
            var work = Task.Factory.StartNew(() =>
            {
                var done = Transfer.Execute(plan, progress, abort.Token, size, op.Checkpoint, journal);
                journal?.Close(done); // od razu tu: przy wyłączaniu komputera wątek okna już nie zdąży
                return done;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _working.Add(work);
            try { result = await work; }
            finally { _working.Remove(work); }
        }
        catch (OperationCanceledException)
        {
            result = new TransferResult(0, 0, new List<string>()) { Cancelled = true };
            journal?.Close(result);
        }
        catch (Exception ex)
        {
            // Bez tego wiersz zostałby na zawsze „w toku”, a następne w kolejce nigdy by nie ruszyły.
            ErrorLog.Write(ex, "operacja na plikach"); // i18n: bez tłumaczenia
            result = new TransferResult(0, 0, new List<string> { ex.Message });
            journal?.Close(result);
        }
        finally
        {
            showTimer.Stop();
            op?.Dispose();
        }

        run.Done?.Invoke(result);
        var steps = before?.StepsWith(result) ?? result.Completed;
        var trashed = new List<TrashItem>();
        if (run.InPlaceOf is { } place && steps is [{ Incomplete: false } copy] && result is { Cancelled: false, Errors.Count: 0 })
        {
            try
            {
                var (step, old) = await Task.Run(() => FileVersions.PutInPlace(copy, place, Trash.MoveToTrash, Trash.Restore));
                steps = [step];
                if (old != null) trashed.Add(old);
            }
            catch (Exception ex)
            {
                result.Errors.Add(L.T($"Obecny plik „{Path.GetFileName(place)}” został na miejscu ({ex.Message}). Wcześniejsza wersja leży obok: {Path.GetFileName(copy.Dest)}"));
            }
        }
        var summary = TransferWords.Summary(run.Kind, result, before != null ? sources.Count : null);
        if (result.Cancelled && journal?.KeepForLater == true)
        {
            // Program się zamyka: cofnięcie i resztę zaproponujemy po ponownym uruchomieniu.
            row.Finish(summary, true, result.Bytes, result.Items, result.Duration, []);
            Panel.Finished(row);
            return false;
        }

        UndoEntry? undo = null;
        if (steps.Count > 0)
        {
            undo = await Task.Run(() => TransferUndo.Of(plan.IsMove, steps, targetName) with { Trashed = trashed, Work = run.Kind });
            if (previous != null) _history.Remove(previous);
            PushUndo(undo);
            var (offer, note) = TransferWords.UndoPromise(plan.IsMove, steps);
            _w.ShowToast($"{summary} → {targetName}", offer ? L.T("Cofnij") : null, offer ? Undo : null);
            summary += note;
        }
        Status(summary);
        _w.RefreshVisiblePanes();
        // Tylko po krótkiej operacji: po długiej użytkownik robi już co innego.
        if (result.Duration < TimeSpan.FromSeconds(5) && !result.Cancelled)
            _w.SelectArrivals(plan.TargetDir, selection, (run.InPlaceOf != null ? steps : result.Completed).Where(s => PathUtil.SamePath(Path.GetDirectoryName(s.Dest), plan.TargetDir)).Select(s => s.Dest).ToList());

        bool ok = result.Errors.Count == 0 && !result.Cancelled;
        bool canRetry = !ok && !result.Cancelled && journal?.FilePath is { } saved && File.Exists(saved);
        if (canRetry) row.Dismissed += () => Forget(journal!.FilePath!);
        row.Finish(summary, ok, result.Bytes, result.Items, result.Duration + (run.Extracted?.Elapsed ?? default), result.Errors, canRetry ? AfterErrors(row, result, journal!.FilePath!, undo ?? previous) : []);
        if (!Panel.Finished(row) && result.Errors.Count > 0) TellErrors(row, L.T($"{noun} zakończone z błędami:"));
        if (result.Left.Count > 0) Warn(Transfer.LeftMountedText(result.Left));
        return ok && result.Skipped == 0 && result.Left.Count == 0;
    }

    // ---------------------------------------------------------- pakowanie i wypakowywanie

    /// <summary>
    /// Praca inna niż kopiowanie w tym samym oknie i kolejce: rozmiar, prędkość, pozostały czas, „Wstrzymaj” i „Przerwij”.
    /// </summary>
    /// <param name="what">Co i <paramref name="target"/> dokąd, do nagłówka wiersza.</param>
    /// <param name="folders">Foldery, których dysków dotyczy: na tym samym dysku operacje idą po kolei.</param>
    /// <param name="work">Zwraca podsumowanie albo null, gdy użytkownik zrezygnował (np. z podania hasła).</param>
    /// <param name="failure">Nagłówek komunikatu o błędzie.</param>
    /// <param name="cancelled">Tekst po przerwaniu.</param>
    /// <param name="next">Udana praca to dopiero początek: wiersz zostaje w toku i dostaje go dalszy ciąg.</param>
    /// <returns>False: przerwano albo błąd, o którym użytkownik już wie.</returns>
    public async Task<bool> WorkAsync(string noun, string what, string target, IReadOnlyList<string> folders,
        Func<CancellationToken, (long Bytes, int Items)> measure, Func<OperationWork, Task<string?>> work,
        string failure, string cancelled, bool canPause = true, Action<OperationRow, CancellationTokenSource, TimeSpan>? next = null)
    {
        var abort = new CancellationTokenSource();
        using var busy = Busy(abort.Cancel);
        var row = Panel.Add(noun, what, target, abort);
        _ = CardLaterAsync(row);
        var showTimer = ShowWhenSlow(row);
        var progress = new LatestProgress<SyncProgress>(p =>
        {
            if (row.IsFinished) return;
            row.Report(p);
            Panel.Progressed();
            StatusOf(p.BytesTotal > 0 ? $"{noun}: {Math.Min(100, p.BytesDone * 100 / p.BytesTotal)}%" : noun);
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        QueuedOperation? op = null;
        try
        {
            var (size, disks) = await Task.Run(() => (measure(abort.Token), PhysicalDisks.Limiting(folders)));
            bool small = Transfer.IsSmall(size.Bytes, size.Items);
            if (!small && App.Config.TransferProgressMeets(size.Bytes, size.Items)) Panel.ShowFor(row);
            op = _queue.Add(row.Heading, disks, small, abort, canPause);
            row.Queued(op);
            if (!op.HasStarted) StatusOf(L.T($"{noun}: czeka, aż skończy się operacja na tym samym dysku"));
            await op.WaitTurnAsync();
            row.Started();
            clock.Restart();
            if (await work(new OperationWork(progress, op, _working)) is not { } summary)
            {
                Panel.Remove(row);
                Status(cancelled);
                return false;
            }
            if (next != null)
            {
                next(row, abort, clock.Elapsed);
                return true;
            }
            Status(summary);
            row.Finish(summary, true, size.Bytes, size.Items, clock.Elapsed, []);
            Panel.Finished(row);
            return true;
        }
        catch (OperationCanceledException)
        {
            Panel.Remove(row);
            Status(cancelled);
            return false;
        }
        catch (Exception ex)
        {
            Status(failure);
            row.Finish(failure, false, 0, 0, clock.Elapsed, [SystemMessages.Explain(ex.Message)]);
            if (!Panel.Finished(row)) Warn(failure + "\n" + ex.Message);
            return false;
        }
        finally
        {
            showTimer.Stop();
            op?.Dispose();
        }
    }

    /// <summary>Karta w rogu okna także wtedy, gdy okno postępu jest wyłączone w ustawieniach. Nie od razu, żeby przy krótkiej pracy nie mignęła.</summary>
    async Task CardLaterAsync(OperationRow row)
    {
        await Task.Delay(400);
        if (row.IsFinished || !Panel.Rows.Contains(row)) return;
        row.AlwaysOnCard = true;
        Panel.Refresh();
    }

    /// <summary>Operacja skończyła się błędami, zanim pokazało się jej okno (albo ma się nie pokazywać).</summary>
    async void TellErrors(OperationRow row, string header)
    {
        var text = ErrorText(header, row.Errors);
        if (App.Config.TransferProgress != TransferProgressMode.Never && _w.IsVisible)
        {
            ErrorLog.WriteShown(text);
            if (!await ExplainAsync(text))
            {
                Panel.Show(); // błędy i „Spróbuj ponownie”
                return;
            }
        }
        else Warn(text);
        row.Dismiss();
    }

    // ---------------------------------------------------------- dokończenie po przerwaniu

    static void Forget(string journal) => _ = Task.Run(() => UnfinishedTransfer.Load(journal)?.Forget());

    /// <summary>Przyciski pod błędami.</summary>
    (string, Action)[] AfterErrors(OperationRow row, TransferResult result, string journal, UndoEntry? previous)
    {
        var again = (L.T("Spróbuj ponownie"), (Action)(() => Retry(row, journal, previous)));
        return result.Denied > 0 && AdminMode.Available
            ? [(L.T("Zrób to jako administrator"), () => FinishAsAdmin(row, journal, previous)), again]
            : [again];
    }

    async void Retry(OperationRow row, string journal, UndoEntry? previous)
    {
        if (await Task.Run(() => UnfinishedTransfer.Load(journal)) is not { } before)
        {
            row.Dismiss();
            Warn(L.T("Nie ma już zapisu tej operacji. Skopiuj resztę ręcznie."));
            return;
        }
        await ContinueAsync(row, before, previous);
    }

    /// <summary>Dalszy ciąg przerwanej albo nieudanej operacji. Gdy nie da się zacząć (np. brak dysku), wiersz zostaje.</summary>
    async Task ContinueAsync(OperationRow row, UnfinishedTransfer before, UndoEntry? previous)
    {
        if (!row.IsEnabled) return; // drugie kliknięcie
        row.IsEnabled = false;
        var abort = new CancellationTokenSource();
        using var busy = Busy(abort.Cancel);
        try
        {
            Status(L.T($"{Noun(before.IsMove)}: przygotowanie..."));
            var plan = await Task.Run(() => before.Plan(abort.Token));
            // Na te same pytania użytkownik już raz odpowiedział; tu tylko pliki, które pojawiły się w celu od tamtej pory.
            if (!await AskConflictsAsync(plan, plan.Steps.Where(s => s is { IsConflict: true, IsDecided: false }).ToList(), abort.Token)) return;
            Panel.Remove(row, keepWindow: true);
            await RunAsync(new Run(plan, before.Sources, before.Title, abort, before, previous));
        }
        catch (OperationCanceledException) { Status(L.T("Anulowano")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status(L.T("Gotowe"));
            Warn(ex.Message);
        }
        finally { row.IsEnabled = true; }
    }

    /// <summary>
    /// Resztę, której system odmówił, robi root (<see cref="AdminTransfer"/>). Bez kolejki: użytkownik właśnie podał hasło.
    /// Anulowane hasło zostawia wiersz z błędami tak, jak był.
    /// </summary>
    async void FinishAsAdmin(OperationRow failed, string journal, UndoEntry? previous)
    {
        if (!failed.IsEnabled) return;
        failed.IsEnabled = false;
        var abort = new CancellationTokenSource();
        using var busy = Busy(abort.Cancel);
        try
        {
            if (await Task.Run(() => UnfinishedTransfer.Load(journal)) is not { } before)
            {
                failed.Dismiss();
                return;
            }
            if (await Task.Run(() => before.WouldLoseReplaced)
                && !await Dialogs.Confirm(_w, L.T("Zrób to jako administrator"), L.T("Administrator nie ma dostępu do Twojego kosza. Stare wersje plików, które zostały do zastąpienia, przepadną."),
                    L.T("Zastąp bez kosza"), L.T("Anuluj"), danger: true)) return;
            string noun = Noun(before.IsMove), targetName = PathUtil.DisplayName(before.TargetDir);
            OperationRow? row = null;
            var progress = new LatestProgress<SyncProgress>(p =>
            {
                // Pierwszy znak życia: hasło podane, praca trwa.
                if (row == null)
                {
                    Panel.Remove(failed, keepWindow: true);
                    row = Panel.Add(noun, before.Title, targetName, abort);
                    row.WasShown = true;
                    row.Queued(_queue.Add(row.Heading, new HashSet<string>(), quick: true, abort, canPause: false));
                    row.Started();
                }
                if (row.IsFinished) return;
                row.Report(p);
                Panel.Progressed();
                StatusOf($"{noun}: {p.ItemsDone}/{p.ItemsTotal}");
            });
            Status(L.T("Czekam na hasło administratora…"));
            var (done, refusal) = await Task.Run(() =>
            {
                using var process = AdminMode.StartTransfer();
                if (process == null) return (null, L.T("Nie udało się uruchomić pkexec."));
                var errors = process.StandardError.ReadToEndAsync();
                var answer = AdminTransfer.Follow(journal, process.StandardInput.BaseStream, process.StandardOutput.BaseStream, progress, abort.Token);
                process.WaitForExit(TimeSpan.FromSeconds(10));
                // 126: użytkownik zamknął okno hasła albo nie wolno mu być administratorem.
                return (answer, answer != null || process is { HasExited: true, ExitCode: 126 } ? null : errors.Wait(1000) ? errors.Result.Trim() : "");
            });
            if (done == null)
            {
                Status(L.T("Anulowano"));
                if (refusal != null) Warn(L.T("Nie udało się wykonać tej operacji jako administrator.") + (refusal.Length > 0 ? "\n\n" + refusal : ""));
                return;
            }
            var result = done.Result;
            if (row == null)
            {
                Panel.Remove(failed, keepWindow: true);
                row = Panel.Add(noun, before.Title, targetName, abort);
            }
            row.Operation?.Dispose();
            var summary = TransferWords.Summary(TransferWords.Of(before.IsMove), result, before.Sources.Count);
            UndoEntry? undo = null;
            if (done.Steps.Count > 0 && done.CanUndo)
            {
                undo = await Task.Run(() => TransferUndo.Of(before.IsMove, done.Steps, targetName));
                if (previous != null) _history.Remove(previous);
                PushUndo(undo);
                summary += TransferWords.UndoPromise(before.IsMove, done.Steps).Note;
            }
            else summary += L.T(" (jako administrator, Ctrl+Z tego nie cofnie)");
            Status(summary);
            _w.RefreshVisiblePanes();
            bool ok = result.Errors.Count == 0 && !result.Cancelled;
            if (done.Journal is { } left) row.Dismissed += () => Forget(left);
            row.Finish(summary, ok, result.Bytes, result.Items, result.Duration, result.Errors,
                !ok && done.Journal is { } rest ? AfterErrors(row, result, rest, undo ?? previous) : []);
            if (!Panel.Finished(row) && result.Errors.Count > 0) TellErrors(row, L.T($"{noun} zakończone z błędami:"));
        }
        finally { failed.IsEnabled = true; }
    }

    /// <summary>Po starcie programu: operacje, których poprzednie uruchomienie nie dokończyło. Same nie ruszają, decyduje użytkownik.</summary>
    public async void OfferUnfinished()
    {
        var found = await Task.Run(UnfinishedTransfer.Find);
        foreach (var before in found) Offer(before);
        if (found.Count > 0) Panel.Show();
    }

    void Offer(UnfinishedTransfer before)
    {
        var target = PathUtil.DisplayName(before.TargetDir);
        var row = Panel.Add(Noun(before.IsMove), before.Title, target);
        row.Dismissed += () => _ = Task.Run(before.Forget);
        var title = before.IsMove ? L.T($"Niedokończone przenoszenie: {before.Title} → {target}") : L.T($"Niedokończone kopiowanie: {before.Title} → {target}");
        var info = L.T($"Rozpoczęte {before.Started:d MMMM, HH:mm}. Gotowe: {Fmt.Count(before.ItemsDone)}. Dokończenie pomija to, co już jest na miejscu.");
        var actions = new List<(string, Action)> { (L.T("Dokończ"), () => _ = ContinueAsync(row, before, null)) };
        if (before.ItemsDone > 0) actions.Add((L.T("Cofnij to, co zrobiono"), () => UndoUnfinished(row, before)));
        actions.Add((L.T("Zostaw tak, jak jest"), row.Dismiss));
        row.Offer(title, info, [.. actions]);
        Panel.Refresh();
    }

    async void UndoUnfinished(OperationRow row, UnfinishedTransfer before)
    {
        if (!row.IsEnabled) return;
        row.IsEnabled = false;
        using var busy = Busy();
        Status(before.IsMove ? L.T("Cofanie przeniesienia...") : L.T("Cofanie kopiowania..."));
        var result = await Task.Run(() => Transfer.Undo(before.IsMove, before.Steps(withUnfinished: true), Trash.ForReplaced()));
        var target = PathUtil.DisplayName(before.TargetDir);
        var text = UndoneText(before.IsMove, result, target);
        row.Dismiss();
        Status(text);
        _w.ShowToast(text, null, null);
        _w.RefreshVisiblePanes();
        if (result.Errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się cofnąć:"), result.Errors);
    }

    static string UndoneText(bool isMove, TransferResult result, string targetName)
    {
        var text = isMove
            ? L.T($"Cofnięto przeniesienie do „{targetName}”: {Fmt.Count(result.Done)} wróciło na miejsce")
            : L.T($"Cofnięto kopiowanie do „{targetName}”: usunięto {result.Done:N0} {L.Pl(result.Done, "kopię", "kopie", "kopii")}");
        if (result.Restored > 0) text += L.T($", stare wersje wróciły z kosza: {result.Restored:N0}");
        if (result.Skipped > 0) text += L.T($", pominięto {result.Skipped} (zastąpiły istniejące pliki albo oryginału już nie ma)");
        if (result.Kept > 0) text += L.T($". Zostawiono to, co po kopiowaniu zmieniono lub dodano, i kopie plików, których oryginał się zmienił ({Fmt.Count(result.Kept)})");
        return text;
    }

    public Resumable CanFinishLater
    {
        get
        {
            int resumable = _panel?.Rows.Count(r => r is { IsFinished: false, Journal: not null }) ?? 0;
            return resumable == 0 ? Resumable.None : resumable == _running.Count ? Resumable.All : Resumable.Some;
        }
    }

    /// <summary>Zamykanie programu: kopiowanie i przenoszenie zostawia dziennik i zaczęty plik, reszta się przerywa.</summary>
    /// <param name="wait">Wyłączanie komputera: na zapisanie dziennika czekamy tutaj, najwyżej 3 s.</param>
    public void FinishLater(bool wait)
    {
        foreach (var row in _panel?.Rows ?? [])
            if (row is { IsFinished: false, Journal: { } journal }) journal.KeepForLater = true;
        CancelRunning();
        if (!wait) return;
        try { Task.WaitAll(_working.ToArray(), TimeSpan.FromSeconds(3)); }
        catch (AggregateException) { }
    }

    public void SaveUndoHistory() => _history.Flush(TimeSpan.FromSeconds(3));

    // ---------------------------------------------------------- serwery

    /// <summary>
    /// Kopiowanie albo przenoszenie z udziałem serwera (wysyłanie, pobieranie, między serwerami).
    /// Bez cofania Ctrl+Z: na serwerze nie ma kosza. Oryginały lokalne przy przenoszeniu idą do kosza.
    /// </summary>
    async Task<bool> TransferRemoteAsync(IReadOnlyList<string> sources, string targetDir, bool isMove, ArchiveUi.Extracted? extracted = null)
    {
        var kind = extracted != null ? TransferKind.Extract : TransferWords.Of(isMove);
        string noun = TransferWords.Noun(kind), targetName = PathUtil.DisplayName(targetDir);
        Status(L.T($"{noun}: przygotowanie..."));
        string what = sources.Count == 1 ? L.T($"„{(RemotePath.IsRemote(sources[0]) ? RemotePath.Name(sources[0]) : Path.GetFileName(sources[0].TrimEnd('/')))}”") : Fmt.Count(sources.Count);
        // Wiersz z „Przerwij” już na czas przygotowania: przeglądanie dużego drzewa na serwerze też trwa.
        var abort = extracted?.Abort ?? new CancellationTokenSource();
        using var busy = Busy(abort.Cancel);
        var row = extracted?.Row ?? Panel.Add(noun, what, targetName, abort);
        row.AlwaysOnCard = true;
        Panel.Progressed();
        DispatcherTimer? showTimer = null; // dopiero po pytaniu o konflikty: okno operacji by je zasłoniło
        QueuedOperation? op = null;
        RemotePlan plan;
        RemoteResult result;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool ended = false, done = false;
        bool Stop(string status)
        {
            Status(status);
            return false;
        }
        try
        {
            try
            {
                if (!RemotePath.IsRemote(targetDir) && !Directory.Exists(targetDir))
                    throw new InvalidOperationException(L.T("Folder docelowy nie istnieje."));
                plan = await RemoteTransfer.PlanAsync(sources, targetDir, isMove, abort.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Warn(ex.Message);
                return Stop(L.T("Gotowe"));
            }
            if (plan.Steps.Count == 0) return Stop(L.T("Nic do zrobienia"));

            bool overwrite = false;
            if (plan.Conflicts > 0)
            {
                if (!_w.IsVisible) _w.Show();
                var choice = await Dialogs.Choose(_w, noun,
                    L.T($"W folderze docelowym są już pliki o tych samych nazwach: {Fmt.Count(plan.Conflicts)}."),
                    L.T("Zastąp"), L.T("Pomiń istniejące"), L.T("Anuluj"));
                if (choice is not (0 or 1) || abort.IsCancellationRequested) return Stop(L.T("Anulowano"));
                overwrite = choice == 0;
            }
            showTimer = ShowWhenSlow(row);

            var progress = new Progress<(long Bytes, long Total, string Name)>(p =>
            {
                if (ended) return;
                var pct = p.Total > 0 ? $" {p.Bytes * 100 / p.Total}%" : "";
                StatusOf(L.T($"{noun}:{pct} {p.Name} ({Fmt.Size(p.Bytes)} z {Fmt.Size(p.Total)})"));
                row.Report(new SyncProgress(p.Bytes, p.Total, 0, 0, p.Name));
                Panel.Progressed();
            });
            async Task DeleteLocal(IReadOnlyList<string> paths)
            {
                var errors = new List<string>();
                await Task.Run(() =>
                {
                    foreach (var p in paths)
                    {
                        try { Trash.MoveToTrash(p); }
                        catch (Exception ex) { errors.Add($"{Path.GetFileName(p)}: {ex.Message}"); }
                    }
                });
                if (errors.Count > 0) Dispatcher.UIThread.Post(() => ShowErrors(L.T("Skopiowano, ale nie udało się przenieść oryginałów do kosza:"), errors));
            }

            int files = plan.Steps.Count(s => !s.IsDirectory);
            if (App.Config.TransferProgressMeets(plan.TotalBytes, files)) Panel.ShowFor(row);
            var disks = await Task.Run(() => PhysicalDisks.Limiting(sources.Append(targetDir)));
            op = _queue.Add(row.Heading, disks, Transfer.IsSmall(plan.TotalBytes, files), abort, canPause: false);
            row.Queued(op);
            if (!op.HasStarted) StatusOf(L.T($"{noun}: czeka, aż skończy się operacja na tym samym dysku"));
            await op.WaitTurnAsync();
            row.Started();
            clock.Restart();
            result = await RemoteTransfer.ExecuteAsync(plan, overwrite, progress, DeleteLocal, abort.Token);
            done = true;
        }
        catch (OperationCanceledException)
        {
            return Stop(L.T("Anulowano"));
        }
        catch (Exception ex)
        {
            Warn(L.T($"{noun} przerwane:\n{ex.Message}"));
            _w.RefreshVisiblePanes();
            return Stop(L.T("Przerwano"));
        }
        finally
        {
            ended = true;
            showTimer?.Stop();
            op?.Dispose();
            if (!done) Panel.Remove(row);
        }
        var summary = RemoteTransfer.Summary(result, kind, targetName);
        Status(summary);
        if (result.Cancelled) _w.ShowToast(summary, null, null);
        _w.RefreshVisiblePanes();
        bool ok = result.Errors.Count == 0 && !result.Cancelled;
        row.Finish(summary, ok, ok ? plan.TotalBytes : 0, 0, clock.Elapsed, result.Errors);
        if (!Panel.Finished(row) && result.Errors.Count > 0) TellErrors(row, L.T($"{noun} zakończone z błędami:"));
        if (RemoteTransfer.IncompleteWarning(result) is { } warning) Warn(warning);
        return ok && !result.SourcesKept && result.Skipped == 0 && result.Incomplete is not { Count: > 0 };
    }
}
