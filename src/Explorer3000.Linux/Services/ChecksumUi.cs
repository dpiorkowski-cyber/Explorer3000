using Explorer3000.Linux.Ui;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>„Utwórz listę sum”: liczenie w tle z kartą postępu i zapis obok plików.</summary>
public static class ChecksumUi
{
    public static async Task CreateAsync(MainWindow window, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        ChecksumsCreated made;
        try
        {
            using var card = window.StartProgress(L.T("Liczenie sum"), 500);
            var progress = new LatestProgress<ChecksumProgress>(p => card.Report(
                $"{p.Files:N0} / {p.FilesTotal:N0} · {Fmt.Size(p.BytesDone)} / {Fmt.Size(p.BytesTotal)}", p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : null));
            made = await Task.Run(() => Checksums.Create(paths, Checksums.ListPathFor(paths), progress, card.Token));
        }
        catch (OperationCanceledException)
        {
            App.Ops.Status(L.T("Anulowano"));
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Ops.Warn(L.T($"Nie udało się zapisać listy sum:\n{ex.Message}"));
            return;
        }
        if (made.Files > 0)
        {
            window.RefreshVisiblePanes();
            var text = L.T($"Zapisano sumy: {Fmt.Count(made.Files)} → {Path.GetFileName(made.ListPath)}");
            window.ShowToast(text, L.T("Pokaż"), () => window.ShowFileInActivePane(made.ListPath));
            App.Ops.Status(text);
        }
        if (made.Errors.Count > 0) App.Ops.ShowErrors(L.T("Nie wszystkie pliki udało się odczytać:"), made.Errors);
        else if (made.Files == 0) App.Ops.Warn(L.T("Nie ma tu plików, dla których można policzyć sumy."));
    }
}
