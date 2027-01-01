using Explorer3000.Controls;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using Explorer3000.Dialogs;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Operacje na plikach wywoływane z paneli: przenoszenie, kopiowanie, schowek, usuwanie.</summary>
public sealed partial class Operations
{
    readonly MainWindow _w;

    public Operations(MainWindow window) => _w = window;

    public void Status(string text) => _w.SetStatus(text);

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

    public bool CanPaste => RemoteClipValid() || ClipboardHasFiles() || ClipboardHasImage();

    public static string ArchiveReadOnlyText => L.T("Archiwum jest tylko do odczytu. Wypakuj pliki (skopiuj je do zwykłego folderu) albo utwórz nowe archiwum („Spakuj…”).");

    public void CopyToClipboard(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return;
        _remoteClip = null;
        // Z archiwum: tylko kopiowanie, a ścieżki nie istnieją na dysku - schowek wewnętrzny jak dla serwerów.
        if (cut && paths.Any(Archives.IsEntry))
        {
            Warn(ArchiveReadOnlyText);
            return;
        }
        if (paths.Any(RemotePath.IsRemote) || paths.Any(Archives.IsEntry))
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
            bool all = await TransferAsync(rc.Paths, targetDir, rc.Cut);
            // Po „Anuluj” albo błędzie pliki dalej są wycięte; nowszego schowka nie czyścimy.
            if (rc.Cut && all && RemoteClipValid() && ReferenceEquals(_remoteClip?.Paths, rc.Paths))
            {
                _remoteClip = null;
                try { Clipboard.Clear(); } catch { }
                SetCut(null, null);
            }
            return;
        }
        try
        {
            if (!Clipboard.ContainsFileDropList())
            {
                await PasteImageAsync(targetDir);
                return;
            }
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
        if (!move) return;
        // Wycięte można wkleić tylko raz, ale znika ze schowka dopiero to, co naprawdę się przeniosło. W czasie
        // przenoszenia można było skopiować coś innego - tego nie ruszamy.
        var left = files.Where(PathUtil.Exists).ToList();
        if (left.Count == files.Count || !ClipboardStillCut(files)) return;
        if (left.Count > 0)
        {
            CopyToClipboard(left, cut: true);
            return;
        }
        try { Clipboard.Clear(); } catch { }
        SetCut(null, null);
    }

    // ---------------------------------------------------------- skróty

