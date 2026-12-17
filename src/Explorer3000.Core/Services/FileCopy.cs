using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>
/// Kopia pliku z postępem i przerywaniem - wspólna dla synchronizacji i zwykłego kopiowania (Ctrl+C / Ctrl+V,
/// przeciąganie). Duże pliki na Windows: <c>CopyFileEx</c> bez buforowania (jak Eksplorator i <c>robocopy /J</c>).
/// Zwykły zapis przez pamięć podręczną przy szybkim źródle i wolnym celu (np. dysk USB) zapełnia pamięć danymi
/// czekającymi na zapis: system co chwilę wstrzymuje kopiowanie (prędkość „falami”), a wypychane z pamięci programy
/// trafiają do pliku stronicowania i przycina się cały komputer.
/// </summary>
public static class FileCopy
{
    /// <summary>Od tej wielkości plik na Windows idzie bez pamięci podręcznej systemu (<see cref="UnbufferedCopy"/>).</summary>
    public const long UnbufferedThreshold = 64L * 1024 * 1024;
    /// <summary>Co ile bajtów zwykłe kopiowanie wymusza zapis na dysk (ogranicza dane czekające w pamięci).</summary>
    const long FlushEvery = 64L * 1024 * 1024;
    /// <summary>Plik w trakcie kopiowania (zwykłe kopiowanie); po przerwaniu albo błędzie znika.</summary>
    public const string PartSuffix = ".e3k-part";

    /// <summary>
    /// Kopiuje <paramref name="src"/> do <paramref name="dst"/> (nadpisuje <paramref name="dst"/>). Zachowuje czas
    /// modyfikacji, a na Windows atrybuty ukryty / systemowy / tylko do odczytu, na Linuksie uprawnienia.
    /// </summary>
    public static void Copy(string src, string dst, Action<long> onBytes, CancellationToken ct)
    {
        var info = new FileInfo(src);
        if (OperatingSystem.IsWindows() && info.Length >= UnbufferedThreshold)
        {
            if (UnbufferedCopy.TryCopy(src, dst, onBytes, ct)) return; // czasy i atrybuty kopiuje sam system
            TryDelete(dst); // np. plik otwarty przez inny program albo cel bez obsługi - zwykła kopia niżej
        }
        // FileShare.ReadWrite: da się skopiować plik otwarty przez inny program (np. w AppData), jeśli ten na to pozwala.
        using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
        using (var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            if (info.Length > 0) output.SetLength(info.Length);
            var buffer = new byte[1 << 20];
            long total = 0, flushed = 0;
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buffer, 0, n);
                total += n;
                // Duży plik: zapis na dysk co 64 MB, żeby w pamięci nie rosła kolejka danych do zapisu.
                if (total - flushed >= FlushEvery)
                {
                    output.Flush(flushToDisk: true);
                    flushed = total;
                }
                onBytes(total);
            }
            if (output.Length != total) output.SetLength(total);
        }
        File.SetLastWriteTimeUtc(dst, info.LastWriteTimeUtc);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(dst, File.GetUnixFileMode(src)); } catch { }
        }
        else
        {
            var keep = info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
            if (keep != 0)
            {
                try { File.SetAttributes(dst, keep | FileAttributes.Archive); } catch { }
            }
        }
    }

    /// <summary>
    /// Kopia przez plik tymczasowy obok celu (<see cref="PartSuffix"/>), potem podmiana: przerwanie albo błąd
    /// w połowie nie zostawia uciętego pliku i nie niszczy pliku, który miał zostać zastąpiony.
    /// </summary>
    public static void CopySafe(string src, string dst, bool overwrite, Action<long> onBytes, CancellationToken ct)
    {
        if (!overwrite && PathUtil.Exists(dst)) throw new IOException(L.T($"Plik „{Path.GetFileName(dst)}” już istnieje."));
        var part = dst + PartSuffix;
        try
        {
            Copy(src, part, onBytes, ct);
            File.Move(part, dst, overwrite);
        }
        catch
        {
            TryDelete(part);
            throw;
        }
    }

    static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch { }
    }
}
