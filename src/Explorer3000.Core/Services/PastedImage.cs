using System.Globalization;

namespace Explorer3000.Services;

/// <summary>Obrazek wklejony ze schowka (np. zrzut ekranu) jako nowy plik PNG z datą w nazwie.</summary>
public static class PastedImage
{
    static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length > 16 && data.StartsWith(Signature);

    /// <summary>„Obrazek 2026-12-24 07.15.03.png”: kropki zamiast dwukropków, bo tych nie przyjmuje Windows ani dysk FAT.</summary>
    public static string NameFor(DateTime when) =>
        L.T("Obrazek") + " " + when.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture) + ".png";

    /// <summary>Zapisuje w folderze pod wolną nazwą („… (2).png”) i zwraca pełną ścieżkę. Po błędzie nie zostawia połowy pliku.</summary>
    /// <param name="taken">Nazwa zajęta gdzie indziej, np. w folderze, do którego plik dopiero trafi.</param>
    public static string Save(string folder, ReadOnlySpan<byte> png, DateTime when, Func<string, bool>? taken = null)
    {
        if (!IsPng(png)) throw new InvalidDataException(L.T("W schowku nie ma obrazka, który da się zapisać."));
        var name = Path.GetFileNameWithoutExtension(NameFor(when));
        for (int n = 1; ; n++)
        {
            var path = Path.Combine(folder, n == 1 ? name + ".png" : $"{name} ({n}).png");
            if (n < 1000 && taken?.Invoke(Path.GetFileName(path)) == true) continue;
            FileStream file;
            try { file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (n < 1000 && PathUtil.Exists(path)) { continue; }
            try
            {
                using (file) file.Write(png);
                return path;
            }
            catch
            {
                try { File.Delete(path); } catch { }
                throw;
            }
        }
    }
}
