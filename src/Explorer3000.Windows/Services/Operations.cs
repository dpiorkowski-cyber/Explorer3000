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
    public void Prompt(string text, params (string Label, Action Action)[] buttons) => _w.ShowPrompt(text, buttons);

    // ---------------------------------------------------------- przypięte foldery

    public bool IsPinned(string path) => _w.IsPinned(path);
    public void Pin(string path) => _w.PinFolder(path);
    public void Unpin(string path) => _w.UnpinFolder(path);
    public bool IsFavorite(string path) => _w.IsFavorite(path);
    public void AddFavorites(IReadOnlyList<string> paths) => _w.AddFavorites(paths);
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
        }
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
            string text = ok == 1 && paths.Count == 1 ? $"Usunięto {what}" : $"Usunięto {Fmt.Count(ok)}";
            _w.ShowToast(text, "Cofnij", Undo);
            Status(text + " (Ctrl+Z cofa)");
        }
        _w.RefreshVisiblePanes();
        if (errs.Count > 0) ShowErrors("Nie wszystko udało się usunąć:", errs);
    }

    public void Undo()
    {
        if (!DeleteService.Instance.CanUndo)
        {
            Status("Nie ma czego cofnąć");
            return;
        }
        var (ok, errors) = DeleteService.Instance.Undo();
        _w.ShowToast($"Przywrócono {Fmt.Count(ok)}", null, null);
        Status($"Przywrócono {Fmt.Count(ok)}");
        _w.RefreshVisiblePanes();
        if (errors.Count > 0) ShowErrors("Nie wszystko udało się przywrócić:", errors);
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
