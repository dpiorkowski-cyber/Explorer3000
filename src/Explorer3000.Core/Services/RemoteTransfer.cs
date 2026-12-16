namespace Explorer3000.Services;

/// <summary>Jeden plik albo folder do skopiowania (ścieżki lokalne albo adresy sftp://).</summary>
public sealed record RemoteStep(string Source, string Target, bool IsDirectory, long Length, DateTime Modified, bool Exists);

public sealed record RemotePlan(List<RemoteStep> Steps, List<string> TopSources, bool IsMove)
{
    public int Conflicts => Steps.Count(s => s.Exists && !s.IsDirectory);
    public long TotalBytes => Steps.Where(s => !s.IsDirectory).Sum(s => s.Length);
}

/// <param name="Cancelled">Przerwane przez użytkownika: Done mówi, ile plików zdążyło się skopiować.</param>
/// <param name="Incomplete">Istniejące pliki, których zastępowanie przerwano - mogą być niekompletne.</param>
/// <param name="SourcesKept">Przeniesienie przerwane: oryginały zostały na miejscu.</param>
public sealed record RemoteResult(int Done, int Skipped, List<string> Errors, bool Cancelled = false, List<string>? Incomplete = null, bool SourcesKept = false)
{
    public int Files { get; init; }
}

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
            if (SameOrInside(target, src)) throw new InvalidOperationException(L.T($"Nie można skopiować „{NameOf(src)}” do niego samego."));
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
            var e = await Remote.StatAsync(src, ct).ConfigureAwait(false) ?? throw new FileNotFoundException(L.T($"Nie ma już na serwerze: {src}"));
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
            throw new FileNotFoundException(L.T($"Nie ma już: {src}"));
        }
    }

    /// <param name="overwrite">Istniejące pliki: true = zastąp, false = pomiń.</param>
    /// <param name="deleteLocal">Przenoszenie z dysku lokalnego: usunięcie oryginałów (aplikacja przenosi je do Kosza).</param>
    /// <param name="ct">
    /// Przerwanie: bez wyjątku - wynik ma <see cref="RemoteResult.Cancelled"/> i mówi, co zdążyło się zrobić. Przerwany plik
    /// nie zostaje w połowie: pobierany znika razem z „.e3k-part”, wysyłany jest usuwany z serwera, jeśli to ta operacja
    /// go utworzyła (zastępowany trafia do <see cref="RemoteResult.Incomplete"/>). Przy przenoszeniu oryginały zostają.
    /// </param>
    public static async Task<RemoteResult> ExecuteAsync(RemotePlan plan, bool overwrite, IProgress<(long Bytes, long Total, string Name)>? progress,
        Func<IReadOnlyList<string>, Task>? deleteLocal, CancellationToken ct)
    {
        int done = 0, skipped = 0;
        int files = plan.Steps.Count(s => !s.IsDirectory);
        var errors = new List<string>();
        var partial = new List<string>();         // zastępowane pliki, których kopiowanie przerwano
        long bytes = 0, total = plan.TotalBytes;
        var failedTops = new HashSet<string>();   // błąd: dalsze kroki tego elementu pomijamy
        var incomplete = new HashSet<string>();   // pominięte pliki: przy przenoszeniu nie usuwamy źródła
        bool cancelled = false;

        // Przeniesienie w obrębie jednego połączenia: zmiana nazwy całego elementu, bez kopiowania.
        if (plan.IsMove)
        {
            var renamed = new List<string>();
            foreach (var top in plan.TopSources)
            {
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                var step = plan.Steps.First(s => s.Source == top);
                if (!RemotePath.IsRemote(top) || !RemotePath.IsRemote(step.Target) || step.Exists) continue;
                if (!RemotePath.TryParse(top, out var a) || !RemotePath.TryParse(step.Target, out var b) || a.Authority != b.Authority) continue;
                try
                {
                    await Remote.RenameAsync(top, step.Target, ct).ConfigureAwait(false);
                    renamed.Add(top);
                    done++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex)
                {
                    errors.Add($"{NameOf(top)}: {ex.Message}");
                    failedTops.Add(top);
                }
            }
            if (renamed.Count > 0)
            {
                files -= plan.Steps.Count(s => !s.IsDirectory && renamed.Any(r => s.Source == r || s.Source.StartsWith(r + "/", StringComparison.Ordinal)));
                files += renamed.Count;
                plan.Steps.RemoveAll(s => renamed.Any(r => s.Source == r || s.Source.StartsWith(r + "/", StringComparison.Ordinal)));
                plan.TopSources.RemoveAll(renamed.Contains);
            }
        }

        foreach (var s in cancelled ? Enumerable.Empty<RemoteStep>() : plan.Steps)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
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
                await CopyFileAsync(s, p, partial, ct).ConfigureAwait(false);
                bytes = start + s.Length;
                progress?.Report((bytes, total, name));
                done++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                errors.Add($"{NameOf(s.Source)}: {ex.Message}");
                if (top != null) failedTops.Add(top);
            }
        }

        // Przeniesienie: źródła, które w całości się skopiowały. Po przerwaniu nic nie usuwamy.
        bool kept = false;
        if (plan.IsMove)
        {
            var ok = plan.TopSources.Where(t => !failedTops.Contains(t) && !incomplete.Contains(t)).ToList();
            if (cancelled)
            {
                kept = ok.Count > 0;
            }
            else
            {
                var local = ok.Where(t => !RemotePath.IsRemote(t)).ToList();
                foreach (var t in ok.Where(RemotePath.IsRemote))
                {
                    if (ct.IsCancellationRequested)
                    {
                        // Wszystko już skopiowane: przerwanie usuwania zostawia tylko nadmiarowe oryginały.
                        cancelled = kept = true;
                        break;
                    }
                    try { await Remote.DeleteAsync(t, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { cancelled = kept = true; break; }
                    catch (Exception ex) { errors.Add(L.T($"Nie usunięto źródła {NameOf(t)}: {ex.Message}")); }
                }
                if (!cancelled && local.Count > 0 && deleteLocal != null) await deleteLocal(local).ConfigureAwait(false);
                else if (cancelled && local.Count > 0) kept = true;
            }
        }
        return new RemoteResult(done, skipped, errors, cancelled, partial, kept) { Files = files };
    }

    /// <param name="partial">Tu trafia cel, którego zastępowanie przerwano (plik mógł zostać niekompletny).</param>
    static async Task CopyFileAsync(RemoteStep s, IProgress<ulong>? progress, List<string> partial, CancellationToken ct)
    {
        bool srcRemote = RemotePath.IsRemote(s.Source), dstRemote = RemotePath.IsRemote(s.Target);
        if (!srcRemote && dstRemote)
        {
            await using var input = new FileStream(s.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
            await UploadAsync(input, s, progress, partial, ct).ConfigureAwait(false);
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
                    await UploadAsync(output, s, progress, partial, ct).ConfigureAwait(false);
                }
                await TrySetRemoteTime(s.Target, s.Modified.ToUniversalTime(), ct).ConfigureAwait(false);
            }
            finally
            {
                File.Delete(tmp);
            }
        }
    }

    /// <summary>
    /// Wysłanie pliku na serwer. Przerwane albo nieudane: plik utworzony przez tę operację jest usuwany z serwera
    /// (bez połówek pod właściwą nazwą); zastępowany istniejący plik zostaje i przy przerwaniu trafia do <paramref name="partial"/>.
    /// </summary>
    static async Task UploadAsync(Stream input, RemoteStep s, IProgress<ulong>? progress, List<string> partial, CancellationToken ct)
    {
        try
        {
            await Remote.UploadAsync(input, s.Target, true, progress, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            bool removed = false;
            // Po zerwanym połączeniu nie łączymy się od nowa tylko po to, żeby sprzątać (mogłoby zapytać o hasło).
            bool connected = Remote.ConnectionFor(s.Target) is { } conn && Remote.IsConnected(conn);
            if (!s.Exists && connected)
            {
                try
                {
                    // Bez tokenu: ten już jest przerwany, a sprzątanie musi się wykonać.
                    if (await Remote.ExistsAsync(s.Target, CancellationToken.None).ConfigureAwait(false))
                        await Remote.DeleteAsync(s.Target, CancellationToken.None).ConfigureAwait(false);
                    removed = true;
                }
                catch
                {
                }
            }
            if (ex is OperationCanceledException && !removed) partial.Add(s.Target);
            throw;
        }
    }

    /// <summary>Podsumowanie na pasek stanu (wspólne dla Windows i Linuksa), także po przerwaniu.</summary>
    public static string Summary(RemoteResult r, bool isMove, string targetName)
    {
        string s = (r.Cancelled, isMove) switch
        {
            (true, true) => L.T($"Przenoszenie przerwane: przeniesiono {r.Done} z {Fmt.Count(r.Files)}"),
            (true, false) => L.T($"Kopiowanie przerwane: skopiowano {r.Done} z {Fmt.Count(r.Files)}"),
            (false, true) => L.T($"Przeniesiono {Fmt.Count(r.Done)}"),
            _ => L.T($"Skopiowano {Fmt.Count(r.Done)}"),
        };
        if (r.Skipped > 0) s += L.T($", pominięto {r.Skipped}");
        if (r.Errors.Count > 0) s += L.T($", błędy: {r.Errors.Count}");
        s += " → " + targetName;
        if (r.SourcesKept) s += L.T(" (oryginały zostały na miejscu)");
        return s;
    }

    /// <summary>Ostrzeżenie o plikach, których zastępowanie przerwano; null, gdy takich nie ma.</summary>
    public static string? IncompleteWarning(RemoteResult r) =>
        r.Incomplete is { Count: > 0 } list
            ? L.T("Przerwano w trakcie zastępowania istniejącego pliku. Ten plik może być teraz niekompletny:\n\n") +
              string.Join("\n", list.Take(10).Select(NameOf)) + (list.Count > 10 ? L.T($"\n…i {list.Count - 10} więcej") : "")
            : null;

    static async Task TrySetRemoteTime(string uri, DateTime utc, CancellationToken ct)
    {
        try { await Remote.SetModifiedAsync(uri, utc, ct).ConfigureAwait(false); } catch { /* serwer bez SETSTAT - trudno */ }
    }
}
