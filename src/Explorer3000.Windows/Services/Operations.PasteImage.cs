using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Explorer3000.Services;

/// <summary>Obrazek ze schowka (zrzut ekranu) wklejony jako plik PNG.</summary>
public sealed partial class Operations
{
    static bool ClipboardHasImage()
    {
        try { return Clipboard.ContainsData("PNG") || Clipboard.ContainsImage(); }
        catch { return false; }
    }

    /// <summary>PNG ze schowka. Programy, które go nie dają, dają sam obraz: zapisuje się bez przezroczystości.</summary>
    static byte[]? ClipboardPng()
    {
        if (Clipboard.GetData("PNG") is MemoryStream png) return png.ToArray();
        if (!Clipboard.ContainsImage() || Clipboard.GetImage() is not { } image) return null;
        // Obrazek z formatu DIB ma często samą przezroczystość (kanał alfa z zer), więc plik wyszedłby pusty.
        var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(opaque));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    async Task PasteImageAsync(string targetDir)
    {
        string? temp = null;
        try
        {
            if (ClipboardPng() is not { } png)
            {
                Status(L.T("W schowku nie ma plików ani obrazka"));
                return;
            }
            temp = Directory.CreateTempSubdirectory("explorer3000-obrazek-").FullName;
            var folder = temp;
            var file = await Task.Run(() => PastedImage.Save(folder, png, DateTime.Now, name => PathUtil.Exists(Path.Combine(targetDir, name))));
            await TransferAsync([file], targetDir, isMove: false, temporarySource: true);
        }
        catch (Exception ex)
        {
            Warn(L.T($"Nie udało się zapisać obrazka ze schowka: {ex.Message}"));
        }
        finally
        {
            if (temp != null) ArchiveUi.TryDelete(temp);
        }
    }
}
