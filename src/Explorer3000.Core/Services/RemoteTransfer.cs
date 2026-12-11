namespace Explorer3000.Services;

/// <summary>Jeden plik albo folder do skopiowania (ścieżki lokalne albo adresy sftp://).</summary>
public sealed record RemoteStep(string Source, string Target, bool IsDirectory, long Length, DateTime Modified, bool Exists);

public sealed record RemotePlan(List<RemoteStep> Steps, List<string> TopSources, bool IsMove)
{
    public int Conflicts => Steps.Count(s => s.Exists && !s.IsDirectory);
    public long TotalBytes => Steps.Where(s => !s.IsDirectory).Sum(s => s.Length);
}

public sealed record RemoteResult(int Done, int Skipped, List<string> Errors);

/// <summary>
/// Kopiowanie i przenoszenie z udziałem serwera: lokalnie → serwer (wysyłanie), serwer → lokalnie (pobieranie),
/// serwer → serwer (w obrębie jednego połączenia przeniesienie to zmiana nazwy, inaczej przez plik tymczasowy).
/// Data modyfikacji jest zachowywana. Przy przenoszeniu źródło znika dopiero po udanym skopiowaniu całości.
/// </summary>
public static class RemoteTransfer
{
    public static bool Involves(IEnumerable<string> sources, string targetDir) =>
        RemotePath.IsRemote(targetDir) || sources.Any(RemotePath.IsRemote);

    static string NameOf(string path) => RemotePath.IsRemote(path) ? RemotePath.Name(path) : Path.GetFileName(path.TrimEnd('\\', '/'));
    static string Join(string dir, string name) => RemotePath.IsRemote(dir) ? RemotePath.Combine(dir, name) : Path.Combine(dir, name);

    static async Task<bool> ExistsAsync(string path, CancellationToken ct) =>
        RemotePath.IsRemote(path) ? await Remote.ExistsAsync(path, ct).ConfigureAwait(false) : File.Exists(path) || Directory.Exists(path);

    public static async Task<RemotePlan> PlanAsync(IReadOnlyList<string> sources, string targetDir, bool isMove, CancellationToken ct)
    {
        var steps = new List<RemoteStep>();
        foreach (var src in sources)
        {
            var target = Join(targetDir, NameOf(src));
            if (SameOrInside(target, src)) throw new InvalidOperationException($"Nie można skopiować „{NameOf(src)}” do niego samego.");
            await AddAsync(src, target, steps, ct).ConfigureAwait(false);
        }
        return new RemotePlan(steps, sources.ToList(), isMove);
    }

    static bool SameOrInside(string target, string src)
    {
        var a = target.TrimEnd('/', '\\');
        var b = src.TrimEnd('/', '\\');
        var cmp = RemotePath.IsRemote(a) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return a.Equals(b, cmp) || a.StartsWith(b + (RemotePath.IsRemote(b) ? "/" : "\\"), cmp);
    }