    /// <summary>Tworzy skróty do elementów w folderze (null: obok każdego z nich). Zwraca ścieżki utworzonych.</summary>
    /// <param name="toast">Bez dymka, gdy nazwa nowego skrótu od razu czeka na wpisanie.</param>
    public async Task<List<string>> CreateShortcutsAsync(IReadOnlyList<string> targets, string? folder, bool toast = true)
    {
        if (targets.Count == 0) return new();
        if (Shortcuts.WhyNot(targets, folder) is { } reason)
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
        List<string> files;
        bool cut;
        try
        {
            if (RemoteClipValid() && _remoteClip is { } rc) (files, cut) = (rc.Paths, rc.Cut);
            else
            {
                files = Clipboard.ContainsFileDropList() ? Clipboard.GetFileDropList().Cast<string>().ToList() : new();
                cut = ClipboardStillCut(files);
            }
        }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się odczytać schowka.\n{ex.Message}"));
            return;
        }
        if (files.Count == 0) Status(L.T("W schowku nie ma plików"));
        else if (cut) Status(L.T("Wycięte pliki można tylko wkleić. Do skrótu użyj „Kopiuj”."));
        else await CreateShortcutsAsync(files, targetDir);
    }

    /// <summary>Wycięte pliki zaraz zmienią miejsce, więc skrót do nich od razu przestałby działać.</summary>
    public bool CanPasteShortcut => RemoteClipValid() ? _remoteClip is { Cut: false } : ClipboardHasFiles() && !HasCut;

    static bool ClipboardStillCut(IReadOnlyList<string> files)
    {
        try
        {
            return Clipboard.ContainsFileDropList() &&
                   Clipboard.GetData("Preferred DropEffect") is MemoryStream ms && ReadEffect(ms) is int fx && (fx & 2) != 0 &&
                   Clipboard.GetFileDropList().Cast<string>().SequenceEqual(files);
        }
        catch
        {
            return false; // schowek zajęty - zostaje, jak jest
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
        static string Describe(IReadOnlyList<string> list) =>
            list.Count == 1 ? L.T($"„{PathUtil.Printable(Path.GetFileName(list[0]))}”") : Fmt.Count(list.Count);
        string what = Describe(paths);
        // Kosz jest albo nie dla każdego elementu osobno (wyniki wyszukiwania, duplikaty z kilku dysków).
        var forever = permanent ? paths : paths.Where(p => !DeleteService.HasRecycleBin(p)).ToList();

        if (forever.Count > 0)
        {
            string which = Describe(forever);
            bool canTrash = permanent && paths.Any(DeleteService.HasRecycleBin);
            string why = permanent ? L.T("Nie trafi do kosza i nie da się tego odzyskać.") : L.T("Ten dysk nie ma kosza, więc nie da się tego odzyskać.");
            switch (await DeleteDialog.AskAsync(_w, L.T("Usuwanie"), DeletePreview.Of(forever), why, canTrash))
            {
                case DeleteAnswer.Cancel: return;
                case DeleteAnswer.Trash:
                    await DeleteAsync(paths, permanent: false);
                    return;
            }

            Status(L.T("Usuwanie..."));
            List<string> errors;
            using (Busy()) errors = await Task.Run(() => DeleteService.DeletePermanently(forever));
            Status(errors.Count == 0 ? L.T($"Trwale usunięto {which}") : L.T($"Usuwanie zakończone, błędy: {errors.Count}"));
            _w.RefreshVisiblePanes();
            if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
            paths = paths.Except(forever).ToList(); // reszta zwyczajnie do Kosza
            if (paths.Count == 0) return;
            what = Describe(paths);
        }

        var refused = new List<string>();
        using (Busy()) paths = await Task.Run(() => DeleteService.WithoutMounted(paths, refused));
        if (paths.Count > 0) what = Describe(paths);
        var (ok, errs) = paths.Count > 0 ? DeleteService.Instance.Stage(paths) : (0, []);
        errs.InsertRange(0, refused);
        if (ok > 0)
        {
            // Poprzednie usunięcie trafia teraz do Kosza - jego cofnięcie przywróci je stamtąd.
            PushUndo(new TrashUndo(DeleteService.Instance.LastTrashed()));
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
        string what = paths.Count == 1 ? L.T($"„{PathUtil.Printable(RemotePath.Name(paths[0]))}”") : Fmt.Count(paths.Count);
        if (await DeleteDialog.AskAsync(_w, L.T("Usuwanie z serwera"), DeletePreview.OfRemote(paths), L.T("Na serwerze nie ma kosza, więc nie da się tego odzyskać.")) != DeleteAnswer.Forever) return;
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
            PushUndo(RenameUndo.Of(result.Done));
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
    /// Zmiana nazw z „zastąp starszy plik”: starsze pliki do Kosza (z cofaniem jak Delete), potem nazwy.
    /// Ctrl+Z cofa jedno i drugie. Bez plików do Kosza - zwykła <see cref="Rename"/>.
    /// </summary>
    public async Task<int> RenameReplacingOlderAsync(ReplacePlan plan)
    {
        if (plan.ToTrash.Count == 0) return Rename(plan.Steps);
        // Bez Kosza (dysk sieciowy, wymienny) nie zastępujemy - starszy zniknąłby na zawsze.
        var noBin = plan.ToTrash.Where(p => !DeleteService.HasRecycleBin(p)).ToHashSet(PathUtil.Comparer);
        var errors = noBin.Select(p => L.T($"{Path.GetFileName(p)}: ten dysk nie ma Kosza - nie zastąpiono")).ToList();
        var toTrash = plan.ToTrash.Where(p => !noBin.Contains(p)).ToList();
        var (ok, errs) = toTrash.Count > 0 ? DeleteService.Instance.Stage(toTrash) : (0, new List<string>());
        errors.AddRange(errs);
        var batch = ok > 0 ? DeleteService.Instance.LastBatch : null;
        var trashed = batch?.Select(s => s.OriginalPath).ToHashSet(PathUtil.Comparer) ?? new HashSet<string>(PathUtil.Comparer);
        // Starszy plik nie poszedł do Kosza - jego nazwy nie przejmujemy (nic nie zostaje nadpisane).
        var steps = plan.Steps.Where(s => !plan.ToTrash.Contains(s.To, PathUtil.Comparer) || trashed.Contains(s.To)).ToList();
        var result = await Task.Run(() => Renamer.Apply(steps));
        errors.AddRange(result.Errors);
        if (batch != null || result.Done.Count > 0)
        {
            PushUndo(ReplaceUndo.Of(result.Done, batch != null ? DeleteService.Instance.LastTrashed() : []));
            var text = BatchRename.ReplaceMessage(result.Done, trashed.ToList());
            _w.ShowToast(text, L.T("Cofnij"), Undo);
            Status(text + L.T(" (Ctrl+Z cofa)"));
        }
        _w.RefreshVisiblePanes();
        if (errors.Count > 0) ShowErrors(L.T("Nie wszystkie nazwy udało się zmienić:"), errors);
        return result.Done.Count;
    }

    /// <summary>
    /// „pc (1).txt” → „pc.txt”, gdy „pc.txt” już jest (przeglądarka dopisała „(1)”): pytanie, czy zastąpić starszy
    /// plik. Starszy idzie do Kosza, nowszy zostaje pod tą nazwą; Ctrl+Z cofa całość.
    /// </summary>
    public async Task<bool> ConfirmReplaceOlderAsync(ReplacePlan plan, bool occupantIsOlder, string newName)
    {
        var shown = PathUtil.Printable(newName);
        var text = occupantIsOlder
            ? L.T($"Plik „{shown}” już istnieje i jest starszy.\n\nZastąpić go? Starszy plik trafi do kosza (Ctrl+Z cofa).")
            : L.T($"Plik „{shown}” już istnieje i jest nowszy.\n\nZostawić nowszy? Ten plik (starszy) trafi do kosza (Ctrl+Z cofa).");
        // Przycisk odpowiada na pytanie z treści: gdy starszy jest zmieniany plik, niczego się tu nie „zastępuje”.
        var yes = occupantIsOlder ? L.T("Zastąp starszy plik") : L.T("Zostaw nowszy");
        if (!Pieces.Confirm(_w, L.T("Plik o tej nazwie już istnieje"), text, yes, L.T("Anuluj"))) return false;
        await RenameReplacingOlderAsync(plan);
        return true;
    }

    // ---------------------------------------------------------- komunikaty

    public void Warn(string message) =>
        MessageBox.Show(_w, message, "Explorer3000", MessageBoxButton.OK, MessageBoxImage.Warning);

    public void ShowErrors(string header, IReadOnlyList<string> errors)
    {
        var lines = errors.Take(15).ToList();
        if (errors.Count > 15) lines.Add(L.T($"...i {errors.Count - 15} więcej"));
        Warn(header + "\n\n" + string.Join("\n", lines));
    }
}
