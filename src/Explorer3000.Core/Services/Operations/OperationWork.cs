using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>
/// Praca prowadzona w oknie operacji, która nie jest zwykłym kopiowaniem (pakowanie, wypakowywanie): postęp, wstrzymanie
/// i przerwanie jak przy kopiowaniu.
/// </summary>
/// <param name="working">Lista, na którą program czeka przy wyłączaniu komputera, żeby niedokończony plik zdążył zniknąć.</param>
public sealed class OperationWork(IProgress<SyncProgress> progress, QueuedOperation operation, List<Task> working)
{
    public IProgress<SyncProgress> Progress => progress;
    public CancellationToken Token => operation.Token;
    public void Checkpoint() => operation.Checkpoint();

    /// <summary>Uruchamia pracę poza wątkiem okna. Wołać z wątku okna.</summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> job)
    {
        var task = Task.Run(job);
        working.Add(task);
        try { return await task; }
        finally { working.Remove(task); }
    }
}
