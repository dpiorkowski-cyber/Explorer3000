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
    /// modyfikacji, a na Windows atrybuty ukryty / systemowy / tylko do odczytu, na Linuksie uprawnienia
    /// (z NTFS, FAT i exFAT zwykłe, patrz <see cref="CopyMode"/>).
    /// </summary>
    /// <param name="replaces">Plik, którego miejsce zajmie potem <paramref name="dst"/>, gdy to plik tymczasowy.</param>
    /// <returns>True, gdy to program albo skrypt, który stracił prawo wykonywania (<see cref="CopyMode"/>).</returns>
    public static bool Copy(string src, string dst, Action<long> onBytes, CancellationToken ct, string? replaces = null)
    {
        var info = new FileInfo(src);
        // Potok, gniazdo, urządzenie: otwarcie czekałoby w nieskończoność na drugą stronę (i nie dałoby się przerwać).
        if (UnixNative.Supported && UnixNative.Stat(src, follow: true, out var st) && st.IsSpecial)
            throw new IOException(SpecialFileText(src));
        if (OperatingSystem.IsWindows() && info.Length >= UnbufferedThreshold)
        {
            if (UnbufferedCopy.TryCopy(src, dst, onBytes, ct)) return false; // czasy i atrybuty kopiuje sam system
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
        File.SetLastWriteTimeUtc(dst, FileDate.Utc(info));
        if (!OperatingSystem.IsWindows())
        {
            try { return CopyMode.ApplyToFile(src, dst, replaces); } catch { }
        }
        else
        {
            var keep = info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
            if (keep != 0)
            {
                try { File.SetAttributes(dst, keep | FileAttributes.Archive); } catch { }
            }
        }
        return false;
    }

    /// <summary>
    /// Kopia przez plik tymczasowy obok celu (<see cref="PartSuffix"/>), potem podmiana: przerwanie albo błąd
    /// w połowie nie zostawia uciętego pliku i nie niszczy pliku, który miał zostać zastąpiony. Wynik jak w <see cref="Copy"/>.
    /// </summary>
    public static bool CopySafe(string src, string dst, bool overwrite, Action<long> onBytes, CancellationToken ct)
    {
        WinNames.Check(src);
        WinNames.Check(dst);
        if (!overwrite && PathUtil.Exists(dst)) throw new IOException(L.T($"Plik „{Path.GetFileName(dst)}” już istnieje."));
        var part = ReservePart(dst);
        try
        {
            bool lostExecute = Copy(src, part, onBytes, ct, overwrite ? dst : null);
            if (overwrite) MoveOver(part, dst);
            else PathUtil.Move(part, dst); // nie zastąpi nawet pliku, który pojawił się w trakcie kopiowania
            return lostExecute;
        }
        catch
        {
            TryDelete(part);
            throw;
        }
    }

    /// <summary>
    /// Zmiana nazwy, która zastępuje plik w celu. Windows odmawia, gdy tamten jest tylko do odczytu (np. każdy plik
    /// w <c>.git/objects</c>): na czas zamiany zdejmujemy atrybut, a po nieudanej wraca.
    /// </summary>
    internal static void MoveOver(string from, string to)
    {
        FileAttributes? locked = null;
        if (OperatingSystem.IsWindows() && new FileInfo(to) is { Exists: true, IsReadOnly: true, LinkTarget: null } old)
        {
            locked = old.Attributes;
            File.SetAttributes(to, old.Attributes & ~FileAttributes.ReadOnly);
        }
        try { File.Move(from, to, overwrite: true); }
        catch
        {
            if (locked is { } attributes)
                try { File.SetAttributes(to, attributes); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Nazwa pliku tymczasowego obok <paramref name="dst"/>. Zwykle „nazwa.e3k-part”; krótka losowa, gdy nazwa jest
    /// długa (dopisek nie zmieściłby się w limicie systemu plików) albo taki plik już jest (czyjś - nie nadpisujemy).
    /// </summary>
    internal static string PartName(string dst)
    {
        var plain = dst + PartSuffix;
        // 143 bajty: najniższy z limitów nazw, jakie się spotyka (eCryptfs).
        if (System.Text.Encoding.UTF8.GetByteCount(Path.GetFileName(plain)) <= 143 && !FsEntry.Exists(plain)) return plain;
        return Path.Combine(Path.GetDirectoryName(dst)!, ".e3k-" + Guid.NewGuid().ToString("N")[..12] + PartSuffix);
    }

    /// <summary>
    /// <see cref="PartName"/> zajęta od razu pustym plikiem: dwie kopie do tej samej nazwy naraz (dwa okna,
    /// synchronizacja) pisałyby inaczej do jednego pliku tymczasowego i kasowały go sobie nawzajem.
    /// </summary>
    static string ReservePart(string dst)
    {
        while (true)
        {
            var part = PartName(dst);
            try
            {
                new FileStream(part, FileMode.CreateNew, FileAccess.Write).Dispose();
                return part;
            }
            catch (IOException) when (FsEntry.Exists(part)) { } // ktoś był szybszy - następna nazwa jest losowa
        }
    }

    internal static string SpecialFileText(string path) =>
        L.T($"„{Path.GetFileName(path)}” to potok, gniazdo albo urządzenie - nie da się go skopiować");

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
