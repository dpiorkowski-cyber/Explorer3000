using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Miniatury do widoku miniatur na Linuxie (faza 1.5): najpierw wspólny bufor miniatur pulpitu
/// (<c>~/.cache/thumbnails</c>, standard freedesktop - te same, co w Nemo i Nautilusie, także filmy i PDF),
/// potem własne zmniejszenie obrazu. Obrazy z serwera tylko w folderach z włączonym pobieraniem (D6).
/// Brak miniatury = zostaje ikona typu. Kolejka w tle: najpierw najnowsze prośby, niewidoczne są pomijane.
/// </summary>
public static class Thumbnails
{
    sealed record Request(string Key, Func<CancellationToken, Bitmap?> Make, Func<bool> Wanted, TaskCompletionSource<Bitmap?> Done);

    const int Workers = 3;
    const int CacheLimit = 600;

    static readonly LinkedList<Request> Pending = new();
    static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.Ordinal);
    static readonly LinkedList<string> CacheOrder = new();
    static readonly SemaphoreSlim Signal = new(0);
    static bool _started;

    public static bool TryCached(FileItem item, int px, bool remoteAllowed, out Bitmap? bitmap)
    {
        lock (Cache) return Cache.TryGetValue(KeyFor(item, px, remoteAllowed), out bitmap);
    }

    /// <summary>Miniatura w tle; <paramref name="wanted"/> wołane z wątku roboczego (fałsz = już niewidoczna, pomiń).</summary>
    public static Task<Bitmap?> GetAsync(FileItem item, int px, bool remoteAllowed, Func<bool> wanted)
    {
        var key = KeyFor(item, px, remoteAllowed);
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit)) return Task.FromResult(hit);
        var req = new Request(key, MakerFor(item, px, remoteAllowed), wanted, new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (Pending)
        {
            Pending.AddLast(req);
            if (!_started)
            {
                _started = true;
                for (int i = 0; i < Workers; i++)
                    new Thread(Work) { IsBackground = true, Name = "Miniatury", Priority = ThreadPriority.BelowNormal }.Start();
            }
        }
        Signal.Release();
        return req.Done.Task;
    }

    static string KeyFor(FileItem item, int px, bool remoteAllowed) =>
        $"{item.FullPath}|{item.Modified.Ticks}|{item.Size}|{px}|{(remoteAllowed ? 1 : 0)}";

    static Func<CancellationToken, Bitmap?> MakerFor(FileItem item, int px, bool remoteAllowed)
    {
        var path = item.FullPath;
        if (item.IsDirectory || item.IsDrive) return _ => null;
        if (RemotePath.IsRemote(path))
        {
            if (remoteAllowed && ViewPrefs.IsImage(item.Name) && item.Size is > 0 and <= ViewPrefs.MaxRemoteImageBytes)
                return ct => DownloadImage(path, px, ct);
            return _ => null;
        }
        if (Archives.IsEntry(path)) return _ => null;
        var modified = item.Modified;
        var size = item.Size ?? 0;
        return ct => FromDesktopCache(path, modified, px)
            ?? (ViewPrefs.IsImage(item.Name) && size <= 80L * 1024 * 1024 ? Decode(path, px) : null)
            ?? FromSandbox(path, size, px, ct);
    }

    static void Work()
    {
        while (true)
        {
            Signal.Wait();
            Request? req;
            lock (Pending)
            {
                if (Pending.Count == 0) continue;
                req = Pending.Last!.Value;
                Pending.RemoveLast();
            }
            if (!req.Wanted())
            {
                req.Done.TrySetResult(null);
                continue;
            }
            Bitmap? bmp = null;
            bool cached;
            lock (Cache) cached = Cache.TryGetValue(req.Key, out bmp);
            if (!cached)
            {
                try { bmp = req.Make(CancellationToken.None); }
                catch { bmp = null; }
                lock (Cache)
                {
                    if (!Cache.ContainsKey(req.Key))
                    {
                        Cache[req.Key] = bmp; // także „brak miniatury” - żeby nie próbować w kółko
                        CacheOrder.AddLast(req.Key);
                        while (CacheOrder.Count > CacheLimit)
                        {
                            // Bitmap może jeszcze być na ekranie - nie zwalniamy jej ręcznie, zrobi to GC.
                            Cache.Remove(CacheOrder.First!.Value);
                            CacheOrder.RemoveFirst();
                        }
                    }
                }
            }
            req.Done.TrySetResult(bmp);
        }
    }

    /// <summary>
    /// Miniatura z bufora pulpitu: <c>~/.cache/thumbnails/{normal,large,x-large}/md5(uri).png</c>. Starsza niż plik - pomijana.
    /// </summary>
    static Bitmap? FromDesktopCache(string path, DateTime modified, int px)
    {
        var root = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(root)) root = Path.Combine(KnownPaths.Profile, ".cache");
        var uri = new Uri(path).AbsoluteUri;
        var name = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(uri))).ToLowerInvariant() + ".png";
        var sizes = px <= 128 ? new[] { "normal", "large", "x-large" } : px <= 256 ? new[] { "large", "x-large", "normal" } : new[] { "x-large", "large", "normal" };
        foreach (var dir in sizes)
        {
            var file = Path.Combine(root, "thumbnails", dir, name);
            try
            {
                var fi = new FileInfo(file);
                if (!fi.Exists || fi.LastWriteTimeUtc < modified.ToUniversalTime().AddSeconds(-2)) continue;
                using var fs = File.OpenRead(file);
                return Bitmap.DecodeToWidth(fs, px, BitmapInterpolationMode.MediumQuality);
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// PDF i film bez miniatury w buforze: robi ją w piaskownicy (<see cref="SandboxPreview"/>) i dopisuje do wspólnego
    /// bufora pulpitu, więc następnym razem (i w innych programach) jest od razu.
    /// </summary>
    static Bitmap? FromSandbox(string path, long size, int px, CancellationToken ct)
    {
        if (SandboxPreview.KindOf(path) is not { } media || size <= 0 || media == SandboxPreview.Media.Pdf && size > 200L * 1024 * 1024) return null;
        var (slot, box) = ThumbnailStore.SlotFor(px);
        var modified = File.GetLastWriteTimeUtc(path);
        using var made = SandboxPreview.Render(path, box, ct, box: true);
        if (made == null) return null;
        ThumbnailStore.Save(ThumbnailStore.Root(), slot, path, File.ReadAllBytes(made.Image), modified);
        using var file = File.OpenRead(made.Image);
        return Bitmap.DecodeToWidth(file, Math.Min(px, box), BitmapInterpolationMode.MediumQuality);
    }

    static Bitmap? Decode(string path, int px)
    {
        try
        {
            if (PathUtil.IsSpecialFile(path)) return null; // potok „x.png” zająłby wątek miniatur na zawsze
            using var fs = File.OpenRead(path);
            return DecodeFit(fs, px);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Zmniejszenie przy dekodowaniu (szerokość = <paramref name="px"/>; pionowe zdjęcie mieści się w kafelku przez Stretch).</summary>
    static Bitmap? DecodeFit(Stream stream, int px) => Bitmap.DecodeToWidth(stream, px, BitmapInterpolationMode.MediumQuality);

    static Bitmap? DownloadImage(string uri, int px, CancellationToken ct)
    {
        try
        {
            using var ms = new MemoryStream();
            Remote.DownloadAsync(uri, ms, null, ct).GetAwaiter().GetResult();
            ms.Position = 0;
            return DecodeFit(ms, px);
        }
        catch
        {
            return null;
        }
    }
}
