using SkiaSharp;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Zmniejszanie zdjęć dla widoku na telewizor (<see cref="Explorer3000.Services.Sharing.HttpsShareServer.Thumbnailer"/>):
/// obrót z EXIF (telewizory go często nie znają), wynik w JPEG. Wołane z wątków serwera.
/// </summary>
public static class ShareThumbnailer
{
    /// <summary>Większego obrazu nie dekodujemy: mały plik potrafi się rozpakować do gigabajtów.</summary>
    const long MaxPixels = 80_000_000;

    const long MaxFile = 80L * 1024 * 1024;

    public static byte[]? Make(string path, int side)
    {
        if (new FileInfo(path).Length > MaxFile) return null;
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(new SKManagedStream(stream, disposeManagedStream: false));
        if (codec == null) return null;
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaxPixels) return null;
        float scale = Math.Min(1f, (float)side / Math.Max(info.Width, info.Height));
        // JPEG dekoduje się od razu pomniejszony (1/2, 1/4, 1/8), inne formaty w całości.
        var decoded = codec.GetScaledDimensions(scale);
        var target = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(target);
        var result = codec.GetPixels(target, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;

        int w = Math.Max(1, (int)Math.Round(info.Width * scale)), h = Math.Max(1, (int)Math.Round(info.Height * scale));
        var origin = codec.EncodedOrigin;
        bool turned = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        using var surface = SKSurface.Create(new SKImageInfo(turned ? h : w, turned ? w : h, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface == null) return null;
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(0x24, 0x24, 0x2c)); // przezroczyste PNG na tle kafelka
        canvas.SetMatrix(Orientation(origin, w, h));
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, SKRect.Create(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var snapshot = surface.Snapshot();
        using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, 82);
        return data?.ToArray();
    }

    /// <summary>Przejście z obrazu w pliku (<paramref name="w"/> × <paramref name="h"/>) do ułożenia z EXIF.</summary>
    static SKMatrix Orientation(SKEncodedOrigin origin, float w, float h)
    {
        var (a, b, c, d, e, f) = origin switch
        {
            SKEncodedOrigin.TopRight => (-1f, 0f, w, 0f, 1f, 0f),
            SKEncodedOrigin.BottomRight => (-1f, 0f, w, 0f, -1f, h),
            SKEncodedOrigin.BottomLeft => (1f, 0f, 0f, 0f, -1f, h),
            SKEncodedOrigin.LeftTop => (0f, 1f, 0f, 1f, 0f, 0f),
            SKEncodedOrigin.RightTop => (0f, -1f, h, 1f, 0f, 0f),
            SKEncodedOrigin.RightBottom => (0f, -1f, h, -1f, 0f, w),
            SKEncodedOrigin.LeftBottom => (0f, 1f, 0f, -1f, 0f, w),
            _ => (1f, 0f, 0f, 0f, 1f, 0f),
        };
        return new SKMatrix(a, b, c, d, e, f, 0, 0, 1);
    }
}
