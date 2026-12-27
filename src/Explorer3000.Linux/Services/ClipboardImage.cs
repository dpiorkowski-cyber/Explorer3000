using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Obrazek w schowku systemu, np. zrzut ekranu albo „Kopiuj obraz” z przeglądarki. Pliki w schowku mają pierwszeństwo.</summary>
public static class ClipboardImage
{
    static readonly DataFormat<byte[]> Png = DataFormat.CreateBytesPlatformFormat("image/png");

    /// <summary>Formaty, które program graficzny mógł dać zamiast PNG. Zapis i tak jest w PNG.</summary>
    static readonly DataFormat<byte[]>[] Other =
        new[] { "image/jpeg", "image/webp", "image/bmp", "image/gif" }.Select(DataFormat.CreateBytesPlatformFormat).ToArray();

    /// <summary>Czy przy ostatnim sprawdzeniu schowka był w nim obrazek (stan „Wklej” w menu).</summary>
    public static bool Available { get; private set; }

    /// <summary>Same nazwy formatów, bez pobierania obrazka: wołane przy każdym powrocie do okna.</summary>
    public static async Task CheckAsync(IClipboard clipboard, bool hasFiles)
    {
        try { Available = !hasFiles && (await clipboard.GetDataFormatsAsync()).Any(IsImage); }
        catch { Available = false; }
    }

    static bool IsImage(DataFormat format) => format.Equals(DataFormat.Bitmap) || format.Equals(Png) || Other.Any(format.Equals);

    /// <summary>Treść PNG. Null, gdy w schowku nie ma obrazka albo nie da się go odczytać.</summary>
    public static async Task<byte[]?> ReadPngAsync(IClipboard clipboard)
    {
        var data = await clipboard.TryGetDataAsync();
        if (data == null) return null;
        try
        {
            // Gotowy PNG bez przepakowania: zostaje rozdzielczość i profil kolorów.
            if (data.Contains(Png) && await data.TryGetValueAsync(Png) is { } png && PastedImage.IsPng(png)) return png;
            if (data.Contains(DataFormat.Bitmap) && await data.TryGetBitmapAsync() is { } bitmap)
                using (bitmap) return await Encode(bitmap);
            foreach (var format in Other)
                if (data.Contains(format) && await data.TryGetValueAsync(format) is { Length: > 0 } bytes)
                    using (var decoded = new Bitmap(new MemoryStream(bytes))) return await Encode(decoded);
            return null;
        }
        finally
        {
            (data as IDisposable)?.Dispose();
        }
    }

    static Task<byte[]> Encode(Bitmap bitmap) => Task.Run(() =>
    {
        using var file = new MemoryStream();
        bitmap.Save(file);
        return file.ToArray();
    });
}
