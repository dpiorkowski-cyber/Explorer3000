using System.Security.Cryptography;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Wspólny bufor miniatur pulpitu (<c>~/.cache/thumbnails</c>, standard freedesktop): te same pliki czytają Dolphin,
/// Nautilus i Nemo, więc to, co policzy Explorer, przydaje się też im.
/// </summary>
public static class ThumbnailStore
{
    /// <summary>Folder i wielkość boku dla miniatury o podanej liczbie pikseli.</summary>
    public static (string Folder, int Size) SlotFor(int px) => px <= 128 ? ("normal", 128) : px <= 256 ? ("large", 256) : ("x-large", 512);

    public static string Root() =>
        Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } x ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "thumbnails");

    public static string UriFor(string path) => new Uri(path).AbsoluteUri;

    public static string NameFor(string uri) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(uri))).ToLowerInvariant() + ".png";

    /// <summary>
    /// Zapisuje miniaturę pliku <paramref name="path"/> z polami <c>Thumb::URI</c> i <c>Thumb::MTime</c>, bez których inne
    /// programy ją odrzucają. Foldery i plik tylko dla właściciela (miniatura pokazuje treść). Fałsz: się nie udało.
    /// </summary>
    public static bool Save(string root, string slot, string path, byte[] png, DateTime modifiedUtc)
    {
        try
        {
            var uri = UriFor(path);
            var folder = Path.Combine(root, slot);
            CreatePrivate(root);
            CreatePrivate(folder);
            var data = WithText(png, ("Thumb::URI", uri), ("Thumb::MTime", new DateTimeOffset(modifiedUtc, TimeSpan.Zero).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)), ("Software", "Explorer3000"));
            if (data == null) return false;
            var temp = Path.Combine(folder, ".e3k-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var file = new FileStream(temp, options)) file.Write(data);
                File.Move(temp, Path.Combine(folder, NameFor(uri)), overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException)
        {
            return false;
        }
    }

    static void CreatePrivate(string folder)
    {
        if (Directory.Exists(folder)) return;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>PNG z dodanymi polami tekstowymi (przed końcem pliku). Null, gdy to nie jest PNG.</summary>
    public static byte[]? WithText(byte[] png, params (string Key, string Value)[] entries)
    {
        if (!PastedImage.IsPng(png) || png.Length < 20 || !png.AsSpan(png.Length - 8, 4).SequenceEqual("IEND"u8)) return null;
        int end = png.Length - 12; // długość, „IEND”, suma
        using var result = new MemoryStream();
        result.Write(png, 0, end);
        foreach (var (key, value) in entries)
        {
            var body = Encoding.Latin1.GetBytes(key + "\0" + value);
            var chunk = new byte[4 + body.Length];
            "tEXt"u8.CopyTo(chunk);
            body.CopyTo(chunk, 4);
            WriteNumber(result, (uint)body.Length);
            result.Write(chunk);
            WriteNumber(result, Crc32(chunk));
        }
        result.Write(png, end, 12);
        return result.ToArray();
    }

    static void WriteNumber(Stream s, uint v) => s.Write([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);

    static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}
