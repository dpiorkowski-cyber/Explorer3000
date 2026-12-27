using System.Security.Cryptography;
using System.Text;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Pomniejszone obrazy dla widoku na telewizor: najpierw bufor miniatur pulpitu (<c>~/.cache/thumbnails</c>, także filmy),
/// potem funkcja programu (<see cref="HttpsShareServer.Thumbnailer"/>). Wynik zostaje w pamięci, żeby przewijanie listy
/// nie liczyło wszystkiego od nowa. Najwyżej dwa zmniejszenia naraz: telewizor prosi o dziesiątki obrazów jednocześnie.
/// </summary>
static class TvThumbnails
{
    const long CacheBytes = 48L * 1024 * 1024;
    const int CacheEntries = 2000;

    sealed record Entry((string Path, int Side) Key, DateTime Written, long Length, byte[]? Data);

    static readonly Dictionary<(string, int), LinkedListNode<Entry>> Cache = new();
    static readonly LinkedList<Entry> Order = new(); // ostatnio użyte na końcu
    static long _bytes;
    static readonly SemaphoreSlim Gate = new(2);

    /// <summary>Obraz JPEG albo PNG o dłuższym boku ok. <paramref name="side"/> pikseli; null = nie ma jak go zrobić.</summary>
    public static async Task<byte[]?> GetAsync(FileInfo file, int side, bool image, CancellationToken ct)
    {
        DateTime written;
        long length;
        try { (written, length) = (file.LastWriteTimeUtc, file.Length); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { return null; }

        var key = (file.FullName, side);
        if (TryCached(key, written, length, out var hit)) return hit;
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TryCached(key, written, length, out hit)) return hit;
            var data = await Task.Run(() => Make(file.FullName, written, side, image), ct).ConfigureAwait(false);
            Store(new Entry(key, written, length, data));
            return data;
        }
        finally { Gate.Release(); }
    }

    static byte[]? Make(string path, DateTime writtenUtc, int side, bool image)
    {
        if (side <= 512 && FromDesktopCache(path, writtenUtc) is { } cached) return cached;
        if (!image || PathUtil.IsSpecialFile(path)) return null;
        try { return HttpsShareServer.Thumbnailer?.Invoke(path, side); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; } // uszkodzony obraz: zostaje ikona
    }

    /// <summary>Bufor miniatur freedesktop: <c>{x-large,large}/md5(uri).png</c>. Starszy niż plik się nie liczy.</summary>
    internal static byte[]? FromDesktopCache(string path, DateTime writtenUtc, string? root = null)
    {
        if (OperatingSystem.IsWindows()) return null;
        root ??= Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        try
        {
            var name = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(new Uri(path).AbsoluteUri))).ToLowerInvariant() + ".png";
            foreach (var size in new[] { "x-large", "large" })
            {
                var file = new FileInfo(Path.Combine(root, "thumbnails", size, name));
                if (!file.Exists || file.Length > 4 * 1024 * 1024 || file.LastWriteTimeUtc < writtenUtc.AddSeconds(-2)) continue;
                return File.ReadAllBytes(file.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException) { }
        return null;
    }

    static bool TryCached((string, int) key, DateTime written, long length, out byte[]? data)
    {
        lock (Cache)
        {
            data = null;
            if (!Cache.TryGetValue(key, out var node) || node.Value.Written != written || node.Value.Length != length) return false;
            Order.Remove(node);
            Order.AddLast(node);
            data = node.Value.Data;
            return true;
        }
    }

    static void Store(Entry entry)
    {
        lock (Cache)
        {
            if (Cache.Remove(entry.Key, out var old)) Drop(old);
            Cache[entry.Key] = Order.AddLast(entry);
            _bytes += entry.Data?.Length ?? 0;
            while (Order.First is { } first && (_bytes > CacheBytes || Order.Count > CacheEntries))
            {
                Cache.Remove(first.Value.Key);
                Drop(first);
            }
        }
    }

    static void Drop(LinkedListNode<Entry> node)
    {
        _bytes -= node.Value.Data?.Length ?? 0;
        Order.Remove(node);
    }
}
