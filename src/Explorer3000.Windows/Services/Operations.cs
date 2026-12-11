using System.Collections.Specialized;
using System.IO;
using System.Windows;
using Explorer3000.Dialogs;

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
        if (!Directory.Exists(targetDir))
        {
            Warn("Folder docelowy nie istnieje.");
            return;
        }

        string noun = isMove ? "Przenoszenie" : "Kopiowanie";
        Status($"{noun}: przygotowanie...");

        TransferPlan plan;
        try
        {
            plan = await Task.Run(() => Transfer.Plan(sources, targetDir, isMove, CancellationToken.None));
        }
        catch (Exception ex)
        {
            Status("Gotowe");
            Warn(ex.Message);
            return;
        }

        if (plan.Steps.Count == 0)
        {
            Status("Nic do zrobienia");
            return;
        }

        var conflicts = plan.Steps.Where(s => s.IsConflict).ToList();
        if (conflicts.Count > 0)
        {
            var dlg = new ConflictDialog(conflicts, plan.Steps.Count, plan.TargetDir) { Owner = _w };
            if (dlg.ShowDialog() != true)
            {
                Status("Anulowano");
                return;
            }
        }

        bool finished = false;
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (!finished) Status($"{noun}: {p.Done}/{p.Total}");
        });

        var result = await Task.Run(() => Transfer.Execute(plan, progress, CancellationToken.None));
        finished = true;

        string past = isMove ? "Przeniesiono" : "Skopiowano";
        var summary = $"{past} {Fmt.Count(result.Done)}";
        if (result.Skipped > 0) summary += $", pominięto {result.Skipped}";
        if (result.Errors.Count > 0) summary += $", błędy: {result.Errors.Count}";
        if (result.Completed.Count > 0)
        {
            PushUndo(new TransferUndo(isMove, result.Completed, PathUtil.DisplayName(plan.TargetDir)));
            _w.ShowToast($"{summary} → {PathUtil.DisplayName(plan.TargetDir)}", "Cofnij", Undo);
            summary += " (Ctrl+Z cofa)";
        }
        Status(summary);
        _w.RefreshVisiblePanes();

        if (result.Errors.Count > 0)
            ShowErrors($"{noun} zakończone z błędami:", result.Errors);
    }

    // ---------------------------------------------------------- schowek

    public void CopyToClipboard(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return;
        try
        {
            var files = new StringCollection();
            files.AddRange(paths.ToArray());
            var data = new DataObject();
            data.SetFileDropList(files);
            // Ten sam format co Explorer: 2 = wytnij, 5 = kopiuj. Dzięki temu działa też wklejanie w Explorerze.
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
            Clipboard.SetDataObject(data, true);
            SetCut(cut ? paths : null, cut ? data : null);
            Status(cut ? $"Wycięto {Fmt.Count(paths.Count)}" : $"Skopiowano do schowka {Fmt.Count(paths.Count)}");
        }
        catch (Exception ex)
        {
            Warn("Schowek jest zajęty przez inny program.\n" + ex.Message);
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
            Warn("Nie udało się odczytać schowka.\n" + ex.Message);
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
        string what = paths.Count == 1 ? $"„{Path.GetFileName(paths[0])}”" : Fmt.Count(paths.Count);
        bool hasBin = DeleteService.HasRecycleBin(paths[0]);

        if (permanent || !hasBin)
        {
            string msg = permanent
                ? $"Trwale usunąć {what}?\n\nTej operacji nie da się cofnąć."
                : $"Ten dysk nie ma Kosza.\n\nUsunąć {what} na stałe? Tej operacji nie da się cofnąć.";
            if (MessageBox.Show(_w, msg, "Usuwanie", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            Status("Usuwanie...");
            var errors = await Task.Run(() => DeleteService.DeletePermanently(paths));
            Status(errors.Count == 0 ? $"Trwale usunięto {what}" : $"Usuwanie zakończone, błędy: {errors.Count}");
            _w.RefreshVisiblePanes();
            if (errors.Count > 0) ShowErrors("Nie wszystko udało się usunąć:", errors);
            return;
        }

        var (ok, errs) = DeleteService.Instance.Stage(paths);
        if (ok > 0)
        {
            // Nowe usuwanie zatwierdza poprzednie (trafia do Kosza) - starszego wpisu nie da się już cofnąć.
            _undo.RemoveAll(u => u is DeleteUndo);
            PushUndo(new DeleteUndo());
            string text = ok == 1 && paths.Count == 1 ? $"Usunięto {what}" : $"Usunięto {Fmt.Count(ok)}";
            _w.ShowToast(text, "Cofnij", Undo);
            Status(text + " (Ctrl+Z cofa)");
        }
        _w.RefreshVisiblePanes();
        if (errs.Count > 0) ShowErrors("Nie wszystko udało się usunąć:", errs);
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
                ? $"Zmieniono nazwę na „{Path.GetFileName(result.Done[0].To)}”"
                : $"Zmieniono nazwy: {Fmt.Count(result.Done.Count)}";
            _w.ShowToast(text, "Cofnij", Undo);
            Status(text + " (Ctrl+Z cofa)");
        }
        _w.RefreshVisiblePanes();
        if (result.Errors.Count > 0) ShowErrors("Nie wszystkie nazwy udało się zmienić:", result.Errors);
        return result.Done.Count;
    }

    // ---------------------------------------------------------- cofanie (Ctrl+Z)

    abstract record UndoEntry;
    sealed record RenameUndo(List<RenameStep> Done) : UndoEntry;
    sealed record DeleteUndo : UndoEntry;
    sealed record TransferUndo(bool IsMove, List<TransferDone> Steps, string TargetName) : UndoEntry;

    const int MaxUndo = 20;
    readonly List<UndoEntry> _undo = new();

    void PushUndo(UndoEntry entry)
    {
        _undo.Add(entry);
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
    }

    /// <summary>Cofa ostatnią operację: usunięcie (do minuty), przeniesienie albo kopiowanie.</summary>
    public async void Undo()
    {
        if (_undo.Count == 0)
        {
            Status("Nie ma czego cofnąć");
            return;
        }
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        switch (entry)
        {
            case RenameUndo r:
            {
                var result = Renamer.Undo(r.Done);
                var text = r.Done.Count == 1
                    ? $"Cofnięto zmianę nazwy: „{Path.GetFileName(r.Done[0].From)}”"
                    : $"Cofnięto zmianę nazw: {Fmt.Count(result.Done.Count)}";
                _w.ShowToast(text, null, null);
                Status(text);
                _w.RefreshVisiblePanes();
                if (result.Errors.Count > 0) ShowErrors("Nie wszystkie nazwy udało się przywrócić:", result.Errors);
                break;
            }
            case DeleteUndo:
            {
                if (!DeleteService.Instance.CanUndo)
                {
                    Status("Usunięte pliki są już w Koszu - przywróć je z Kosza. Kolejne Ctrl+Z cofa wcześniejszą operację.");
                    return;
                }
                var (ok, errors) = DeleteService.Instance.Undo();
                _w.ShowToast($"Przywrócono {Fmt.Count(ok)}", null, null);
                Status($"Przywrócono {Fmt.Count(ok)}");
                _w.RefreshVisiblePanes();
                if (errors.Count > 0) ShowErrors("Nie wszystko udało się przywrócić:", errors);
                break;
            }
            case TransferUndo t:
            {
                Status(t.IsMove ? "Cofanie przeniesienia..." : "Cofanie kopiowania...");
                var result = await Task.Run(() => Transfer.Undo(t.IsMove, t.Steps));
                var text = t.IsMove
                    ? $"Cofnięto przeniesienie do „{t.TargetName}”: {Fmt.Count(result.Done)} wróciło na miejsce"
                    : $"Cofnięto kopiowanie do „{t.TargetName}”: usunięto {Fmt.Count(result.Done)} kopii";
                if (result.Skipped > 0) text += $", pominięto {result.Skipped} (zastąpiły istniejące pliki)";
                _w.ShowToast(text, null, null);
                Status(text);
                _w.RefreshVisiblePanes();
                if (result.Errors.Count > 0) ShowErrors("Nie wszystko udało się cofnąć:", result.Errors);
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
        if (errors.Count > 15) lines.Add($"...i {errors.Count - 15} więcej");
        Warn(header + "\n\n" + string.Join("\n", lines));
    }
}
