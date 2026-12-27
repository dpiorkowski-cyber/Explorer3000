using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Explorer3000.Services;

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

        // Sam nagłówek: wymiary i ułożenie z EXIF, bez dekodowania obrazu.
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) return null;
        stream.Position = 0;
        int orientation = Orientation(stream);

        // JPEG dekoduje się od razu pomniejszony.
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.StreamSource = stream;
        if (Math.Max(width, height) > side)
        {
            if (width >= height) image.DecodePixelWidth = side;
            else image.DecodePixelHeight = side;
        }
        image.EndInit();
        image.Freeze();

        using var output = new MemoryStream();
        var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
        encoder.Frames.Add(BitmapFrame.Create(OnTile(image, orientation)));
        encoder.Save(output);
        return output.ToArray();
    }

    /// <summary>
    /// Piksele ułożone według EXIF i na tle kafelka (JPEG nie ma przezroczystości, więc przezroczyste miejsca wyszłyby
    /// czarne). Obrót liczony tutaj, bo nie każdy system daje obrócone piksele z kodeka.
    /// </summary>
    static BitmapSource OnTile(BitmapSource source, int orientation)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight;
        var pixels = new uint[width * height];
        bgra.CopyPixels(pixels, width * 4, 0);
        bool onSide = orientation is >= 5 and <= 8;
        int newWidth = onSide ? height : width, newHeight = onSide ? width : height;
        var turned = new uint[pixels.Length];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var (toX, toY) = orientation switch
                {
                    2 => (width - 1 - x, y),
                    3 => (width - 1 - x, height - 1 - y),
                    4 => (x, height - 1 - y),
                    5 => (y, x),
                    6 => (height - 1 - y, x),
                    7 => (height - 1 - y, width - 1 - x),
                    8 => (y, width - 1 - x),
                    _ => (x, y),
                };
                uint p = pixels[y * width + x], alpha = p >> 24;
                if (alpha != 255)
                {
                    uint Mix(uint colour, uint tile) => (colour * alpha + tile * (255 - alpha)) / 255;
                    p = Mix(p >> 16 & 255, 0x24) << 16 | Mix(p >> 8 & 255, 0x24) << 8 | Mix(p & 255, 0x2c);
                }
                turned[toY * newWidth + toX] = p;
            }
        return BitmapSource.Create(newWidth, newHeight, 96, 96, PixelFormats.Bgr32, null, turned, newWidth * 4);
    }

    /// <summary>
    /// Ułożenie zapisane w JPEG (EXIF, znacznik 0x0112), 1 = prosto. Czytane wprost z pliku: zapytanie o metadane przez
    /// kodek systemu nie działa wszędzie, a w innych formatach ułożenie prawie nie występuje.
    /// </summary>
    static int Orientation(Stream file)
    {
        Span<byte> mark = stackalloc byte[4];
        if (file.ReadAtLeast(mark[..2], 2, false) < 2 || mark[0] != 0xFF || mark[1] != 0xD8) return 1;
        // Segmenty przed obrazem (najwyżej kilkadziesiąt): szukany jest APP1 z nagłówkiem „Exif”.
        for (int segment = 0; segment < 64; segment++)
        {
            if (file.ReadAtLeast(mark, 4, false) < 4 || mark[0] != 0xFF || mark[1] is 0xDA or 0xD9) return 1;
            int length = (mark[2] << 8 | mark[3]) - 2;
            if (length < 0) return 1;
            if (mark[1] != 0xE1)
            {
                file.Seek(length, SeekOrigin.Current);
                continue;
            }
            var data = new byte[length];
            if (file.ReadAtLeast(data, length, false) < length) return 1;
            if (FromExif(data) is { } value) return value;
        }
        return 1;
    }

    /// <summary>Pierwszy katalog TIFF z bloku „Exif”; null = to nie ten blok.</summary>
    static int? FromExif(byte[] data)
    {
        if (data.Length < 14 || !data.AsSpan(0, 6).SequenceEqual("Exif\0\0"u8)) return null;
        var tiff = data.AsSpan(6).ToArray();
        bool big = tiff[0] == 'M';
        int Number(int at, int bytes)
        {
            if (at < 0 || at > tiff.Length - bytes) return 0;
            int n = 0;
            for (int i = 0; i < bytes; i++) n = n << 8 | tiff[at + (big ? i : bytes - 1 - i)];
            return n;
        }
        int directory = Number(4, 4), entries = Number(directory, 2);
        for (int i = 0; i < entries && i < 512; i++)
        {
            int entry = directory + 2 + i * 12;
            if (Number(entry, 2) == 0x0112) return Number(entry + 8, 2);
        }
        return 1;
    }
}
