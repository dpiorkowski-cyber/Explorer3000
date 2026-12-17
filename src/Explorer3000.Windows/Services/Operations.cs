using System.Collections.Specialized;
using System.IO;
using System.Windows;
using Explorer3000.Dialogs;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Operacje na plikach wywoływane z paneli: przenoszenie, kopiowanie, schowek, usuwanie.</summary>
public sealed class Operations
{
    readonly MainWindow _w;

    public Operations(MainWindow window) => _w = window;

    public void Status(string text) => _w.SetStatus(text);
    public void SaveConfig() => _w.ScheduleSave();
    public void RefreshPanes() => _w.RefreshVisiblePanes();
    public void Prompt(string text, params (string Label, Action Action)[] buttons) => _w.ShowPrompt(text, buttons);
    public Controls.ProgressCard StartProgress(string title, int delayMs = 0) => _w.StartProgress(title, delayMs);

    // ---------------------------------------------------------- przypięte foldery

    public bool IsPinned(string path) => _w.IsPinned(path);
    public void Pin(string path) => _w.PinFolder(path);
    public void Unpin(string path) => _w.UnpinFolder(path);
    public bool IsFavorite(string path) => _w.IsFavorite(path);
    public void AddFavorites(IReadOnlyList<string> paths) => _w.AddFavorites(paths);
    public void AddToSync(string folder) => _w.AddToSync(folder);
    public void RemoveFavorite(string path) => _w.RemoveFavorite(path);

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
        if (conflicts.Count > 0)
        {
            var dlg = new ConflictDialog(conflicts, plan.Steps.Count, plan.TargetDir) { Owner = _w };
            if (dlg.ShowDialog() != true)
            {
                Status(L.T("Anulowano"));
                return;
            }
        }

