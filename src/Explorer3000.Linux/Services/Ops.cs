using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Operacje na plikach na Linuxie: przenoszenie, kopiowanie, schowek, kosz z cofaniem, akcje.</summary>
public sealed class Ops
{
    readonly MainWindow _w;

    /// <summary>Schowek plików wewnątrz aplikacji (między panelami i obszarami).</summary>
    public static List<string> ClipboardPaths { get; } = new();
    public static bool ClipboardCut { get; private set; }

    public Ops(MainWindow window) => _w = window;

    public Window Owner => _w;
    public void Status(string text) => _w.SetStatus(text);
    public void Save() => _w.ScheduleSave();
    public async void Warn(string text)
    {
        ErrorLog.WriteShown(text); // od razu: niżej komunikat może się zmienić
        // Zerwana sesja z udziałem SMB (np. zmienione hasło): odłącz i powiedz po ludzku zamiast „Invalid argument”.
        var stale = await Gvfs.ExplainStaleShareAsync(text);
        if (stale != null) _w.RefreshVisiblePanes();
        // Brak uprawnień na dysku ext4 / btrfs, którego katalog główny należy do roota: od razu „Przejmij dysk…”.
        if (stale == null && DriveTakeover.DeniedPathIn(text) is { } denied
            && await Task.Run(() => DriveTakeoverUi.Candidate(denied)) is { } drive)
        {
            if (await Dialogs.Choose(_w, "Explorer3000",
                    text + "\n\n" + L.T($"Katalog główny dysku „{Path.GetFileName(drive.Root)}” należy do administratora (root) - dlatego zapis się nie udał."),
                    L.T("Przejmij dysk…"), L.T("OK")) == 0
                && await DriveTakeoverUi.OfferAsync(_w, drive))
                _w.RefreshVisiblePanes();
            return;
        }
        await Dialogs.Info(_w, "Explorer3000", stale ?? text);
    }
    public ProgressCard StartProgress(string title, int delayMs = 0) => _w.StartProgress(title, delayMs);

    // ---------------------------------------------------------- operacje w toku

    readonly List<Action?> _running = new(); // sposób przerwania każdej trwającej operacji (null - nie da się)

    /// <summary>Trwa kopiowanie, przenoszenie, usuwanie albo pakowanie - zamknięcie programu przerwałoby je w połowie.</summary>
    public bool IsBusy => _running.Count > 0;

    public IDisposable Busy(Action? cancel = null)
    {
        _running.Add(cancel);
        return new Finished(() => _running.Remove(cancel));
    }

    public void CancelRunning()
    {
        foreach (var cancel in _running.ToList()) cancel?.Invoke();
    }

    sealed class Finished(Action done) : IDisposable
    {
        Action? _done = done;
        public void Dispose()
        {
            _done?.Invoke();
            _done = null;
        }
    }

    public bool IsPinned(string path) => _w.IsPinned(path);
    public void Pin(string path) => _w.PinFolder(path);
    public void Unpin(string path) => _w.UnpinFolder(path);
    public void EditCustomActions() => _w.EditCustomActions();
    public bool IsFavorite(string path) => _w.IsFavorite(path);
    public void AddFavorites(IReadOnlyList<string> paths) => _w.AddFavorites(paths);
    public void AddToSync(string folder) => _w.AddToSync(folder);
    public void RemoveFavorite(string path) => _w.RemoveFavorite(path);
    /// <summary>Pliki przeciągnięto do innego programu - mogły zostać przeniesione.</summary>
    public void RefreshAfterExternalDrop() => _w.RefreshVisiblePanes();

    // ---------------------------------------------------------- przenieś / kopiuj

    /// <returns>True, gdy wszystko zostało przeniesione albo skopiowane (nic nie pominięto, nie przerwano, bez błędów).</returns>
    public async Task<bool> TransferAsync(IReadOnlyList<string> sources, string targetDir, bool isMove, bool temporarySource = false)
    {
        if (sources.Count == 0) return true;
        // Archiwa są tylko do odczytu (decyzja D1): do archiwum nic nie trafia, z archiwum tylko kopia (wypakowanie
        // do folderu tymczasowego, potem zwykłe kopiowanie z konfliktami, postępem i Cofnij).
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
            if (await ArchiveUi.ExtractToTempAsync(fromArchive) is not { } extracted) return false;
            // Kopia z folderu tymczasowego: po operacji go nie ma, a Cofnij ma działać.
            try { return await TransferAsync(extracted.Paths, targetDir, isMove: false, temporarySource: true) && rest; }
            finally { ArchiveUi.TryDelete(extracted.Temp); }
        }
        if (RemoteTransfer.Involves(sources, targetDir)) return await TransferRemoteAsync(sources, targetDir, isMove);
        if (isMove) sources = PathUtil.TopLevel(sources); // element z przenoszonego folderu idzie razem z nim
        if (!Directory.Exists(targetDir))
        {
            Warn(L.T("Folder docelowy nie istnieje."));
            return false;
        }
        string noun = isMove ? L.T("Przenoszenie") : L.T("Kopiowanie");
        Status(L.T($"{noun}: przygotowanie..."));

        // Od tej chwili operacja trwa (przeglądanie dużego drzewa też): zamknięcie programu najpierw zapyta.
        using var abort = new CancellationTokenSource();
        TransferProgressWindow? window = null;
        using var busy = Busy(() =>
        {
            abort.Cancel();
            window?.Cancel();
        });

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

        var conflicts = plan.Steps.Where(s => s.IsConflict).ToList();
        // Okno schowane w tle w czasie przygotowań: pytanie o zastąpienie musi się pokazać.
        if (conflicts.Count > 0 && !_w.IsVisible) _w.Show();
        // Przerwanie sprawdzane po pytaniu: zamykanie programu mogło przyjść, gdy okno konfliktów było otwarte.
        if (conflicts.Count > 0 && !await Dialogs.Conflicts(_w, conflicts, plan.Steps.Count, plan.TargetDir) || abort.IsCancellationRequested)
        {
            Status(L.T("Anulowano"));
            return false;
        }

