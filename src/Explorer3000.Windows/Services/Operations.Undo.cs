using System.IO;
using Explorer3000.Dialogs;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Cofanie i ponawianie (Ctrl+Z, Ctrl+Y). Historia przeżywa zamknięcie programu (<see cref="UndoHistory"/>).</summary>
public sealed partial class Operations
{
    /// <summary>Cofnięta operacja do ponowienia (Ctrl+Y).</summary>
    abstract record RedoEntry;
    sealed record RenameRedo(List<RenameStep> Steps) : RedoEntry;
    sealed record DeleteRedo(List<string> Paths) : RedoEntry;
    sealed record TransferRedo(bool IsMove, List<TransferDone> Steps, string TargetName) : RedoEntry;
    sealed record ShortcutsRedo(List<ShortcutItem> Items) : RedoEntry;

    readonly UndoHistory _history = new();
    readonly List<RedoEntry> _redo = new();
    bool _redoing;

    /// <summary>Nowa operacja zamyka drogę do ponowień (jak w każdym edytorze) - chyba że sama jest ponowieniem.</summary>
    void PushUndo(UndoEntry entry)
    {
        _history.Push(entry);
        if (!_redoing) _redo.Clear();
    }

    void PushRedo(RedoEntry entry)
    {
        _redo.Add(entry);
        if (_redo.Count > UndoHistory.Max) _redo.RemoveAt(0);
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
                    if (result.Completed.Count > 0) PushUndo(TransferUndo.Of(t.IsMove, result.Completed, t.TargetName));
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

    public bool CanUndo => _history.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Cofa ostatnią operację: usunięcie, przeniesienie albo kopiowanie.</summary>
    public async void Undo()
    {
        if (_undoing) return; // drugie Ctrl+Z przy otwartym pytaniu cofnęłoby kolejną operację
        _undoing = true;
        try { await UndoAsync(); }
        finally { _undoing = false; }
    }

    bool _undoing;

    async Task UndoAsync()
    {
        // Wczytanie operacji sprzed ponownego uruchomienia programu czyta z dysku.
        if (await Task.Run(_history.Peek) is not { } last)
        {
            Status(L.T("Nie ma czego cofnąć"));
            return;
        }
        var entry = last;
        var kept = new List<string>();
        if (entry.FromBefore)
        {
            if (ChoiceDialog.Ask(_w, L.T("Cofnij"),
                    L.T($"Cofnąć operację sprzed ponownego uruchomienia programu ({entry.When:d MMMM, HH:mm})?\n\n{entry.Describe()}"), L.T("Cofnij"), L.T("Anuluj")) != 0) return;
            // Od tamtej pory pliki mogły dostać nową treść: takich nie ruszamy.
            entry = await Task.Run(() => entry.WithoutChanged(kept));
        }
        _history.Remove(last); // nie „ostatnią”: w czasie pytania mogła się skończyć następna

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
                if (result.Errors.Count + kept.Count > 0) ShowErrors(L.T("Nie wszystkie nazwy udało się przywrócić:"), [.. result.Errors, .. kept]);
                break;
            }
            case ReplaceUndo r:
            {
                // Najpierw nazwy (zwalniają miejsce), potem starsze pliki z Kosza na swoje miejsca.
                var result = Renamer.Undo(r.Done);
                var (restored, notRestored, _) = await DeleteService.Instance.UndoAsync(r.Trashed);
                List<string> errors = [.. result.Errors, .. notRestored, .. kept];
                var text = L.T($"Cofnięto zastąpienie: nazwy {Fmt.Count(result.Done.Count)}, z kosza {Fmt.Count(restored)}");
                _w.ShowToast(text, null, null);
                Status(text);
                _w.RefreshVisiblePanes();
                if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się cofnąć:"), errors);
                break;
            }
            case TrashUndo d:
            {
                Status(L.T("Przywracanie..."));
                var (ok, errors, restored) = await DeleteService.Instance.UndoAsync(d.Entries);
                if (restored.Count > 0) PushRedo(new DeleteRedo(restored));
                _w.ShowToast(L.T($"Przywrócono {Fmt.Count(ok)}"), L.T("Ponów"), Redo);
                Status(L.T($"Przywrócono {Fmt.Count(ok)} (Ctrl+Y ponawia usunięcie)"));
                _w.RefreshVisiblePanes();
                if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się przywrócić:"), errors);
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
                var result = await Task.Run(() => Transfer.Undo(t.IsMove, t.Steps, ReplacedBin.Create()));
                // Ponowienie niczego nie zastępuje, więc po powrocie starych wersji zrobiłoby tylko część tamtej operacji.
                bool canRedo = result.Completed.Count > 0 && t.Trashed.Count == 0 && t.Steps.All(s => s.Replaced == null);
                if (canRedo) PushRedo(new TransferRedo(t.IsMove, result.Completed, t.TargetName));
                var text = UndoneText(t.IsMove, result, t.TargetName);
                if (t.Trashed.Count > 0)
                {
                    var (_, errors, back) = await DeleteService.Instance.UndoAsync(t.Trashed);
                    result.Errors.AddRange(errors);
                    text = L.T($"Cofnięto przywrócenie wersji. Z kosza: {string.Join(", ", back.Select(Path.GetFileName))}");
                }
                _w.ShowToast(text, canRedo ? L.T("Ponów") : null, canRedo ? Redo : null);
                Status(text);
                _w.RefreshVisiblePanes();
                if (result.Errors.Count + kept.Count > 0) ShowErrors(L.T("Nie wszystko udało się cofnąć:"), [.. result.Errors, .. kept]);
                break;
            }
        }
    }
}