        // Okno postępu jak w synchronizacji. Kiedy się pokazuje - ⚙ „Okno postępu kopiowania…”: zawsze, nigdy albo
        // według kryteriów (rozmiar / liczba plików po policzeniu, a przy wolnym dysku po 2 s).
        var mode = App.Config.TransferProgress;
        string what = sources.Count == 1 ? L.T($"„{Path.GetFileName(sources[0].TrimEnd('\\', '/'))}”") : Fmt.Count(sources.Count);
        var progressDlg = new Dialogs.TransferProgressDialog(noun, what, PathUtil.DisplayName(plan.TargetDir), App.Config, _w.ScheduleSave) { Owner = _w };
        bool finished = false;
        void ShowProgress()
        {
            if (!finished && mode != TransferProgressMode.Never && !progressDlg.IsVisible) progressDlg.Show();
        }
        var showTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(AppConfig.TransferProgressSlowSeconds) };
        showTimer.Tick += (_, _) =>
        {
            showTimer.Stop();
            ShowProgress();
        };
        if (mode == TransferProgressMode.Always) ShowProgress();
        else if (mode == TransferProgressMode.Criteria) showTimer.Start();
        var progress = new Progress<Services.Sync.SyncProgress>(p =>
        {
            if (finished) return;
            progressDlg.Report(p);
            Status($"{noun}: {p.ItemsDone}/{p.ItemsTotal}");
        });

        TransferResult result;
        try
        {
            var size = await Task.Run(() => Transfer.Measure(plan, progressDlg.Token));
            if (App.Config.TransferProgressMeets(size.Bytes, size.Items)) ShowProgress();
            progressDlg.Started();
            result = await Task.Run(() => Transfer.Execute(plan, progress, progressDlg.Token, size));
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
            PushUndo(new TransferUndo(isMove, result.Completed, PathUtil.DisplayName(plan.TargetDir)));
            _w.ShowToast($"{summary} → {PathUtil.DisplayName(plan.TargetDir)}", L.T("Cofnij"), Undo);
            summary += L.T(" (Ctrl+Z cofa)");
        }
        Status(summary);
        _w.RefreshVisiblePanes();

        // Okno postępu zostaje z podsumowaniem (i błędami), chyba że zamyka się samo; gdy się nie pokazało - osobne okno z błędami.
        bool shown = progressDlg.Done(summary, result.Errors.Count == 0 && !result.Cancelled, result.Bytes, result.Done, result.Duration, result.Errors);
        if (result.Errors.Count > 0 && !shown)
            ShowErrors(L.T($"{noun} zakończone z błędami:"), result.Errors);
    }

    /// <summary>
    /// Kopiowanie albo przenoszenie z udziałem serwera (wysyłanie, pobieranie, między serwerami).
    /// Bez cofania Ctrl+Z: na serwerze nie ma Kosza. Oryginały lokalne przy przenoszeniu idą do Kosza.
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
            var answer = MessageBox.Show(_w,
                L.T($"W folderze docelowym są już pliki o tych samych nazwach: {Fmt.Count(plan.Conflicts)}.\n\nTak - zastąp je\nNie - pomiń je, skopiuj resztę\nAnuluj - nic nie rób"),
                noun, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (answer == MessageBoxResult.Cancel || card.Token.IsCancellationRequested)
            {
                Status(L.T("Anulowano"));
                return;
            }
            overwrite = answer == MessageBoxResult.Yes;
        }

        bool finished = false;
        var progress = new Progress<(long Bytes, long Total, string Name)>(p =>
        {
            if (finished) return;
            var pct = p.Total > 0 ? $" {p.Bytes * 100 / p.Total}%" : "";
            Status(L.T($"{noun}:{pct} {p.Name} ({Fmt.Size(p.Bytes)} z {Fmt.Size(p.Total)})"));
            card.Report(L.T($"{p.Name} · {Fmt.Size(p.Bytes)} z {Fmt.Size(p.Total)}{pct}"), p.Total > 0 ? (double)p.Bytes / p.Total : null);
        });
        Task DeleteLocal(IReadOnlyList<string> paths) => _w.Dispatcher.InvokeAsync(() =>
        {
            var (_, errs) = DeleteService.Instance.Stage(paths);
            if (errs.Count > 0) ShowErrors(L.T("Skopiowano, ale nie udało się usunąć oryginałów:"), errs);
        }).Task;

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

    // ---------------------------------------------------------- schowek

    /// <summary>
    /// Pliki z serwera w schowku: lista w aplikacji, a w schowku systemowym ich adresy jako tekst
    /// (Eksplorator nie umie wkleić sftp://). Ważna, dopóki nikt inny nie zmienił schowka
    /// (numer kolejny schowka Windows się nie zmienił).
    /// </summary>
    (List<string> Paths, bool Cut, uint Sequence, string Text)? _remoteClip;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();

    /// <summary>Ważne, dopóki nikt nie zmienił schowka albo wciąż są w nim nasze adresy (menedżery schowka potrafią go przepisać).</summary>
    bool RemoteClipValid()
    {
        if (_remoteClip is not { } rc) return false;
        if (GetClipboardSequenceNumber() == rc.Sequence) return true;
        try { return Clipboard.ContainsText() && Clipboard.GetText() == rc.Text; }
        catch { return false; }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    static extern bool OpenClipboard(IntPtr owner);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool CloseClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EmptyClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr GlobalLock(IntPtr mem);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GlobalUnlock(IntPtr mem);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr GlobalFree(IntPtr mem);

    /// <summary>
    /// Tekst do schowka wprost przez Win32 (bez OleFlushClipboard z WPF, który przegrywa z programami
    /// czytającymi schowek zaraz po zmianie). Kilka prób, gdy schowek jest chwilowo otwarty gdzie indziej.
    /// </summary>
    public bool SetClipboardText(string text)
    {
        var owner = new System.Windows.Interop.WindowInteropHelper(_w).EnsureHandle();
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (!OpenClipboard(owner))
            {
                Thread.Sleep(50);
                continue;
            }
            try
            {
                EmptyClipboard();
                var bytes = (text.Length + 1) * 2;
                var mem = GlobalAlloc(0x0002 /* GMEM_MOVEABLE */, (UIntPtr)bytes);
                if (mem == IntPtr.Zero) return false;
                var ptr = GlobalLock(mem);
                var chars = (text + "\0").ToCharArray();
                System.Runtime.InteropServices.Marshal.Copy(chars, 0, ptr, chars.Length);
                GlobalUnlock(mem);
                if (SetClipboardData(13 /* CF_UNICODETEXT */, mem) == IntPtr.Zero)
                {
                    GlobalFree(mem);
                    return false;
                }
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }
        return false;
    }

    public bool CanPaste => RemoteClipValid() || ClipboardHasFiles();

    public static string ArchiveReadOnlyText => L.T("Archiwum jest tylko do odczytu. Wypakuj pliki (skopiuj je do zwykłego folderu) albo utwórz nowe archiwum („Spakuj…”).");

    public void CopyToClipboard(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return;
        _remoteClip = null;
        // Z archiwum: tylko kopiowanie, a ścieżki nie istnieją na dysku - schowek wewnętrzny jak dla serwerów.
        if (cut && paths.Any(Archives.IsInside))
        {
            Warn(ArchiveReadOnlyText);
            return;
        }
        if (paths.Any(RemotePath.IsRemote) || paths.Any(Archives.IsInside))
        {
            // Adresy jako tekst w schowku systemowym (do wklejenia np. w terminalu). Schowek bywa chwilowo
            // zajęty przez inny program - kilka prób, a gdy się nie uda, kopiowanie i tak działa w aplikacji.
            var text = string.Join(Environment.NewLine, paths);
            SetClipboardText(text);
            _remoteClip = (paths.ToList(), cut, GetClipboardSequenceNumber(), text);
            SetCut(cut ? paths : null, null);
            Status(cut ? L.T($"Wycięto {Fmt.Count(paths.Count)}") : L.T($"Skopiowano do schowka {Fmt.Count(paths.Count)}"));
            return;
        }
        try
        {
            var files = new StringCollection();
            files.AddRange(paths.ToArray());
            var data = new DataObject();
            data.SetFileDropList(files);
            // Ten sam format co Explorer: 2 = wytnij, 5 = kopiuj. Dzięki temu działa też wklejanie w Explorerze.
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
            // Schowek bywa na chwilę otwarty przez inny program (historia schowka, menedżery schowka): kilka prób.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Clipboard.SetDataObject(data, true);
                    break;
                }
                catch (System.Runtime.InteropServices.COMException) when (attempt < 5)
                {
                    Thread.Sleep(60);
                }
            }
            SetCut(cut ? paths : null, cut ? data : null);
            Status(cut ? L.T($"Wycięto {Fmt.Count(paths.Count)}") : L.T($"Skopiowano do schowka {Fmt.Count(paths.Count)}"));
        }
        catch (Exception ex)
        {
            Warn(L.T($"Schowek jest zajęty przez inny program.\n{ex.Message}"));
        }
    }

    public static bool ClipboardHasFiles()
    {
        try { return Clipboard.ContainsFileDropList(); }
        catch { return false; }
    }

    public async Task PasteAsync(string targetDir)
    {
        List<string> files;
        bool move = false;
        if (RemoteClipValid() && _remoteClip is { } rc)
        {
            await TransferAsync(rc.Paths, targetDir, rc.Cut);
            if (rc.Cut)
            {
                _remoteClip = null;
                try { Clipboard.Clear(); } catch { }
                SetCut(null, null);
            }
            return;
        }
        try
        {
            if (!Clipboard.ContainsFileDropList()) return;
            files = Clipboard.GetFileDropList().Cast<string>().ToList();
            if (Clipboard.GetData("Preferred DropEffect") is MemoryStream ms)
            {
                var buf = new byte[4];
                if (ms.Read(buf, 0, 4) == 4)
                {
                    int effect = BitConverter.ToInt32(buf, 0);
                    move = (effect & 2) != 0 && (effect & 1) == 0;
                }
            }
        }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się odczytać schowka.\n{ex.Message}"));
            return;
        }

        await TransferAsync(files, targetDir, move);
        if (move)
        {
            try { Clipboard.Clear(); } catch { }
            SetCut(null, null);
        }
    }

    // ---------------------------------------------------------- wycięte (Ctrl+X)

    HashSet<string> _cut = new(StringComparer.OrdinalIgnoreCase);

    public bool HasCut => _cut.Count > 0;
    public bool IsCut(string path) => _cut.Count > 0 && _cut.Contains(path);

    void SetCut(IReadOnlyList<string>? paths, DataObject? data)
    {
        if (paths == null && _cut.Count == 0) return;
        _cut = paths == null ? new(StringComparer.OrdinalIgnoreCase) : new(paths, StringComparer.OrdinalIgnoreCase);
        _w.UpdateCutMarks();
    }

    /// <summary>
    /// Po powrocie do okna: jeśli w schowku nie ma już tych wyciętych plików (inny program coś skopiował,
    /// Explorer je wkleił), zdejmij wyszarzenie.
    /// </summary>
    public void CheckClipboard()
    {
        if (_cut.Count == 0) return;
        if (_remoteClip != null)
        {
            if (!RemoteClipValid())
            {
                _remoteClip = null;
                SetCut(null, null);
            }
            return;
        }
        bool still;
        try
        {
            still = Clipboard.ContainsFileDropList() &&
                    Clipboard.GetData("Preferred DropEffect") is MemoryStream ms && ReadEffect(ms) is int fx && (fx & 2) != 0 &&
                    Clipboard.GetFileDropList().Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(_cut);
        }
        catch
        {
            return; // schowek zajęty - sprawdzimy następnym razem
        }
        if (!still) SetCut(null, null);
    }

    static int? ReadEffect(MemoryStream ms)
    {
        var buf = new byte[4];
        ms.Position = 0;
        return ms.Read(buf, 0, 4) == 4 ? BitConverter.ToInt32(buf, 0) : null;
    }

    // ---------------------------------------------------------- usuwanie

    public async Task DeleteAsync(IReadOnlyList<string> paths, bool permanent)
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
        bool hasBin = DeleteService.HasRecycleBin(paths[0]);

        if (permanent || !hasBin)
        {
            string msg = permanent
                ? L.T($"Trwale usunąć {what}?\n\nTej operacji nie da się cofnąć.")
                : L.T($"Ten dysk nie ma Kosza.\n\nUsunąć {what} na stałe? Tej operacji nie da się cofnąć.");
            if (MessageBox.Show(_w, msg, L.T("Usuwanie"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            Status(L.T("Usuwanie..."));
            var errors = await Task.Run(() => DeleteService.DeletePermanently(paths));
            Status(errors.Count == 0 ? L.T($"Trwale usunięto {what}") : L.T($"Usuwanie zakończone, błędy: {errors.Count}"));
            _w.RefreshVisiblePanes();
            if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
            return;
        }

        var (ok, errs) = DeleteService.Instance.Stage(paths);
        if (ok > 0)
        {
            // Poprzednie usunięcie trafia teraz do Kosza - jego cofnięcie przywróci je stamtąd.
            PushUndo(new DeleteUndo(DeleteService.Instance.LastBatch!, DeleteService.Instance.LastBatchUtc));
            string text = ok == 1 && paths.Count == 1 ? L.T($"Usunięto {what}") : L.T($"Usunięto {Fmt.Count(ok)}");
            _w.ShowToast(text, L.T("Cofnij"), Undo);
            Status(text + L.T(" (Ctrl+Z cofa)"));
        }
        _w.RefreshVisiblePanes();
        if (errs.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errs);
    }

    /// <summary>Na serwerze nie ma Kosza: zawsze trwałe usunięcie, po potwierdzeniu.</summary>
    async Task DeleteRemoteAsync(IReadOnlyList<string> paths)
    {
        string what = paths.Count == 1 ? L.T($"„{RemotePath.Name(paths[0])}”") : Fmt.Count(paths.Count);
        if (MessageBox.Show(_w, L.T($"Usunąć {what} z serwera?\n\nNa serwerze nie ma Kosza - tego nie da się cofnąć."), L.T("Usuwanie"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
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
                catch (Exception ex)
                {
                    errors.Add($"{RemotePath.Name(p)}: {ex.Message}");
                }
            }
        }
        Status(cancelled ? L.T($"Usuwanie przerwane: usunięto {deleted} z {Fmt.Count(paths.Count)} (przerwany folder mógł zostać usunięty częściowo)")
            : errors.Count == 0 ? L.T($"Usunięto {what}") : L.T($"Usuwanie zakończone, błędy: {errors.Count}"));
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

    // ---------------------------------------------------------- cofanie (Ctrl+Z)

    abstract record UndoEntry;
    sealed record RenameUndo(List<RenameStep> Done) : UndoEntry;
    sealed record DeleteUndo(IReadOnlyList<DeleteService.Staged> Batch, DateTime DeletedUtc) : UndoEntry;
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

    /// <summary>Ponawia ostatnio cofniętą operację: zmianę nazw, usunięcie, przeniesienie albo kopiowanie.</summary>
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

    /// <summary>Cofa ostatnią operację: usunięcie (do minuty), przeniesienie albo kopiowanie.</summary>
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
            case DeleteUndo d:
            {
                Status(L.T("Przywracanie..."));
                var (ok, errors, restored) = await DeleteService.Instance.UndoAsync(d.Batch, d.DeletedUtc);
                if (restored.Count > 0) PushRedo(new DeleteRedo(restored));
                _w.ShowToast(L.T($"Przywrócono {Fmt.Count(ok)}"), L.T("Ponów"), Redo);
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

    // ---------------------------------------------------------- komunikaty

    public void Warn(string message) =>
        MessageBox.Show(_w, message, "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Warning);

    void ShowErrors(string header, List<string> errors)
    {
        var lines = errors.Take(15).ToList();
        if (errors.Count > 15) lines.Add(L.T($"...i {errors.Count - 15} więcej"));
        Warn(header + "\n\n" + string.Join("\n", lines));
    }
}
