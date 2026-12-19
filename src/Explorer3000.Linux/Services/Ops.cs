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

    public async Task TransferAsync(IReadOnlyList<string> sources, string targetDir, bool isMove)
    {
        if (sources.Count == 0) return;
        // Archiwa są tylko do odczytu (decyzja D1): do archiwum nic nie trafia, z archiwum tylko kopia (wypakowanie
        // do folderu tymczasowego, potem zwykłe kopiowanie z konfliktami, postępem i Cofnij).
        if (Archives.IsInside(targetDir))
        {
            Warn(ArchiveReadOnlyText);
            return;
        }
        if (sources.Any(Archives.IsInside))
        {
            if (await ArchiveUi.ExtractToTempAsync(sources) is not { } extracted) return;
            try { await TransferAsync(extracted.Paths, targetDir, isMove: false); }
            finally { ArchiveUi.TryDelete(extracted.Temp); }
            return;
        }
        if (RemoteTransfer.Involves(sources, targetDir))
        {
            await TransferRemoteAsync(sources, targetDir, isMove);
            return;
        }
        if (!Directory.Exists(targetDir))
        {
            Warn(L.T("Folder docelowy nie istnieje."));
            return;
        }
        string noun = isMove ? L.T("Przenoszenie") : L.T("Kopiowanie");
        Status(L.T($"{noun}: przygotowanie..."));

        TransferPlan plan;
        try
        {
            plan = await Task.Run(() => Transfer.Plan(sources, targetDir, isMove, CancellationToken.None));
        }
        catch (Exception ex)
        {
            Status(L.T("Gotowe"));
            Warn(ex.Message);
            return;
        }
        if (plan.Steps.Count == 0)
        {
            Status(L.T("Nic do zrobienia"));
            return;
        }

        var conflicts = plan.Steps.Where(s => s.IsConflict).ToList();
        if (conflicts.Count > 0 && !await Dialogs.Conflicts(_w, conflicts, plan.Steps.Count, plan.TargetDir))
        {
            Status(L.T("Anulowano"));
            return;
        }

        // Okno postępu jak w synchronizacji. Kiedy się pokazuje - ⚙ „Okno postępu kopiowania…”: zawsze, nigdy albo
        // według kryteriów (rozmiar / liczba plików po policzeniu, a przy wolnym dysku po 2 s).
        var mode = App.Config.TransferProgress;
        string what = sources.Count == 1 ? L.T($"„{Path.GetFileName(sources[0].TrimEnd('/'))}”") : Fmt.Count(sources.Count);
        var progressWindow = new TransferProgressWindow(noun, what, PathUtil.DisplayName(plan.TargetDir), App.Config, Save);
        bool finished = false;
        void ShowProgress()
        {
            if (!finished && mode != TransferProgressMode.Never && !progressWindow.IsVisible) progressWindow.Show(_w);
        }
        var showTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(AppConfig.TransferProgressSlowSeconds) };
        showTimer.Tick += (_, _) =>
        {
            showTimer.Stop();
            ShowProgress();
        };
        if (mode == TransferProgressMode.Always) ShowProgress();
        else if (mode == TransferProgressMode.Criteria) showTimer.Start();
        var progress = new Progress<Explorer3000.Services.Sync.SyncProgress>(p =>
        {
            if (finished) return;
            progressWindow.Report(p);
            Status($"{noun}: {p.ItemsDone}/{p.ItemsTotal}");
        });

        TransferResult result;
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

        var summary = isMove ? L.T($"Przeniesiono {Fmt.Count(result.Done)}") : L.T($"Skopiowano {Fmt.Count(result.Done)}");
        if (result.Bytes > 0) summary += $" ({Fmt.Size(result.Bytes)})";
        if (result.Skipped > 0) summary += L.T($", pominięto {result.Skipped}");
        if (result.Errors.Count > 0) summary += L.T($", błędy: {result.Errors.Count}");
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
        bool shown = progressWindow.Done(summary, result.Errors.Count == 0 && !result.Cancelled, result.Bytes, result.Done, result.Duration, result.Errors);
        if (result.Errors.Count > 0 && !shown) ShowErrors(L.T($"{noun} zakończone z błędami:"), result.Errors);
    }

    /// <summary>
    /// Kopiowanie albo przenoszenie z udziałem serwera (wysyłanie, pobieranie, między serwerami).
    /// Bez cofania Ctrl+Z: na serwerze nie ma kosza. Oryginały lokalne przy przenoszeniu idą do kosza.
    /// </summary>
    async Task TransferRemoteAsync(IReadOnlyList<string> sources, string targetDir, bool isMove)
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
            return;
        }
        catch (Exception ex)
        {
            Status(L.T("Gotowe"));
            Warn(ex.Message);
            return;
        }
        if (plan.Steps.Count == 0)
        {
            Status(L.T("Nic do zrobienia"));
            return;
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
                return;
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
            return;
        }
        finished = true;
        card.Dispose();
        var summary = RemoteTransfer.Summary(result, isMove, targetName);
        Status(summary);
        if (result.Cancelled) _w.ShowToast(summary, null, null);
        _w.RefreshVisiblePanes();
        if (RemoteTransfer.IncompleteWarning(result) is { } warning) Warn(warning);
        if (result.Errors.Count > 0) ShowErrors(L.T($"{noun} zakończone z błędami:"), result.Errors);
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
                catch (OperationCanceledException) when (card.Token.IsCancellationRequested)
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
        if (cut && paths.Any(Archives.IsInside))
        {
            Warn(ArchiveReadOnlyText);
            return;
        }
        SetClipboardFiles(paths, cut);
        Status(cut ? L.T($"Wycięto {Fmt.Count(paths.Count)}") : L.T($"Skopiowano do schowka {Fmt.Count(paths.Count)}"));
        try
        {
            if (SystemClipboard is not { } clip) { }
            // Ścieżek w archiwum nie ma na dysku: inne programy dostają je jak adresy z serwera (tekst), aplikacja - całe.
            else if (paths.Any(RemotePath.IsRemote) || paths.Any(Archives.IsInside)) await FileClipboard.SetRemoteAsync(clip, paths, cut);
            else await FileClipboard.SetAsync(clip, paths, cut, string.Join("\n", paths));
        }
        catch { }
    }

    void SetClipboardFiles(IReadOnlyList<string>? paths, bool cut)
    {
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
        (List<string> Paths, bool Cut)? files;
        try
        {
            files = await FileClipboard.GetAsync(clip);
        }
        catch
        {
            return false;
        }
        if (files is { } f)
        {
            if (!f.Paths.SequenceEqual(ClipboardPaths) || f.Cut != ClipboardCut) SetClipboardFiles(f.Paths, f.Cut);
        }
        else if (ClipboardPaths.Count > 0)
        {
            SetClipboardFiles(null, false); // w schowku jest już co innego (tekst, obraz) albo nic
        }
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

    public static bool ClipboardHasFiles => ClipboardPaths.Count > 0;
    public bool CanPaste => ClipboardHasFiles;

    public async Task PasteAsync(string targetDir)
    {
        await SyncFromSystemClipboard();
        if (ClipboardPaths.Count == 0)
        {
            Status(L.T("W schowku nie ma plików"));
            return;
        }
        var files = ClipboardPaths.ToList();
        bool move = ClipboardCut;
        await TransferAsync(files, targetDir, move);
        if (move)
        {
            // Wycięte można wkleić tylko raz - jak w Nemo, schowek systemu też jest czyszczony.
            SetClipboardFiles(null, false);
            try
            {
                if (SystemClipboard is { } clip) await clip.ClearAsync();
            }
            catch { }
        }
    }

    // ---------------------------------------------------------- kosz i usuwanie

    /// <param name="trashOnly">Tylko do kosza: bez propozycji trwałego usunięcia, gdy kosz zawiedzie (okno duplikatów).</param>
    public async Task DeleteAsync(IReadOnlyList<string> paths, bool permanent, bool trashOnly = false)
    {
        if (paths.Count == 0) return;
        if (paths.Any(Archives.IsInside))
        {
            Warn(ArchiveReadOnlyText);
            return;
        }
        if (paths.Any(RemotePath.IsRemote))
        {
            await DeleteRemoteAsync(paths);
            return;
        }
        string what = paths.Count == 1 ? L.T($"„{Path.GetFileName(paths[0])}”") : Fmt.Count(paths.Count);

        if (permanent)
        {
            if (!await Dialogs.Confirm(_w, L.T("Usuwanie"), L.T($"Trwale usunąć {what}?\n\nTej operacji nie da się cofnąć."), L.T("Usuń trwale"), L.T("Anuluj")))
                return;
            Status(L.T("Usuwanie..."));
            var errors = await Task.Run(() => DeletePermanently(paths));
            Status(errors.Count == 0 ? L.T($"Trwale usunięto {what}") : L.T($"Usuwanie zakończone, błędy: {errors.Count}"));
            _w.RefreshVisiblePanes();
            if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
            return;
        }

        var entries = new List<Trash.Entry>();
        var failed = new List<string>();
        var messages = new List<string>();
        await Task.Run(() =>
        {
            foreach (var p in paths)
            {
                try
                {
                    entries.Add(Trash.MoveToTrash(p));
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

    // ---------------------------------------------------------- cofanie (Ctrl+Z)

    abstract record UndoEntry;
    sealed record RenameUndo(List<RenameStep> Done) : UndoEntry;
    sealed record TrashUndo(List<Trash.Entry> Entries) : UndoEntry;
    sealed record TransferUndo(bool IsMove, List<TransferDone> Steps, string TargetName) : UndoEntry;

    /// <summary>Cofnięta operacja do ponowienia (Ctrl+Y).</summary>
    abstract record RedoEntry;
    sealed record RenameRedo(List<RenameStep> Steps) : RedoEntry;
    sealed record DeleteRedo(List<string> Paths) : RedoEntry;
    sealed record TransferRedo(bool IsMove, List<TransferDone> Steps, string TargetName) : RedoEntry;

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
                case TransferRedo t:
                {
                    Status(t.IsMove ? L.T("Ponawianie przeniesienia...") : L.T("Ponawianie kopiowania..."));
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
                        errors.Add($"{Path.GetFileName(e.Original)}: {ex.Message}");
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
            case TransferUndo t:
            {
                Status(t.IsMove ? L.T("Cofanie przeniesienia...") : L.T("Cofanie kopiowania..."));
                var result = await Task.Run(() => Transfer.Undo(t.IsMove, t.Steps));
                if (result.Completed.Count > 0) PushRedo(new TransferRedo(t.IsMove, result.Completed, t.TargetName));
                var text = t.IsMove
                    ? L.T($"Cofnięto przeniesienie do „{t.TargetName}”: {Fmt.Count(result.Done)} wróciło na miejsce")
                    : L.T($"Cofnięto kopiowanie do „{t.TargetName}”: usunięto {Fmt.Count(result.Done)} kopii");
                if (result.Skipped > 0) text += L.T($", pominięto {result.Skipped} (zastąpiły istniejące pliki)");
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
                if (Directory.Exists(p) && !new DirectoryInfo(p).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    Directory.Delete(p, recursive: true);
                else
                    File.Delete(p); // dowiązanie symboliczne usuwamy jako plik, bez wchodzenia do celu
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(p)}: {ex.Message}");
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
        var w = new InfoWindow(L.T("Hash pliku"), Path.GetFileName(path));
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
        var w = new InfoWindow(L.T("Pochodzenie pliku"), Path.GetFileName(path));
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
        var w = new InfoWindow(L.T("Rozszerzone atrybuty (xattr)"), Path.GetFileName(path));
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
        if (a.Confirm)
        {
            var what = targets.Count == 1 ? Path.GetFileName(targets[0].TrimEnd('/')) : Fmt.Count(targets.Count);
            if (!await Dialogs.Confirm(_w, L.T("Własna akcja"), L.T($"Uruchomić „{a.Name}” dla: {what}?"))) return;
        }
        var batches = a.MultiMode == "once" ? new List<List<string>> { targets } : targets.Select(p => new List<string> { p }).ToList();
        foreach (var batch in batches)
        {
            var program = Expand(a.Program, batch, folder);
            var args = Expand(a.Arguments, batch, folder);
            var wd = Expand(a.WorkingDirectory, batch, folder);
            if (!Directory.Exists(wd)) wd = folder;
            try
            {
                if (a.RunAsAdmin)
                {
                    args = $"\"{program}\" {args}";
                    program = "pkexec";
                }
                if (!a.HideWindow && Desktop.TerminalName != null)
                {
                    // W terminalu, z pauzą na końcu, żeby było widać wynik.
                    // Argumenty własnej akcji to z założenia tekst dla powłoki ({paths} w cudzysłowach), więc bash -c.
                    var command = $"{QuoteSh(program)} {args}; echo; read -n1 -r -p {QuoteSh(L.T("Naciśnij dowolny klawisz…"))}";
                    if (Desktop.RunInTerminal(["bash", "-c", command], wd, a.Name, pause: false) is { } problem) throw new InvalidOperationException(problem);
                }
                else
                {
                    Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false, WorkingDirectory = wd });
                }
            }
            catch (Exception ex)
            {
                Warn(L.T($"Akcja „{a.Name}” nie uruchomiła się:\n{ex.Message}\n\nProgram: {program}\nArgumenty: {args}"));
                return;
            }
        }
    }

    static string QuoteSh(string s) => "'" + s.Replace("'", "'\\''") + "'";

    static string Expand(string template, List<string> batch, string folder)
    {
        var first = batch.Count > 0 ? batch[0] : folder;
        var name = Path.GetFileName(first.TrimEnd('/'));
        return template
            .Replace("{paths}", string.Join(" ", batch.Select(p => $"\"{p}\"")))
            .Replace("{path}", first)
            .Replace("{dir}", folder)
            .Replace("{nameNoExt}", Path.GetFileNameWithoutExtension(name))
            .Replace("{name}", name)
            .Replace("{ext}", Path.GetExtension(name));
    }

    void ShowErrors(string header, List<string> errors)
    {
        var lines = errors.Take(15).ToList();
        if (errors.Count > 15) lines.Add(L.T($"...i {errors.Count - 15} więcej"));
        Warn(header + "\n\n" + string.Join("\n", lines));
    }
}
