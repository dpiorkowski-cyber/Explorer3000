using Explorer3000.Services;

namespace Explorer3000.Android.Services.Backup;

/// <summary>
/// Magazyn plików APK na serwerze: <c>&lt;root&gt;/aplikacje/&lt;pakiet&gt;/&lt;versionCode&gt;/*.apk</c>, tylko najnowsza
/// wersja każdego pakietu. Plik wysyłany pod nazwę <c>.part</c> i zmieniany na końcu, więc kompletność = te same
/// nazwy i rozmiary. Wywołania synchroniczne (wątek tła).
/// </summary>
static class AppsStore
{
    const string PartSuffix = ".part";

    /// <summary>APK jednej wersji pakietu na serwerze.</summary>
    public sealed record Stored(string Package, long VersionCode, string Uri, List<RemoteEntry> Files);

    static T Wait<T>(Task<T> t) => t.GetAwaiter().GetResult();
    static void Wait(Task t) => t.GetAwaiter().GetResult();

    /// <summary>Nazwy folderów pakietów w magazynie.</summary>
    public static HashSet<string> Packages(string appsUri, CancellationToken ct) =>
        Wait(Remote.ListAsync(appsUri, ct)).Where(e => e.IsDirectory && e.Name is not ("." or "..")).Select(e => e.Name)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Foldery wersji pakietu (nazwy liczbowe) z kodem wersji.</summary>
    public static List<(long Code, string Name)> Versions(string packageUri, CancellationToken ct) =>
        Wait(Remote.ListAsync(packageUri, ct))
            .Where(e => e.IsDirectory && long.TryParse(e.Name, out _))
            .Select(e => (long.Parse(e.Name), e.Name)).ToList();

    /// <summary>Wszystkie pliki w folderze wersji (także niedokończone <c>.part</c>).</summary>
    public static List<RemoteEntry> Files(string versionUri, CancellationToken ct) =>
        Wait(Remote.ListAsync(versionUri, ct)).Where(e => !e.IsDirectory).ToList();

    /// <summary>Pliki APK (bez niedokończonych <c>.part</c>) w folderze wersji.</summary>
    public static List<RemoteEntry> Apks(string versionUri, CancellationToken ct) =>
        Files(versionUri, ct).Where(e => e.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Najnowsza wersja pakietu z plikami APK albo null.</summary>
    public static Stored? Latest(string appsUri, string package, CancellationToken ct)
    {
        var packageUri = RemotePath.Combine(appsUri, package);
        foreach (var (code, name) in Versions(packageUri, ct).OrderByDescending(v => v.Code))
        {
            var uri = RemotePath.Combine(packageUri, name);
            var files = Apks(uri, ct);
            if (files.Any(f => f.Name == "base.apk")) return new Stored(package, code, uri, files);
        }
        return null;
    }

    /// <summary>Czy folder wersji ma wszystkie pliki aplikacji z tymi samymi rozmiarami.</summary>
    public static bool IsComplete(AppsEntry app, IReadOnlyList<RemoteEntry> remote) =>
        app.LocalApks.All(a => remote.Any(r => r.Name == a.Name && r.Length == a.Size));

    /// <summary>Folder (z nadrzędnym, jeśli trzeba); istniejący nie jest błędem.</summary>
    public static void EnsureDir(string uri, CancellationToken ct)
    {
        var e = Wait(Remote.StatAsync(uri, ct));
        if (e is { IsDirectory: true }) return;
        if (e != null) throw new IOException(L.T($"Na serwerze jest plik zamiast folderu: {RemotePath.ServerPath(uri)}"));
        try
        {
            Wait(Remote.CreateDirectoryAsync(uri, ct));
        }
        catch (Exception) when (!ct.IsCancellationRequested && Wait(Remote.StatAsync(uri, ct)) is { IsDirectory: true })
        {
            // utworzony w międzyczasie
        }
    }

    /// <summary>
    /// Wysyła pliki APK aplikacji do <paramref name="versionUri"/> (każdy przez <c>.part</c>; pliki z tym samym rozmiarem
    /// pomija). <paramref name="existing"/>: <see cref="Files"/> folderu. <paramref name="progress"/>: bajty tej aplikacji.
    /// </summary>
    public static void Upload(AppsEntry app, string versionUri, IReadOnlyList<RemoteEntry> existing, Action<long> progress,
        CancellationToken ct)
    {
        long done = 0;
        foreach (var (name, path, size) in app.LocalApks)
        {
            ct.ThrowIfCancellationRequested();
            var dst = RemotePath.Combine(versionUri, name);
            if (existing.Any(r => r.Name == name && r.Length == size))
            {
                done += size;
                progress(done);
                continue;
            }
            var tmp = dst + PartSuffix;
            if (existing.Any(r => r.Name == name + PartSuffix)) Wait(Remote.DeleteAsync(tmp, ct));
            long start = done;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                Wait(Remote.UploadAsync(fs, tmp, overwrite: true, new Sink(n => progress(start + n)), ct));
            try
            {
                // Zmiana nazwy nie nadpisuje na każdym protokole: stary plik o złym rozmiarze najpierw usuwamy.
                if (existing.Any(r => r.Name == name)) Wait(Remote.DeleteAsync(dst, ct));
                Wait(Remote.RenameAsync(tmp, dst, ct));
            }
            catch
            {
                try { Wait(Remote.DeleteAsync(tmp, CancellationToken.None)); } catch { }
                throw;
            }
            done = start + size;
            progress(done);
        }
    }

    /// <summary>Usuwa foldery innych wersji pakietu niż <paramref name="keep"/> (magazyn nie rośnie bez końca).</summary>
    public static void RemoveOtherVersions(string packageUri, IEnumerable<string> versions, string keep, CancellationToken ct)
    {
        foreach (var v in versions.Where(v => v != keep))
            Wait(Remote.DeleteAsync(RemotePath.Combine(packageUri, v), ct));
    }

    /// <summary>Pobiera plik z serwera do pliku lokalnego. <paramref name="progress"/>: bajty pobrane.</summary>
    public static async Task DownloadAsync(string uri, string localFile, Action<long> progress, CancellationToken ct)
    {
        await using var fs = new FileStream(localFile, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: false);
        await Remote.DownloadAsync(uri, fs, new Sink(progress), ct).ConfigureAwait(false);
    }

    /// <summary>Postęp bez kontekstu synchronizacji (od razu w wątku przesyłania, nie przez kolejkę jak Progress&lt;T&gt;).</summary>
    sealed class Sink(Action<long> report) : IProgress<ulong>
    {
        public void Report(ulong value) => report((long)value);
    }
}