    static async Task AddAsync(string src, string target, List<RemoteStep> steps, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (RemotePath.IsRemote(src))
        {
            var e = await Remote.StatAsync(src, ct).ConfigureAwait(false) ?? throw new FileNotFoundException("Nie ma już na serwerze: " + src);
            bool dir = e.IsDirectory && !e.IsLink || e.IsLink && (await Remote.ListAsync(RemotePath.Parent(src) ?? src, ct).ConfigureAwait(false)).FirstOrDefault(x => x.Name == e.Name)?.IsDirectory == true;
            steps.Add(new RemoteStep(src, target, dir, dir ? 0 : e.Length, e.Modified, await ExistsAsync(target, ct).ConfigureAwait(false)));
            if (!dir) return;
            if (e.IsLink) return; // dowiązanie do folderu: tworzymy pusty folder, bez zagłębiania (pętle)
            foreach (var child in await Remote.ListAsync(src, ct).ConfigureAwait(false))
                await AddAsync(RemotePath.Combine(src, child.Name), Join(target, child.Name), steps, ct).ConfigureAwait(false);
        }
        else if (Directory.Exists(src))
        {
            var info = new DirectoryInfo(src);
            steps.Add(new RemoteStep(src, target, true, 0, info.LastWriteTime, await ExistsAsync(target, ct).ConfigureAwait(false)));
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return;
            foreach (var child in info.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
                await AddAsync(child.FullName, Join(target, child.Name), steps, ct).ConfigureAwait(false);
        }
        else if (File.Exists(src))
        {
            var info = new FileInfo(src);
            steps.Add(new RemoteStep(src, target, false, info.Length, info.LastWriteTime, await ExistsAsync(target, ct).ConfigureAwait(false)));
        }
        else
        {
            throw new FileNotFoundException("Nie ma już: " + src);
        }
    }

    /// <param name="overwrite">Istniejące pliki: true = zastąp, false = pomiń.</param>
    /// <param name="deleteLocal">Przenoszenie z dysku lokalnego: usunięcie oryginałów (aplikacja przenosi je do Kosza).</param>
    public static async Task<RemoteResult> ExecuteAsync(RemotePlan plan, bool overwrite, IProgress<(long Bytes, long Total, string Name)>? progress,
        Func<IReadOnlyList<string>, Task>? deleteLocal, CancellationToken ct)
    {
        int done = 0, skipped = 0;
        var errors = new List<string>();
        long bytes = 0, total = plan.TotalBytes;
        var failedTops = new HashSet<string>();   // błąd: dalsze kroki tego elementu pomijamy
        var incomplete = new HashSet<string>();   // pominięte pliki: przy przenoszeniu nie usuwamy źródła

        // Przeniesienie w obrębie jednego połączenia: zmiana nazwy całego elementu, bez kopiowania.
        if (plan.IsMove)
        {
            var renamed = new List<string>();
            foreach (var top in plan.TopSources)
            {
                var step = plan.Steps.First(s => s.Source == top);
                if (!RemotePath.IsRemote(top) || !RemotePath.IsRemote(step.Target) || step.Exists) continue;
                if (!RemotePath.TryParse(top, out var a) || !RemotePath.TryParse(step.Target, out var b) || a.Authority != b.Authority) continue;
                try
                {
                    await Remote.RenameAsync(top, step.Target, ct).ConfigureAwait(false);
                    renamed.Add(top);
                    done++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Add($"{NameOf(top)}: {ex.Message}");
                    failedTops.Add(top);
                }
            }
            if (renamed.Count > 0)
            {
                plan.Steps.RemoveAll(s => renamed.Any(r => s.Source == r || s.Source.StartsWith(r + "/", StringComparison.Ordinal)));
                plan.TopSources.RemoveAll(renamed.Contains);
            }
        }

        foreach (var s in plan.Steps)
        {
            ct.ThrowIfCancellationRequested();
            var top = plan.TopSources.FirstOrDefault(t => s.Source == t || s.Source.StartsWith(t.TrimEnd('/', '\\') + (RemotePath.IsRemote(t) ? "/" : "\\"), StringComparison.Ordinal));
            if (top != null && failedTops.Contains(top)) continue;
            try
            {
                if (s.IsDirectory)
                {
                    if (!s.Exists)
                    {
                        if (RemotePath.IsRemote(s.Target)) await Remote.CreateDirectoryAsync(s.Target, ct).ConfigureAwait(false);
                        else Directory.CreateDirectory(s.Target);
                    }
                    continue;
                }
                if (s.Exists && !overwrite)
                {
                    skipped++;
                    if (top != null) incomplete.Add(top);
                    continue;
                }
                var name = NameOf(s.Source);
                long start = bytes;
                var p = progress == null ? null : new Progress<ulong>(n => progress.Report((start + (long)n, total, name)));
                await CopyFileAsync(s, p, ct).ConfigureAwait(false);
                bytes = start + s.Length;
                progress?.Report((bytes, total, name));
                done++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add($"{NameOf(s.Source)}: {ex.Message}");
                if (top != null) failedTops.Add(top);
            }
        }

        // Przeniesienie: źródła, które w całości się skopiowały.
        if (plan.IsMove)
        {
            var ok = plan.TopSources.Where(t => !failedTops.Contains(t) && !incomplete.Contains(t)).ToList();
            var local = ok.Where(t => !RemotePath.IsRemote(t)).ToList();
            foreach (var t in ok.Where(RemotePath.IsRemote))
            {
                try { await Remote.DeleteAsync(t, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"Nie usunięto źródła {NameOf(t)}: {ex.Message}"); }
            }
            if (local.Count > 0 && deleteLocal != null) await deleteLocal(local).ConfigureAwait(false);
        }
        return new RemoteResult(done, skipped, errors);
    }

    static async Task CopyFileAsync(RemoteStep s, IProgress<ulong>? progress, CancellationToken ct)
    {
        bool srcRemote = RemotePath.IsRemote(s.Source), dstRemote = RemotePath.IsRemote(s.Target);
        if (!srcRemote && dstRemote)
        {
            await using var input = new FileStream(s.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
            await Remote.UploadAsync(input, s.Target, true, progress, ct).ConfigureAwait(false);
            await TrySetRemoteTime(s.Target, File.GetLastWriteTimeUtc(s.Source), ct).ConfigureAwait(false);
        }
        else if (srcRemote && !dstRemote)
        {
            // Najpierw do pliku tymczasowego obok celu: przerwane pobieranie nie zostawia połowy pliku pod właściwą nazwą.
            var tmp = s.Target + ".e3k-part";
            try
            {
                await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                    await Remote.DownloadAsync(s.Source, output, progress, ct).ConfigureAwait(false);
                File.Move(tmp, s.Target, overwrite: true);
                File.SetLastWriteTime(s.Target, s.Modified);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }
        else
        {
            // Serwer → serwer: przez plik tymczasowy na dysku (pliki mogą być duże).
            var tmp = Path.Combine(Path.GetTempPath(), "e3k-" + Guid.NewGuid().ToString("N"));
            try
            {
                await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true))
                {
                    await Remote.DownloadAsync(s.Source, output, null, ct).ConfigureAwait(false);
                    output.Position = 0;
                    await Remote.UploadAsync(output, s.Target, true, progress, ct).ConfigureAwait(false);
                }
                await TrySetRemoteTime(s.Target, s.Modified.ToUniversalTime(), ct).ConfigureAwait(false);
            }
            finally
            {
                File.Delete(tmp);
            }
        }
    }

    static async Task TrySetRemoteTime(string uri, DateTime utc, CancellationToken ct)
    {
        try { await Remote.SetModifiedAsync(uri, utc, ct).ConfigureAwait(false); } catch { /* serwer bez SETSTAT - trudno */ }
    }
}
