using System.IO;

namespace Explorer3000.Services;

/// <summary>Wykonanie planu z okna Porządków i kwarantanna. Każda część planu to zwykła operacja: kolejka, postęp, Ctrl+Z.</summary>
public sealed partial class Operations
{
    /// <returns>Ścieżka raportu; null, gdy nic nie zrobiono.</returns>
    public async Task<TidyDone?> TidyAsync(TidyPlan plan, string source)
    {
        var done = new List<(TidyJob Job, TransferResult Result)>();
        foreach (var job in plan.Jobs)
        {
            var abort = new CancellationTokenSource();
            using var busy = Busy(abort.Cancel);
            TransferResult? result = null;
            var what = L.T($"porządki, {job.Files:N0} {L.Pl(job.Files, "plik", "pliki", "plików")}");
            await RunAsync(new Run(job.Plan, [source], what, abort)
            {
                Place = job.Action == TidyAction.Delete ? L.T("kwarantanna") : null,
                Done = r => result = r,
            });
            if (result == null) break; // program się zamyka
            done.Add((job, result));
            if (result.Cancelled) break;
        }
        if (done.Count == 0) return null;
        try
        {
            return new TidyDone(done, await Task.Run(() => plan.WriteReport(DateTime.Now, done)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn(L.T($"Porządki wykonane, ale nie udało się zapisać raportu:\n{ex.Message}"));
            return new TidyDone(done, null);
        }
    }

    /// <summary>Wynik operacji, której okno zostało już zamknięte.</summary>
    public void Notify(string text, string? action, Action? act) => _w.ShowToast(text, action, act);

    /// <summary>Pliki z kwarantanny wracają tam, skąd przyszły.</summary>
    public async Task RestoreQuarantineAsync(TidyBatch batch, string source)
    {
        var contents = await Task.Run(() => TidyQuarantine.Contents(batch));
        await TransferAsync(contents, source, isMove: true);
        await Task.Run(() => TidyQuarantine.RemoveEmpty(source));
        _w.RefreshVisiblePanes();
    }

    /// <summary>Trwałe usunięcie, po potwierdzeniu w oknie Porządków.</summary>
    public async Task EmptyQuarantineAsync(IReadOnlyList<TidyBatch> batches, string source)
    {
        List<string> errors;
        using (Busy()) errors = await Task.Run(() =>
        {
            var failed = DeleteService.DeletePermanently(batches.Select(b => b.Path).ToList());
            TidyQuarantine.RemoveEmpty(source);
            return failed;
        });
        _w.RefreshVisiblePanes();
        if (errors.Count > 0) ShowErrors(L.T("Nie wszystko udało się usunąć:"), errors);
    }
}

/// <param name="Report">Raport w pliku Markdown.</param>
public sealed record TidyDone(IReadOnlyList<(TidyJob Job, TransferResult Result)> Jobs, string? Report)
{
    public int Errors => Jobs.Sum(j => j.Result.Errors.Count);
    public bool Cancelled => Jobs.Any(j => j.Result.Cancelled);
}
