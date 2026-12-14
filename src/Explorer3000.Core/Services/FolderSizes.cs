using System.Collections.Concurrent;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Rozmiary folderów w kolumnie „Rozmiar” (Widok → Rozmiary folderów). Liczone w tle po kolei
/// (<see cref="DiskUsageScanner.MeasureAsync"/>, bez dowiązań i punktów montowania), z krótką pamięcią podręczną,
/// żeby powrót do folderu nie liczył wszystkiego od nowa.
/// </summary>
public static class FolderSizes
{
    static readonly ConcurrentDictionary<string, (long Size, DateTime At)> Cache = new(PathUtil.Comparer);

    /// <summary>Jak długo policzony rozmiar uchodzi za aktualny.</summary>
    public static TimeSpan MaxAge { get; set; } = TimeSpan.FromMinutes(2);

    public static bool TryCached(string path, out long size)
    {
        size = 0;
        if (!Cache.TryGetValue(path, out var e) || DateTime.UtcNow - e.At > MaxAge) return false;
        size = e.Size;
        return true;
    }

    /// <summary>Zapomina rozmiary folderu i wszystkiego, co w nim (np. po F5 albo zmianie w środku).</summary>
    public static void Invalidate(string path)
    {
        var prefix = path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var key in Cache.Keys)
            if (PathUtil.SamePath(key, path) || key.StartsWith(prefix, PathUtil.Cmp) || prefix.StartsWith(key.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, PathUtil.Cmp))
                Cache.TryRemove(key, out _);
    }

    /// <summary>Foldery, których rozmiaru nie liczymy: dyski, dowiązania / junction, punkty montowania, foldery chmury.</summary>
    public static bool Measurable(FileItem item) =>
        item.IsDirectory && !item.IsDrive && (item.Attributes & FileAttributes.ReparsePoint) == 0;

    /// <summary>
    /// Wpisuje rozmiary folderów z listy: najpierw z pamięci, potem liczone po kolei.
    /// <paramref name="ui"/> wykonuje akcję na wątku interfejsu (Avalonia wymaga zmian tylko tam).
    /// Przerwanie (np. przejście do innego folderu) zdejmuje „…” z niepoliczonych.
    /// </summary>
    public static async Task FillAsync(IReadOnlyList<FileItem> items, Action<Action> ui, CancellationToken ct)
    {
        var todo = new List<FileItem>();
        var cached = new List<(FileItem Item, long Size)>();
        foreach (var item in items)
        {
            if (!Measurable(item) || item.FolderSize != null) continue;
            if (TryCached(item.FullPath, out var s)) cached.Add((item, s));
            else todo.Add(item);
        }
        ui(() =>
        {
            foreach (var (item, s) in cached) item.FolderSize = s;
            foreach (var item in todo) item.SizePending = true;
        });
        try
        {
            foreach (var item in todo)
            {
                ct.ThrowIfCancellationRequested();
                var node = await DiskUsageScanner.MeasureAsync(item.FullPath, ct, keepFiles: false, threads: 2).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                long size = node.Size;
                if (node.IsComplete) Cache[item.FullPath] = (size, DateTime.UtcNow);
                ui(() =>
                {
                    item.FolderSize = size;
                    item.SizePending = false;
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            ui(() =>
            {
                foreach (var item in todo) item.SizePending = false;
            });
        }
    }
}
