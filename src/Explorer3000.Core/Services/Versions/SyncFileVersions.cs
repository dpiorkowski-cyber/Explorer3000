using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>Wersje, które odłożyła synchronizacja, i obecny plik po drugiej stronie, gdy jest inny.</summary>
static class SyncFileVersions
{
    public static IEnumerable<FileVersionSource> Sources(string path, IReadOnlyList<SyncJob> jobs)
    {
        foreach (var job in jobs)
        {
            if (job.Kind != SyncJobKind.Folders || !Roots(job).Any(r => PathUtil.IsSameOrInside(path, r))) continue;
            yield return new FileVersionSource(L.T($"synchronizacja „{job.Name}”"), ct => Find(path, job, ct));
        }
    }

    static IEnumerable<string> Roots(SyncJob job) =>
        job.Pairs.SelectMany(p => new[] { p.Left, p.Right }).Where(IsLocal).Select(SyncSide.Normalize);

    static bool IsLocal(string side) => !string.IsNullOrWhiteSpace(side) && !SyncSide.IsServerPath(side);

    static List<FileVersion> Find(string path, SyncJob job, CancellationToken ct)
    {
        var found = new Dictionary<string, FileVersion>(PathUtil.Comparer);
        foreach (var store in SyncVersionsBrowser.Stores(job, out _))
            foreach (var target in store.Targets.Where(t => PathUtil.IsSameOrInside(path, t) && !PathUtil.SamePath(path, t)))
                foreach (var v in SyncVersionsBrowser.Of(store, Path.GetRelativePath(target, path), ct))
                    found.TryAdd(v.Path, new FileVersion(L.T($"synchronizacja „{job.Name}”"), v.Stamp, v.Modified, v.Size, false) { Path = v.Path });

        // Kopia sprzed następnej synchronizacji bywa jedyną wcześniejszą wersją.
        foreach (var pair in job.Pairs.Where(p => IsLocal(p.Left) && IsLocal(p.Right)))
            foreach (var (here, there) in new[] { (pair.Left, pair.Right), (pair.Right, pair.Left) })
            {
                ct.ThrowIfCancellationRequested();
                var root = SyncSide.Normalize(here);
                if (!PathUtil.IsSameOrInside(path, root) || PathUtil.SamePath(path, root)) continue;
                var other = Path.Combine(SyncSide.Normalize(there), Path.GetRelativePath(root, path));
                var file = new FileInfo(other);
                if (file.Exists && file.LinkTarget == null)
                    found.TryAdd(other, new FileVersion(L.T($"kopia w {Path.GetDirectoryName(other)}"), FileDate.Local(file), FileDate.Local(file), file.Length, false) { Path = other });
            }
        return found.Values.ToList();
    }
}