        // Okno postępu jak w synchronizacji. Kiedy się pokazuje - ⚙ „Okno postępu kopiowania…”: zawsze, nigdy albo
        // według kryteriów (rozmiar / liczba plików po policzeniu, a przy wolnym dysku po 2 s).
        var mode = App.Config.TransferProgress;
        string what = sources.Count == 1 ? L.T($"„{Path.GetFileName(sources[0].TrimEnd('/'))}”") : Fmt.Count(sources.Count);
        var progressWindow = window = new TransferProgressWindow(noun, what, PathUtil.DisplayName(plan.TargetDir), App.Config, Save);
        bool finished = false;
        void ShowProgress()
        {
            // Okno główne schowane w tle (praca w tle): Show z takim właścicielem rzuca wyjątek, a ten
            // przerywał operację, zanim cokolwiek się skopiowało - bez żadnego komunikatu.
            if (!finished && _w.IsVisible && mode != TransferProgressMode.Never && !progressWindow.IsVisible) progressWindow.Show(_w);
        }
        var showTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(AppConfig.TransferProgressSlowSeconds) };
        showTimer.Tick += (_, _) =>
        {
            showTimer.Stop();
            ShowProgress();
        };
        if (mode == TransferProgressMode.Always) ShowProgress();
        else if (mode == TransferProgressMode.Criteria) showTimer.Start();
        var progress = new LatestProgress<Explorer3000.Services.Sync.SyncProgress>(p =>
        {
            if (finished) return;
            progressWindow.Report(p);
            Status($"{noun}: {p.ItemsDone}/{p.ItemsTotal}");
        });

        TransferResult result;
        progressWindow.OwnerClosing += _w.OnCloseBlockedByProgress;
        try
        {
            var size = await Task.Run(() => Transfer.Measure(plan, progressWindow.Token));
            if (App.Config.TransferProgressMeets(size.Bytes, size.Items)) ShowProgress();
            progressWindow.Started();
            result = await Task.Run(() => Transfer.Execute(plan, progress, progressWindow.Token, size));
        }
        catch (OperationCanceledException)
        {
            result = new TransferResult(0, 0, new List<string>()) { Cancelled = true };
        }
        finally
        {
            finished = true;
            showTimer.Stop();
        }

        // Przerwana kopia: ile plików zdążyło (Done to skończone pozycje z zaznaczenia - przy folderze 0).
        string files = L.Pl(result.ItemsTotal, "pliku", "plików", "plików");
        var summary = result.Cancelled && result.ItemsTotal > 0
            ? isMove ? L.T($"przeniesiono {result.Items:N0} z {result.ItemsTotal:N0} {files}") : L.T($"skopiowano {result.Items:N0} z {result.ItemsTotal:N0} {files}")
            : isMove ? L.T($"Przeniesiono {Fmt.Count(result.Done)}") : L.T($"Skopiowano {Fmt.Count(result.Done)}");
        if (result.Bytes > 0) summary += $" ({Fmt.Size(result.Bytes)})";
        if (result.Skipped > 0) summary += L.T($", pominięto {result.Skipped}");
        if (result.Errors.Count > 0) summary += L.T($", błędy: {result.Errors.Count}");
        if (result.Left.Count > 0) summary += L.T(", podłączone dyski zostały w źródle");
        // Z NTFS, FAT i exFAT. Program po dwukliku sam pyta o nadanie prawa, dla skryptu jest pole we Właściwościach.
        if (result.LostExecute > 0) summary += L.T($", programy i skrypty bez prawa wykonywania: {result.LostExecute}");
        if (result.LostAttributes > 0) summary += L.T($", bez etykiet i dodatkowych atrybutów: {result.LostAttributes}");
        if (result.Cancelled) summary = L.T($"Przerwano: {summary}");
        if (result.Completed.Count > 0)
        {
            var targetName = PathUtil.DisplayName(plan.TargetDir);
            PushUndo(new TransferUndo(isMove, result.Completed, targetName));
            _w.ShowToast($"{summary} → {targetName}", L.T("Cofnij"), Undo);
            summary += L.T(" (Ctrl+Z cofa)");
        }
        Status(summary);
        _w.RefreshVisiblePanes();
        // Okno postępu zostaje z podsumowaniem (i błędami), chyba że zamyka się samo; gdy się nie pokazało - osobne okno z błędami.
        bool shown = progressWindow.Done(summary, result.Errors.Count == 0 && !result.Cancelled, result.Bytes, result.Items, result.Duration, result.Errors);
        if (result.Errors.Count > 0 && !shown) ShowErrors(L.T($"{noun} zakończone z błędami:"), result.Errors);
        if (result.Left.Count > 0) Warn(Transfer.LeftMountedText(result.Left));
        return !result.Cancelled && result.Errors.Count == 0 && result.Skipped == 0 && result.Left.Count == 0;
    }

    /// <summary>
    /// Kopiowanie albo przenoszenie z udziałem serwera (wysyłanie, pobieranie, między serwerami).
    /// Bez cofania Ctrl+Z: na serwerze nie ma kosza. Oryginały lokalne przy przenoszeniu idą do kosza.
    /// </summary>
    async Task<bool> TransferRemoteAsync(IReadOnlyList<string> sources, string targetDir, bool isMove)
    {
        string noun = isMove ? L.T("Przenoszenie") : L.T("Kopiowanie");
        string targetName = PathUtil.DisplayName(targetDir);
        Status(L.T($"{noun}: przygotowanie..."));
        // Karta z „Przerwij” już na czas przygotowania: przeglądanie dużego drzewa na serwerze też trwa.
        using var card = _w.StartProgress($"{noun} → {targetName}");
        card.Report(L.T("Przygotowanie…"), null);
        RemotePlan plan;
        try
        {
            if (!RemotePath.IsRemote(targetDir) && !Directory.Exists(targetDir))
                throw new InvalidOperationException(L.T("Folder docelowy nie istnieje."));
            plan = await RemoteTransfer.PlanAsync(sources, targetDir, isMove, card.Token);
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
        if (plan.Steps.Count == 0)
        {
            Status(L.T("Nic do zrobienia"));
            return false;
        }

        bool overwrite = false;
        if (plan.Conflicts > 0)
        {
            var choice = await Dialogs.Choose(_w, noun,
                L.T($"W folderze docelowym są już pliki o tych samych nazwach: {Fmt.Count(plan.Conflicts)}."),
                L.T("Zastąp"), L.T("Pomiń istniejące"), L.T("Anuluj"));
            if (choice is not (0 or 1) || card.Token.IsCancellationRequested)
            {
                Status(L.T("Anulowano"));
                return false;
            }
            overwrite = choice == 0;
        }

        bool finished = false;
        var progress = new Progress<(long Bytes, long Total, string Name)>(p =>
        {
            if (finished) return;
            var pct = p.Total > 0 ? $" {p.Bytes * 100 / p.Total}%" : "";
            Status(L.T($"{noun}:{pct} {p.Name} ({Fmt.Size(p.Bytes)} z {Fmt.Size(p.Total)})"));
            card.Report(L.T($"{p.Name} · {Fmt.Size(p.Bytes)} z {Fmt.Size(p.Total)}{pct}"), p.Total > 0 ? (double)p.Bytes / p.Total : null);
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
            if (errors.Count > 0) Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowErrors(L.T("Skopiowano, ale nie udało się przenieść oryginałów do kosza:"), errors));
        }

        RemoteResult result;
        try
        {
            result = await RemoteTransfer.ExecuteAsync(plan, overwrite, progress, DeleteLocal, card.Token);
        }
        catch (Exception ex)
        {
            finished = true;
            Status(L.T("Przerwano"));
            Warn(L.T($"{noun} przerwane:\n{ex.Message}"));
            _w.RefreshVisiblePanes();
            return false;
        }
        finished = true;
        card.Dispose();
        var summary = RemoteTransfer.Summary(result, isMove, targetName);
        Status(summary);
        if (result.Cancelled) _w.ShowToast(summary, null, null);
        _w.RefreshVisiblePanes();
        if (RemoteTransfer.IncompleteWarning(result) is { } warning) Warn(warning);
        if (result.Errors.Count > 0) ShowErrors(L.T($"{noun} zakończone z błędami:"), result.Errors);
        return !result.Cancelled && !result.SourcesKept && result.Errors.Count == 0 && result.Skipped == 0 && result.Incomplete is not { Count: > 0 };
    }

    /// <summary>Na serwerze nie ma kosza: zawsze trwałe usunięcie, po potwierdzeniu.</summary>
    async Task DeleteRemoteAsync(IReadOnlyList<string> paths)
    {
        string what = paths.Count == 1 ? L.T($"„{RemotePath.Name(paths[0])}”") : Fmt.Count(paths.Count);
        if (!await Dialogs.Confirm(_w, L.T("Usuwanie"), L.T($"Usunąć {what} z serwera?\n\nNa serwerze nie ma kosza - tego nie da się cofnąć."), L.T("Usuń"), L.T("Anuluj")))
            return;
        Status(L.T("Usuwanie..."));
        var errors = new List<string>();
        int deleted = 0;
        bool cancelled = false;
        using (var card = _w.StartProgress(L.T("Usuwanie z serwera"), delayMs: 600))
        {
            foreach (var p in paths)
            {
                card.Report(RemotePath.Name(p), paths.Count > 1 ? (double)deleted / paths.Count : null);
                try
                {
                    await Remote.DeleteAsync(p, card.Token);
                    deleted++;
                }
                // Anulowane logowanie kończy całość - inaczej pytanie wracałoby przy każdym elemencie.
                catch (OperationCanceledException ex) when (card.Token.IsCancellationRequested || ex is RemoteCancelledException)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex) { errors.Add($"{RemotePath.Name(p)}: {ex.Message}"); }
            }
        }
        Status(cancelled ? L.T($"Usuwanie przerwane: usunięto {deleted} z {Fmt.Count(paths.Count)} (przerwany folder mógł zostać usunięty częściowo)")
            : errors.Count == 0 ? L.T($"Usunięto {what}") : L.T($"Usuwanie zakończone, błędy: {errors.Count}"));
        _w.RefreshVisiblePanes();
        if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
    }

    // ---------------------------------------------------------- schowek

    IClipboard? SystemClipboard => TopLevel.GetTopLevel(_w)?.Clipboard;

    /// <summary>
    /// Kopiuje / wycina pliki: do schowka aplikacji i do schowka systemu w formatach menedżerów plików,
    /// więc wkleja się je też w Nemo, Nautilusie, Dolphinie, a ścieżki jako tekst w terminalu i edytorze.
    /// </summary>
    public static string ArchiveReadOnlyText => L.T("Archiwum jest tylko do odczytu. Wypakuj pliki (skopiuj je do zwykłego folderu) albo utwórz nowe archiwum („Spakuj…”).");

    public async void CopyToClipboard(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return;
        if (cut && paths.Any(Archives.IsEntry))
        {
            Warn(ArchiveReadOnlyText);
            return;
        }
        SetClipboardFiles(paths, cut);
        _outdatedClipboard = null;
        Status(cut ? L.T($"Wycięto {Fmt.Count(paths.Count)}") : L.T($"Skopiowano do schowka {Fmt.Count(paths.Count)}"));
        await WriteSystemClipboardAsync(paths.ToList(), cut);
    }

    /// <summary>Zawartość schowka systemu, której nie udało się zastąpić - nie wolno wziąć jej potem za nowszą.</summary>
    List<string>? _outdatedClipboard;

    async Task WriteSystemClipboardAsync(IReadOnlyList<string> paths, bool cut)
    {
        if (SystemClipboard is not { } clip) return;
        try
        {
            // Ścieżek w archiwum nie ma na dysku: inne programy dostają je jak adresy z serwera (tekst), aplikacja - całe.
            if (paths.Any(RemotePath.IsRemote) || paths.Any(Archives.IsEntry)) await FileClipboard.SetRemoteAsync(clip, paths, cut);
            else await FileClipboard.SetAsync(clip, paths, cut, string.Join("\n", paths));
        }
        catch (Exception ex)
        {
            try { _outdatedClipboard = (await FileClipboard.GetAsync(clip))?.Paths; }
            catch { }
            Status(L.T($"Nie udało się zapisać do schowka systemu: {ex.Message}"));
        }
    }

    /// <summary>Adresy ze schowka innego programu, których wkleić się nie da - „Wklej” mówi, ile i dlaczego.</summary>
    static List<string> _foreignClipboard = new();

    void SetClipboardFiles(IReadOnlyList<string>? paths, bool cut)
    {
        _foreignClipboard = new();
        ClipboardPaths.Clear();
        if (paths != null) ClipboardPaths.AddRange(paths);
        ClipboardCut = paths != null && cut;
        SetCut(ClipboardCut ? paths : null);
    }

    /// <summary>
    /// Odczytuje pliki ze schowka systemu, także skopiowane albo wycięte w innym programie. False, gdy schowka
    /// nie dało się odczytać - wtedy zostaje to, co aplikacja wie sama.
    /// </summary>
    async Task<bool> SyncFromSystemClipboard()
    {
        if (SystemClipboard is not { } clip) return false;
        ClipboardFiles? files;
        try
        {
            files = await FileClipboard.GetAsync(clip);
        }
        catch
        {
            return false;
        }
        if (_outdatedClipboard != null && files is { } old && old.Paths.SequenceEqual(_outdatedClipboard)) return true;
        _outdatedClipboard = null;
        if (files is { Paths.Count: > 0 } f)
        {
            if (!f.Paths.SequenceEqual(ClipboardPaths) || f.Cut != ClipboardCut) SetClipboardFiles(f.Paths, f.Cut);
        }
        else if (ClipboardPaths.Count > 0)
        {
            SetClipboardFiles(null, false); // w schowku jest już co innego (tekst, obraz) albo nic
        }
        _foreignClipboard = files?.Skipped ?? new();
        return true;
    }

    // ---------------------------------------------------------- wycięte (Ctrl+X)

    HashSet<string> _cut = new(PathUtil.Comparer);

    public bool HasCut => _cut.Count > 0;
    public bool IsCut(string path) => _cut.Count > 0 && _cut.Contains(path);

    void SetCut(IReadOnlyList<string>? paths)
    {
        if (paths == null && _cut.Count == 0) return;
        _cut = paths == null ? new(PathUtil.Comparer) : new(paths, PathUtil.Comparer);
        _w.UpdateCutMarks();
    }

    /// <summary>
    /// Po powrocie do okna: schowek mógł się zmienić w innym programie (skopiowane pliki w Nemo, tekst
    /// w przeglądarce). Uaktualnia „Wklej” i wyszarzenie wyciętych.
    /// </summary>
    public async void CheckClipboard() => await SyncFromSystemClipboard();

    /// <summary>Czy „Wklej” jest czynne: także przy samych obcych adresach, żeby powiedzieć, czemu się nie da.</summary>
    public static bool ClipboardHasFiles => ClipboardPaths.Count > 0 || _foreignClipboard.Count > 0;
    public bool CanPaste => ClipboardHasFiles;

    public async Task PasteAsync(string targetDir)
    {
        await SyncFromSystemClipboard();
        var foreign = ClipboardUris.Describe(_foreignClipboard);
        if (ClipboardPaths.Count == 0)
        {
            if (foreign.Length > 0) Warn(foreign);
            else Status(L.T("W schowku nie ma plików"));
            return;
        }
        var files = ClipboardPaths.ToList();
        bool move = ClipboardCut;
        bool all = await TransferAsync(files, targetDir, move);
        if (foreign.Length > 0) Warn(foreign); // po wklejeniu reszty, żeby nie zasłaniać pytań o konflikty
        if (!move) return;
        // W czasie przenoszenia można było wyciąć albo skopiować coś innego - tego nie ruszamy.
        await SyncFromSystemClipboard();
        if (!ClipboardCut || !ClipboardPaths.SequenceEqual(files)) return;
        // Wycięte można wkleić tylko raz, ale znika ze schowka dopiero to, co naprawdę się przeniosło: po „Anuluj”,
        // błędzie albo pominięciu reszta dalej jest wycięta.
        var left = files.Where(f => RemotePath.IsRemote(f) ? !all : PathUtil.Exists(f)).ToList();
        if (left.Count == files.Count) return;
        if (left.Count > 0)
        {
            SetClipboardFiles(left, true);
            await WriteSystemClipboardAsync(left, true);
            return;
        }
        SetClipboardFiles(null, false); // jak w Nemo, schowek systemu też jest czyszczony
        try
        {
            if (SystemClipboard is { } clip) await clip.ClearAsync();
        }
        catch { }
    }

    // ---------------------------------------------------------- skróty

    /// <summary>Tworzy skróty do elementów w folderze (null: obok każdego z nich). Zwraca ścieżki utworzonych.</summary>
    /// <param name="toast">Bez dymka, gdy nazwa nowego skrótu od razu czeka na wpisanie.</param>
    public async Task<List<string>> CreateShortcutsAsync(IReadOnlyList<string> targets, string? folder, bool toast = true)
    {
        if (targets.Count == 0) return new();
        if ((targets.Any(FilePane.IsTrashItem) ? L.T("Skrótu do elementu w koszu nie da się utworzyć. Najpierw go przywróć.") : Shortcuts.WhyNot(targets, folder)) is { } reason)
        {
            Warn(reason);
            return new();
        }
        ShortcutResult result;
        using (var card = _w.StartProgress(L.T("Tworzenie skrótów"), 500))
        using (Busy())
            result = await Shortcuts.CreateAsync(targets, folder, card.Token);
        ShortcutsCreated(result, toast);
        if (result.Errors.Count > 0) ShowErrors(L.T("Nie udało się utworzyć skrótu:"), result.Errors);
        return result.Created;
    }

    void ShortcutsCreated(ShortcutResult result, bool toast)
    {
        bool undo = result.Undoable.Count > 0;
        if (undo) PushUndo(new ShortcutsUndo(result.Undoable));
        if (result.Created.Count > 0)
        {
            var text = result.Created.Count == 1 ? L.T($"Utworzono skrót „{PathUtil.Printable(PathUtil.DisplayName(result.Created[0]))}”") : L.T($"Utworzono skróty: {result.Created.Count}");
            if (toast) _w.ShowToast(text, undo ? L.T("Cofnij") : null, undo ? Undo : null);
            Status(undo ? text + L.T(" (Ctrl+Z cofa)") : text);
        }
        _w.RefreshVisiblePanes();
    }

    /// <summary>Skróty do plików ze schowka zamiast ich kopii („Wklej skrót”).</summary>
    public async Task PasteShortcutsAsync(string targetDir)
    {
        await SyncFromSystemClipboard();
        if (ClipboardPaths.Count == 0) Status(L.T("W schowku nie ma plików"));
        else if (ClipboardCut) Status(L.T("Wycięte pliki można tylko wkleić. Do skrótu użyj „Kopiuj”."));
        else await CreateShortcutsAsync(ClipboardPaths.ToList(), targetDir);
    }

    /// <summary>Wycięte pliki zaraz zmienią miejsce, więc skrót do nich od razu przestałby działać.</summary>
    public static bool CanPasteShortcut => ClipboardPaths.Count > 0 && !ClipboardCut;

    // ---------------------------------------------------------- kosz i usuwanie

    /// <param name="trashOnly">Tylko do kosza: bez propozycji trwałego usunięcia, gdy kosz zawiedzie (okno duplikatów).</param>
    public async Task DeleteAsync(IReadOnlyList<string> paths, bool permanent, bool trashOnly = false)
    {
        if (paths.Count == 0) return;
        if (paths.Any(Archives.IsEntry))
        {
            Warn(ArchiveReadOnlyText);
            return;
        }
        if (paths.Any(RemotePath.IsRemote))
        {
            await DeleteRemoteAsync(paths);
            return;
        }
        paths = PathUtil.TopLevel(paths); // wyniki wyszukiwania: folder razem z plikiem, który w nim leży
        string what = paths.Count == 1 ? L.T($"„{PathUtil.Printable(Path.GetFileName(paths[0]))}”") : Fmt.Count(paths.Count);

        if (permanent)
        {
            if (!await Dialogs.Confirm(_w, L.T("Usuwanie"), L.T($"Trwale usunąć {what}?\n\nTej operacji nie da się cofnąć."), L.T("Usuń trwale"), L.T("Anuluj")))
                return;
            Status(L.T("Usuwanie..."));
            List<string> errors;
            using (Busy()) errors = await Task.Run(() => DeletePermanently(paths));
            Status(errors.Count == 0 ? L.T($"Trwale usunięto {what}") : L.T($"Usuwanie zakończone, błędy: {errors.Count}"));
            _w.RefreshVisiblePanes();
            if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
            return;
        }

        var entries = new List<TrashItem>();
        var failed = new List<string>();
        var messages = new List<string>();
        var mounted = new List<string>(); // z podłączonym dyskiem w środku: bez propozycji trwałego usunięcia
        using var busy = Busy();
        await Task.Run(() =>
        {
            foreach (var p in paths)
            {
                try
                {
                    entries.Add(Trash.MoveToTrash(p));
                }
                catch (MountedInsideException ex)
                {
                    mounted.Add($"{PathUtil.Printable(Path.GetFileName(p))}: {ex.Message}");
                }
                catch (Exception ex)
                {
                    failed.Add(p);
                    messages.Add($"{Path.GetFileName(p)}: {ex.Message}");
                }
            }
        });

        if (entries.Count > 0)
        {
            // Kosz freedesktop trzyma pliki bez limitu czasu, więc każde usunięcie na stosie da się cofnąć.
            PushUndo(new TrashUndo(entries));
            var text = entries.Count == 1 && paths.Count == 1 ? L.T($"Przeniesiono do kosza {what}") : L.T($"Przeniesiono do kosza {Fmt.Count(entries.Count)}");
            _w.ShowToast(text, L.T("Cofnij"), Undo);
            Status(text + L.T(" (Ctrl+Z cofa)"));
        }
        _w.RefreshVisiblePanes();

        if (mounted.Count > 0) ShowErrors(L.T("Nie przeniesiono do kosza (usunięcie skasowałoby pliki na podłączonym dysku):"), mounted);
        if (failed.Count > 0 && trashOnly)
        {
            ShowErrors(L.T("Nie udało się przenieść do kosza:"), messages);
            return;
        }
        if (failed.Count > 0)
        {
            // Np. dysk bez możliwości utworzenia kosza: zaproponuj usunięcie trwałe.
            if (await Dialogs.Confirm(_w, L.T("Nie można przenieść do kosza"),
                    L.T($"Nie udało się przenieść do kosza:\n\n{string.Join("\n", messages.Take(10))}\n\nUsunąć te elementy trwale?"),
                    L.T("Usuń trwale"), L.T("Zostaw")))
            {
                var errors = await Task.Run(() => DeletePermanently(failed));
                _w.RefreshVisiblePanes();
                if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
            }
        }
    }

    // ---------------------------------------------------------- kosz (widok „Kosz”)

    /// <summary>Przywraca elementy kosza na miejsca sprzed usunięcia; przy zajętej nazwie - „plik (2)”.</summary>
    public async Task RestoreFromTrashAsync(IReadOnlyList<TrashItem> items)
    {
        if (items.Count == 0) return;
        var restored = new List<string>();
        var renamed = new List<string>();
        var errors = new List<string>();
        await Task.Run(() =>
        {
            foreach (var t in items)
            {
                try
                {
                    var dest = Trash.Restore(t);
                    restored.Add(dest);
                    if (!PathUtil.SamePath(dest, t.OriginalPath)) renamed.Add($"{t.Name} → {Path.GetFileName(dest)}");
                }
                catch (Exception ex) { errors.Add($"{t.Name}: {ex.Message}"); }
            }
        });
        if (restored.Count > 0)
        {
            // Jeden element pod nową nazwą: wystarczy dymek (nazwa w nim), lista w okienku dopiero przy kilku.
            var text = restored.Count == 1 && renamed.Count == 1 ? L.T($"Przywrócono jako „{Path.GetFileName(restored[0])}” (pierwotna nazwa była zajęta)")
                : restored.Count == 1 ? L.T($"Przywrócono „{Path.GetFileName(restored[0])}”")
                : L.T($"Przywrócono {Fmt.Count(restored.Count)}");
            if (restored.Count == 1) renamed.Clear();
            var first = restored[0];
            _w.ShowToast(text, L.T("Pokaż"), () => _w.ShowFileInActivePane(first));
            Status(text);
        }
        _w.RefreshVisiblePanes();
        if (renamed.Count > 0)
            ShowErrors(L.T("Na pierwotnym miejscu był już element o tej nazwie - przywrócono pod nową nazwą:"), renamed);
        if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się przywrócić:"), errors);
    }

    /// <summary>Usuwa elementy kosza na zawsze (po potwierdzeniu).</summary>
    public async Task DeleteFromTrashAsync(IReadOnlyList<TrashItem> items)
    {
        if (items.Count == 0) return;
        string what = items.Count == 1 ? L.T($"„{PathUtil.Printable(items[0].Name)}”") : Fmt.Count(items.Count);
        if (!await Dialogs.Confirm(_w, L.T("Kosz"), L.T($"Usunąć z kosza na zawsze {what}?\n\nTej operacji nie da się cofnąć."), L.T("Usuń trwale"), L.T("Anuluj")))
            return;
        Status(L.T("Usuwanie..."));
        var errors = new List<string>();
        await Task.Run(() =>
        {
            foreach (var t in items)
            {
                try { Trash.Delete(t); }
                catch (Exception ex) { errors.Add($"{t.Name}: {ex.Message}"); }
            }
        });
        Status(errors.Count == 0 ? L.T($"Trwale usunięto {what}") : L.T($"Usuwanie zakończone, błędy: {errors.Count}"));
        _w.RefreshVisiblePanes();
        if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
    }

    /// <summary>Opróżnia wszystkie kosze (domowy i na dyskach) po potwierdzeniu - ten sam kosz co w Dolphinie.</summary>
    public async Task EmptyTrashAsync()
    {
        var count = await Task.Run(() => Trash.List().Count);
        if (count == 0 && await Task.Run(Trash.IsEmpty))
        {
            Status(L.T("Kosz jest pusty"));
            return;
        }
        var what = count > 0 ? Fmt.Count(count) : L.T("pozostałe pliki");
        if (!await Dialogs.Confirm(_w, L.T("Opróżnij kosz"), L.T($"Usunąć na zawsze wszystko z kosza ({what})?\n\nTej operacji nie da się cofnąć."), L.T("Opróżnij kosz"), L.T("Anuluj")))
            return;
        Status(L.T("Opróżnianie kosza..."));
        var errors = await Task.Run(Trash.Empty);
        Status(errors.Count == 0 ? L.T("Kosz opróżniony") : L.T($"Opróżnianie zakończone, błędy: {errors.Count}"));
        _w.RefreshVisiblePanes();
        if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
    }

    // ---------------------------------------------------------- zmiana nazw

    /// <summary>Zmienia nazwy (jedną albo wiele) i zapisuje to do cofnięcia Ctrl+Z. Zwraca liczbę zmienionych.</summary>
    public int Rename(IReadOnlyList<RenameStep> steps)
    {
        if (steps.Count == 0) return 0;
        var result = Renamer.Apply(steps);
        if (result.Done.Count > 0)
        {
            PushUndo(new RenameUndo(result.Done));
            var text = result.Done.Count == 1
                ? L.T($"Zmieniono nazwę na „{Path.GetFileName(result.Done[0].To)}”")
                : L.T($"Zmieniono nazwy: {Fmt.Count(result.Done.Count)}");
            _w.ShowToast(text, L.T("Cofnij"), Undo);
            Status(text + L.T(" (Ctrl+Z cofa)"));
        }
        _w.RefreshVisiblePanes();
        if (result.Errors.Count > 0) ShowErrors(L.T("Nie wszystkie nazwy udało się zmienić:"), result.Errors);
        return result.Done.Count;
    }

    /// <summary>
    /// Zmiana nazw z „zastąp starszy plik”: starsze pliki do kosza, potem nazwy. Ctrl+Z cofa jedno i drugie.
    /// Bez plików do kosza - zwykła <see cref="Rename"/>.
    /// </summary>
    public async Task<int> RenameReplacingOlderAsync(ReplacePlan plan)
    {
        if (plan.ToTrash.Count == 0) return Rename(plan.Steps);
        var trashed = new List<TrashItem>();
        var errors = new List<string>();
        var result = await Task.Run(() =>
        {
            var failed = new HashSet<string>(PathUtil.Comparer);
            foreach (var p in plan.ToTrash)
            {
                try { trashed.Add(Trash.MoveToTrash(p)); }
                catch (Exception ex)
                {
                    failed.Add(p);
                    errors.Add($"{Path.GetFileName(p)}: {ex.Message}");
                }
            }
            // Starszy plik nie poszedł do kosza - jego nazwy nie przejmujemy (nic nie zostaje nadpisane).
            return Renamer.Apply(plan.Steps.Where(s => !failed.Contains(s.To)).ToList());
        });
        errors.AddRange(result.Errors);
        if (trashed.Count > 0 || result.Done.Count > 0)
        {
            PushUndo(new ReplaceUndo(result.Done, trashed));
            var text = BatchRename.ReplaceMessage(result.Done, trashed.Select(t => t.OriginalPath).ToList());
            _w.ShowToast(text, L.T("Cofnij"), Undo);
            Status(text + L.T(" (Ctrl+Z cofa)"));
        }
        _w.RefreshVisiblePanes();
        if (errors.Count > 0) ShowErrors(L.T("Nie wszystkie nazwy udało się zmienić:"), errors);
        return result.Done.Count;
    }

    // ---------------------------------------------------------- uprawnienia

    /// <summary>„Napraw uprawnienia…”: sprawdza elementy z zawartością, pokazuje zmiany i po zgodzie je robi (Ctrl+Z cofa).</summary>
    public async Task RepairPermissionsAsync(IReadOnlyList<string> paths, bool opened)
    {
        if (paths.Count == 0) return;
        if (await Task.Run(() => PermissionRepair.Impossible(paths[0])))
        {
            Warn(L.T("Ten dysk (NTFS, FAT albo exFAT) nie przechowuje uprawnień Linuksa, więc nie ma tu czego naprawiać. Skopiowane stąd pliki dostają zwykłe uprawnienia same."));
            return;
        }
        RepairPlan plan;
        try
        {
            using var card = _w.StartProgress(L.T("Sprawdzanie uprawnień"), 500);
            var progress = new Progress<int>(n => card.Report(L.T($"Sprawdzono: {n:N0}"), null));
            plan = await Task.Run(() => PermissionRepair.Plan(paths, opened, card.Token, ((IProgress<int>)progress).Report));
        }
        catch (OperationCanceledException)
        {
            Status(L.T("Anulowano"));
            return;
        }
        if (plan.Changes.Count == 0)
        {
            var fine = L.T("Uprawnienia są w porządku, nie ma czego naprawiać");
            _w.ShowToast(fine, null, null);
            Status(fine);
            if (plan.Errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się sprawdzić:"), plan.Errors);
            return;
        }

        const int shown = 200;
        // Ścieżki względem miejsca, w którym leży pierwszy element (otwarty folder: po rozwinięciu dowiązań).
        var root = Path.GetDirectoryName(plan.Root) ?? "/";
        var lines = plan.Changes.Take(shown).Select(c =>
            $"{PermissionRepair.Text(c.Old)} → {PermissionRepair.Text(c.New)}  {PathUtil.Printable(Path.GetRelativePath(root, c.Path))}").ToList();
        if (plan.Changes.Count > shown) lines.Add(L.T($"...i {plan.Changes.Count - shown} więcej"));
        var text = L.T($"Zmienić uprawnienia: {Fmt.Count(plan.Changes.Count)}?") + "\n\n"
            + L.T("Pliki, które nie są programami ani skryptami, stracą prawo wykonywania. Ctrl+Z cofa całość.");
        if (plan.Changes.Any(c => c.Old.HasFlag(UnixFileMode.OtherWrite) && !c.New.HasFlag(UnixFileMode.OtherWrite)))
            text += "\n\n" + L.T("Pliki i foldery otwarte do zapisu dla wszystkich (rwxrwxrwx) dostaną zwykłe uprawnienia.");
        if (plan.Programs > 0) text += "\n\n" + L.T($"Programy i skrypty, które zachowają prawo wykonywania: {plan.Programs}.");
        if (plan.Errors.Count > 0) text += "\n\n" + L.T($"Nie udało się sprawdzić: {plan.Errors.Count}.");
        if (!await Dialogs.Confirm(_w, L.T("Napraw uprawnienia"), text, L.T("Napraw"), L.T("Anuluj"), string.Join("\n", lines))) return;
        await ApplyPermissionsAsync(plan.Changes);
    }

    async Task ApplyPermissionsAsync(IReadOnlyList<ModeChange> changes)
    {
        var (done, errors) = await ChangeModesAsync(L.T("Naprawianie uprawnień"), changes);
        if (done.Count > 0) PushUndo(new PermissionsUndo(done));
        var text = L.T($"Naprawiono uprawnienia: {Fmt.Count(done.Count)}");
        _w.ShowToast(text, done.Count > 0 ? L.T("Cofnij") : null, done.Count > 0 ? Undo : null);
        Status(done.Count > 0 ? text + L.T(" (Ctrl+Z cofa)") : text);
        if (errors.Count > 0) ShowErrors(L.T("Nie wszystkie uprawnienia udało się zmienić:"), errors);
    }

    /// <summary>Zmiana uprawnień z kartą postępu; przerwana zostawia to, co zdążyła.</summary>
    async Task<(List<ModeChange> Done, List<string> Errors)> ChangeModesAsync(string title, IReadOnlyList<ModeChange> changes)
    {
        using var card = _w.StartProgress(title, 500);
        var progress = new Progress<int>(n => card.Report($"{n:N0} / {changes.Count:N0}", (double)n / changes.Count));
        var result = await Task.Run(() => PermissionRepair.Apply(changes, card.Token, ((IProgress<int>)progress).Report));
        _w.RefreshVisiblePanes();
        return result;
    }

    // ---------------------------------------------------------- cofanie (Ctrl+Z)

    abstract record UndoEntry;
    sealed record RenameUndo(List<RenameStep> Done) : UndoEntry;
    sealed record TrashUndo(List<TrashItem> Entries) : UndoEntry;
    sealed record ReplaceUndo(List<RenameStep> Done, List<TrashItem> Trashed) : UndoEntry;
    sealed record TransferUndo(bool IsMove, List<TransferDone> Steps, string TargetName) : UndoEntry;

    sealed record PermissionsUndo(List<ModeChange> Done) : UndoEntry;
    sealed record ShortcutsUndo(List<ShortcutItem> Created) : UndoEntry;

    /// <summary>Cofnięta operacja do ponowienia (Ctrl+Y).</summary>
    abstract record RedoEntry;
    sealed record RenameRedo(List<RenameStep> Steps) : RedoEntry;
    sealed record DeleteRedo(List<string> Paths) : RedoEntry;
    sealed record TransferRedo(bool IsMove, List<TransferDone> Steps, string TargetName) : RedoEntry;

    sealed record PermissionsRedo(List<ModeChange> Changes) : RedoEntry;
    sealed record ShortcutsRedo(List<ShortcutItem> Items) : RedoEntry;

    const int MaxUndo = 20;
    readonly List<UndoEntry> _undo = new();
    readonly List<RedoEntry> _redo = new();
    bool _redoing;

    /// <summary>Nowa operacja zamyka drogę do ponowień (jak w każdym edytorze) - chyba że sama jest ponowieniem.</summary>
    void PushUndo(UndoEntry entry)
    {
        _undo.Add(entry);
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        if (!_redoing) _redo.Clear();
    }

    void PushRedo(RedoEntry entry)
    {
        _redo.Add(entry);
        if (_redo.Count > MaxUndo) _redo.RemoveAt(0);
    }

    /// <summary>Ponawia ostatnio cofniętą operację: zmianę nazw, przeniesienie do kosza, przeniesienie albo kopiowanie.</summary>
    public async void Redo()
    {
        if (_redo.Count == 0)
        {
            Status(L.T("Nie ma czego ponowić"));
            return;
        }
        var entry = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _redoing = true;
        try
        {
            switch (entry)
            {
                case RenameRedo r:
                    Rename(r.Steps);
                    break;
                case DeleteRedo d:
                    await DeleteAsync(d.Paths.Where(PathUtil.Exists).ToList(), permanent: false);
                    break;
                case PermissionsRedo p:
                    await ApplyPermissionsAsync(p.Changes);
                    break;
                case ShortcutsRedo s:
                {
                    var result = await Task.Run(() => Shortcuts.Redo(s.Items));
                    ShortcutsCreated(result, toast: true);
                    if (result.Errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się ponowić:"), result.Errors);
                    break;
                }
                case TransferRedo t:
                {
                    Status(t.IsMove ? L.T("Ponawianie przeniesienia...") : L.T("Ponawianie kopiowania..."));
                    using var busy = Busy();
                    var result = await Task.Run(() => Transfer.Redo(t.IsMove, t.Steps));
                    if (result.Completed.Count > 0) PushUndo(new TransferUndo(t.IsMove, result.Completed, t.TargetName));
                    var text = (t.IsMove ? L.T($"Ponowiono przeniesienie do „{t.TargetName}”: ") : L.T($"Ponowiono kopiowanie do „{t.TargetName}”: "))
                               + Fmt.Count(result.Done);
                    if (result.Skipped > 0) text += L.T($", pominięto {result.Skipped} (cel już zajęty)");
                    _w.ShowToast(text, L.T("Cofnij"), Undo);
                    Status(text + L.T(" (Ctrl+Z cofa)"));
                    _w.RefreshVisiblePanes();
                    if (result.Errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się ponowić:"), result.Errors);
                    break;
                }
            }
        }
        finally
        {
            _redoing = false;
        }
    }

    /// <summary>Cofa ostatnią operację: przeniesienie do kosza, przeniesienie albo kopiowanie.</summary>
    public async void Undo()
    {
        if (_undo.Count == 0)
        {
            Status(L.T("Nie ma czego cofnąć"));
            return;
        }
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        switch (entry)
        {
            case RenameUndo r:
            {
                var result = Renamer.Undo(r.Done);
                // Cofnięte kroki to odwrócone oryginały - ponowienie robi je jeszcze raz w pierwotną stronę.
                if (result.Done.Count > 0) PushRedo(new RenameRedo(result.Done.Select(s => new RenameStep(s.To, s.From)).ToList()));
                var text = r.Done.Count == 1
                    ? L.T($"Cofnięto zmianę nazwy: „{Path.GetFileName(r.Done[0].From)}”")
                    : L.T($"Cofnięto zmianę nazw: {Fmt.Count(result.Done.Count)}");
                _w.ShowToast(text, L.T("Ponów"), Redo);
                Status(text + " (Ctrl+Y ponawia)");
                _w.RefreshVisiblePanes();
                if (result.Errors.Count > 0) ShowErrors(L.T("Nie wszystkie nazwy udało się przywrócić:"), result.Errors);
                break;
            }
            case ReplaceUndo r:
            {
                // Najpierw nazwy (zwalniają miejsce), potem starsze pliki z kosza na swoje miejsca.
                var result = Renamer.Undo(r.Done);
                var errors = new List<string>(result.Errors);
                int restored = 0;
                foreach (var e in r.Trashed)
                {
                    try
                    {
                        Trash.Restore(e);
                        restored++;
                    }
                    catch (Exception ex) { errors.Add($"{e.Name}: {ex.Message}"); }
                }
                var text = L.T($"Cofnięto zastąpienie: nazwy {Fmt.Count(result.Done.Count)}, z kosza {Fmt.Count(restored)}");
                _w.ShowToast(text, null, null);
                Status(text);
                _w.RefreshVisiblePanes();
                if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się cofnąć:"), errors);
                break;
            }
            case TrashUndo t:
            {
                var errors = new List<string>();
                var restored = new List<string>();
                foreach (var e in t.Entries)
                {
                    try
                    {
                        restored.Add(Trash.Restore(e));
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{e.Name}: {ex.Message}");
                    }
                }
                int ok = restored.Count;
                if (ok > 0) PushRedo(new DeleteRedo(restored));
                _w.ShowToast(L.T($"Przywrócono {Fmt.Count(ok)}"), ok > 0 ? L.T("Ponów") : null, ok > 0 ? Redo : null);
                Status(L.T($"Przywrócono {Fmt.Count(ok)} (Ctrl+Y ponawia usunięcie)"));
                _w.RefreshVisiblePanes();
                if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się przywrócić:"), errors);
                break;
            }
            case PermissionsUndo p:
            {
                var (done, errors) = await ChangeModesAsync(L.T("Cofanie naprawy uprawnień"), p.Done.Select(c => c.Reversed).ToList());
                if (done.Count > 0) PushRedo(new PermissionsRedo(done.Select(c => c.Reversed).ToList()));
                var text = L.T($"Przywrócono dawne uprawnienia: {Fmt.Count(done.Count)}");
                _w.ShowToast(text, done.Count > 0 ? L.T("Ponów") : null, done.Count > 0 ? Redo : null);
                Status(text);
                if (errors.Count > 0) ShowErrors(L.T("Nie wszystkie uprawnienia udało się zmienić:"), errors);
                break;
            }
            case ShortcutsUndo s:
            {
                var (done, errors) = await Task.Run(() => Shortcuts.Undo(s.Created));
                if (done.Count > 0) PushRedo(new ShortcutsRedo(done));
                var text = L.T($"Usunięto utworzone skróty: {done.Count}");
                _w.ShowToast(text, done.Count > 0 ? L.T("Ponów") : null, done.Count > 0 ? Redo : null);
                Status(text);
                _w.RefreshVisiblePanes();
                if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się cofnąć:"), errors);
                break;
            }
            case TransferUndo t:
            {
                Status(t.IsMove ? L.T("Cofanie przeniesienia...") : L.T("Cofanie kopiowania..."));
                using var busy = Busy();
                var result = await Task.Run(() => Transfer.Undo(t.IsMove, t.Steps));
                if (result.Completed.Count > 0) PushRedo(new TransferRedo(t.IsMove, result.Completed, t.TargetName));
                var text = t.IsMove
                    ? L.T($"Cofnięto przeniesienie do „{t.TargetName}”: {Fmt.Count(result.Done)} wróciło na miejsce")
                    : L.T($"Cofnięto kopiowanie do „{t.TargetName}”: usunięto {Fmt.Count(result.Done)} kopii");
                if (result.Skipped > 0) text += L.T($", pominięto {result.Skipped} (zastąpiły istniejące pliki albo oryginału już nie ma)");
                if (result.Kept > 0) text += L.T($". Zostawiono to, co po kopiowaniu zmieniono lub dodano, i kopie plików, których oryginał się zmienił ({Fmt.Count(result.Kept)})");
                _w.ShowToast(text, result.Completed.Count > 0 ? L.T("Ponów") : null, result.Completed.Count > 0 ? Redo : null);
                Status(text);
                _w.RefreshVisiblePanes();
                if (result.Errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się cofnąć:"), result.Errors);
                break;
            }
        }
    }

    static List<string> DeletePermanently(IReadOnlyList<string> paths)
    {
        var errors = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                TreeDelete.DeleteForced(p); // po potwierdzeniu: własne foldery „tylko do odczytu” też
            }
            catch (Exception ex)
            {
                errors.Add($"{PathUtil.Printable(Path.GetFileName(p))}: {ex.Message}");
            }
        }
        return errors;
    }

    // ---------------------------------------------------------- archiwa

    /// <summary>„Spakuj…”: okno z nazwą i formatem (zip, tar.gz, 7z z 7-Zip).</summary>
    public Task ZipAsync(IReadOnlyList<string> paths, string dir) => ArchiveUi.PackAsync(paths, dir);

    /// <summary>„Wypakuj do folderu”: każde archiwum do nowego folderu o swojej nazwie (zwykłe kopiowanie z postępem i Cofnij).</summary>
    public async Task UnzipAsync(IReadOnlyList<string> archives, string dir)
    {
        foreach (var archive in archives)
        {
            var dest = Path.Combine(dir, ArchiveUi.StripArchiveExtension(Path.GetFileName(archive)));
            if (PathUtil.Exists(dest)) dest = PathUtil.UniqueName(dest, true);
            try { Directory.CreateDirectory(dest); }
            catch (Exception ex)
            {
                Warn(ex.Message);
                continue;
            }
            await ArchiveUi.ExtractAllAsync(archive, dest, intoFolder: false);
            try { if (!Directory.EnumerateFileSystemEntries(dest).Any()) Directory.Delete(dest); } catch { }
        }
        _w.RefreshVisiblePanes();
    }

    // ---------------------------------------------------------- akcje analityka

    public void ShowHashes(string path)
    {
        var w = new InfoWindow(L.T("Hash pliku"), PathUtil.Printable(Path.GetFileName(path)));
        var sha256 = w.AddRow("SHA-256", L.T("liczę…"));
        var sha1 = w.AddRow("SHA-1", L.T("liczę…"));
        var md5 = w.AddRow("MD5", L.T("liczę…"));
        var entropy = w.AddRow(L.T("Entropia"), L.T("liczę…"), copyable: false);
        string? hash = null;
        w.AddAction(L.T("Sprawdź w VirusTotal"), () =>
        {
            if (hash != null) Desktop.OpenUrl("https://www.virustotal.com/gui/file/" + hash);
        });
        w.Opened += async (_, _) =>
        {
            var r = await AnalysisWorker.Instance.AnalyzeNowAsync(path);
            if (r.Hash != HashState.Done)
            {
                sha256.Text = sha1.Text = md5.Text = entropy.Text = L.T("błąd odczytu pliku");
                return;
            }
            hash = r.Sha256;
            sha256.Text = r.Sha256;
            sha1.Text = r.Sha1;
            md5.Text = r.Md5;
            entropy.Text = r.Entropy is double e ? $"{e:0.000} / 8" + (e > 7.2 ? L.T("  (wysoka: plik spakowany lub zaszyfrowany?)") : "") : "";
        };
        w.Show(_w);
    }

    public async Task OpenVirusTotalAsync(FileItem item)
    {
        var sha = item.A is { Hash: HashState.Done, Sha256: string s } ? s : null;
        if (sha == null)
        {
            Status(L.T($"Liczę SHA-256 dla {item.Name}…"));
            sha = (await AnalysisWorker.Instance.AnalyzeNowAsync(item.FullPath)).Sha256;
        }
        if (sha == null)
        {
            Warn(L.T("Nie udało się policzyć hasha pliku."));
            return;
        }
        Status(L.T("Otwieram VirusTotal (wysłany tylko hash)"));
        Desktop.OpenUrl("https://www.virustotal.com/gui/file/" + sha);
    }

    /// <summary>Pochodzenie pliku: atrybuty, które przeglądarki ustawiają przy pobieraniu (odpowiednik Mark-of-the-Web).</summary>
    public void ShowOrigin(string path)
    {
        var w = new InfoWindow(L.T("Pochodzenie pliku"), PathUtil.Printable(Path.GetFileName(path)));
        var origin = XAttr.Get(path, "user.xdg.origin.url");
        var referrer = XAttr.Get(path, "user.xdg.referrer.url");
        if (origin == null && referrer == null)
        {
            w.AddRow(L.T("Stan"), L.T("Brak informacji o pochodzeniu (plik nie ma atrybutów user.xdg.origin.url)."), copyable: false);
        }
        else
        {
            w.AddRow(L.T("Pobrano z"), origin ?? "");
            w.AddRow(L.T("Strona źródłowa"), referrer ?? "");
            w.AddAction(L.T("Usuń informację o pochodzeniu"), async () =>
            {
                if (!await Dialogs.Confirm(w, L.T("Pochodzenie pliku"), L.T("Usunąć atrybuty user.xdg.origin.url i user.xdg.referrer.url?"), L.T("Usuń"), L.T("Anuluj")))
                    return;
                XAttr.Remove(path, "user.xdg.origin.url");
                XAttr.Remove(path, "user.xdg.referrer.url");
                w.Close();
                _w.RefreshVisiblePanes();
            });
        }
        w.AddNote(L.T("Chrome, Chromium i Firefox zapisują adres pobrania w rozszerzonych atrybutach pliku (xattr). Kopiowanie na pendrive z FAT32 je usuwa."));
        w.Show(_w);
    }

    public void ShowXattrs(string path)
    {
        var w = new InfoWindow(L.T("Rozszerzone atrybuty (xattr)"), PathUtil.Printable(Path.GetFileName(path)));
        var names = XAttr.Names(path);
        if (names.Count == 0) w.AddRow(L.T("Atrybuty"), L.T("Brak rozszerzonych atrybutów."), copyable: false);
        foreach (var n in names) w.AddRow(n, XAttr.Get(path, n) ?? "(dane binarne)");
        w.AddNote(L.T("Linuksowy odpowiednik alternatywnych strumieni danych NTFS. Odczyt w terminalu: getfattr -d \"plik\""));
        w.Show(_w);
    }

    // ---------------------------------------------------------- własne akcje

    public static bool CustomApplies(CustomAction a, List<FileItem> items, bool background)
    {
        if (string.IsNullOrWhiteSpace(a.Program)) return false;
        switch (a.AppliesTo)
        {
            case "background": return background;
            case "folders": return items.Count > 0 && items.All(i => i.IsDirectory);
            case "both": return items.Count > 0;
            default:
                if (items.Count == 0 || items.Any(i => i.IsDirectory)) return false;
                var exts = a.Extensions.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(e => e.StartsWith('.') ? e : "." + e).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return exts.Count == 0 || items.All(i => exts.Contains(Path.GetExtension(i.FullPath)));
        }
    }

    public async void RunCustom(CustomAction a, List<string> targets, string folder)
    {
        var batches = a.MultiMode == "once" ? new List<List<string>> { targets } : targets.Select(p => new List<string> { p }).ToList();
        if (AdminMode.Active)
        {
            if (!await AdminMode.ConfirmRun(_w, a.Name, batches.Select(b =>
                    CustomCommand.Preview(CustomCommand.Expand(a.Program, b, folder), CustomCommand.Expand(a.Arguments, b, folder))))) return;
        }
        else if (a.Confirm)
        {
            var what = targets.Count == 1 ? PathUtil.Printable(Path.GetFileName(targets[0].TrimEnd('/'))) : Fmt.Count(targets.Count);
            if (!await Dialogs.Confirm(_w, L.T("Własna akcja"), L.T($"Uruchomić „{PathUtil.Printable(a.Name)}” dla: {what}?"))) return;
        }
        foreach (var batch in batches)
        {
            var wd = CustomCommand.Expand(a.WorkingDirectory, batch, folder);
            if (!Directory.Exists(wd)) wd = folder;
            try
            {
                // W terminalu z pauzą na końcu; nazwy plików to zawsze dane, nie kawałek polecenia (CustomCommand).
                bool terminal = !a.HideWindow && Desktop.TerminalName != null;
                var command = CustomCommand.Build(a, batch, folder, terminal, L.T("Naciśnij dowolny klawisz…"));
                if (terminal)
                {
                    if (Desktop.RunInTerminal(command, wd, a.Name, pause: false) is { } problem) throw new InvalidOperationException(problem);
                }
                else
                {
                    var psi = new ProcessStartInfo(command[0]) { UseShellExecute = false, WorkingDirectory = wd };
                    foreach (var arg in command.Skip(1)) psi.ArgumentList.Add(arg);
                    Process.Start(psi);
                }
            }
            catch (Exception ex)
            {
                Warn(L.T($"Akcja „{PathUtil.Printable(a.Name)}” nie uruchomiła się:\n{ex.Message}\n\nProgram: {PathUtil.Printable(CustomCommand.Expand(a.Program, batch, folder))}\nArgumenty: {PathUtil.Printable(CustomCommand.Expand(a.Arguments, batch, folder))}"));
                return;
            }
        }
    }

    internal void ShowErrors(string header, IReadOnlyList<string> errors)
    {
        var lines = errors.Take(15).ToList();
        if (errors.Count > 15) lines.Add(L.T($"...i {errors.Count - 15} więcej"));
        Warn(header + "\n\n" + string.Join("\n", lines));
    }
}
