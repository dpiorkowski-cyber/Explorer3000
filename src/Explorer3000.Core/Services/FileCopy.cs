using System.Buffers;
using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>Czego kopia nie dostała, choć oryginał to ma: dysk docelowy tego nie przechowuje.</summary>
[Flags]
public enum CopyLoss
{
    None = 0,
    /// <summary>Program albo skrypt z dysku bez uprawnień stracił prawo wykonywania (<see cref="CopyMode"/>).</summary>
    Execute = 1,
    /// <summary>Dodatkowe atrybuty: etykiety, adres pobrania, ACL (<see cref="UnixAttributes"/>).</summary>
    Attributes = 2,
}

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
    /// (z NTFS, FAT i exFAT zwykłe, patrz <see cref="CopyMode"/>), dodatkowe atrybuty i puste miejsca w pliku.
    /// </summary>
    /// <param name="replaces">Plik, którego miejsce zajmie potem <paramref name="dst"/>, gdy to plik tymczasowy.</param>
    /// <param name="clone">
    /// Na btrfs i XFS wolno zrobić kopię, która dzieli dane z oryginałem: gotowa od razu i nie zajmuje miejsca. Tylko do
    /// zwykłego kopiowania i przenoszenia. Synchronizacja i kopie zapasowe mają mieć własne dane, bo uszkodzone miejsce
    /// na dysku psuje oryginał razem z klonem.
    /// </param>
    public static CopyLoss Copy(string src, string dst, Action<long> onBytes, CancellationToken ct, string? replaces = null, bool clone = false) =>
        Copy(src, dst, onBytes, ct, replaces, clone, reserved: null);

    /// <param name="reserved">Otwarty, pusty plik <paramref name="dst"/> (drugie otwarcie przy każdym z tysięcy małych plików to jedna trzecia czasu).</param>
    static CopyLoss Copy(string src, string dst, Action<long> onBytes, CancellationToken ct, string? replaces, bool clone, FileStream? reserved)
    {
        using var opened = reserved; // zamknięty także po błędzie, zanim ktoś go usunie
        var info = new FileInfo(src);
        // Potok, gniazdo, urządzenie: otwarcie czekałoby w nieskończoność na drugą stronę (i nie dałoby się przerwać).
        bool known = UnixNative.Stat(src, follow: true, out var st);
        if (known && st.IsSpecial)
            throw new IOException(SpecialFileText(src));
        if (OperatingSystem.IsWindows() && info.Length >= UnbufferedThreshold)
        {
            reserved?.Dispose();
            reserved = null;
            if (UnbufferedCopy.TryCopy(src, dst, onBytes, ct)) return CopyLoss.None; // czasy i atrybuty kopiuje sam system
            TryDelete(dst); // np. plik otwarty przez inny program albo cel bez obsługi - zwykła kopia niżej
        }
        // FileShare.ReadWrite: da się skopiować plik otwarty przez inny program (np. w AppData), jeśli ten na to pozwala.
        using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan))
        using (var target = reserved ?? new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 0))
        {
            if (clone && info.Length > 0 && UnixCopy.TryClone(input.SafeFileHandle, target.SafeFileHandle)) onBytes(info.Length);
            // Zajmuje mniej, niż wynosi rozmiar: są w nim puste miejsca (obraz dysku maszyny, plik w trakcie pobierania).
            else CopyData(input, target, info.Length, known && UnixCopy.Supported && st.Blocks * 512 < st.Size, onBytes, ct);
        }
        File.SetLastWriteTimeUtc(dst, FileDate.Utc(info));
        var loss = CopyLoss.None;
        if (!OperatingSystem.IsWindows())
        {
            var attributes = UnixAttributes.Read(src);
            if (attributes.Count > 0 && !UnixAttributes.WriteUser(dst, attributes)) loss |= CopyLoss.Attributes;
            try { if (CopyMode.ApplyToFile(src, dst, replaces)) loss |= CopyLoss.Execute; } catch { }
            if (attributes.Count > 0 && !UnixAttributes.WriteAcl(dst, attributes)) loss |= CopyLoss.Attributes;
        }
        else
        {
            var keep = info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
            if (keep != 0)
            {
                try { File.SetAttributes(dst, keep | FileAttributes.Archive); } catch { }
            }
        }
        return loss;
    }

    /// <summary>Przepisuje treść. <paramref name="sparse"/>: puste miejsca omija, w kopii też nie zajmą dysku.</summary>
    static void CopyData(FileStream input, FileStream output, long length, bool sparse, Action<long> onBytes, CancellationToken ct)
    {
        if (length > 0) output.SetLength(length);
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(length, 1 << 12, 1 << 20));
        try
        {
            long total = 0, unflushed = 0, dataEnd = sparse ? 0 : long.MaxValue;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (total >= dataEnd)
                {
                    if (UnixCopy.NextData(input.SafeFileHandle, total) is not { } data)
                    {
                        total = Math.Max(total, RandomAccess.GetLength(input.SafeFileHandle)); // na końcu też puste miejsce
                        onBytes(total);
                        break;
                    }
                    (total, dataEnd) = data;
                    input.Position = output.Position = total;
                }
                int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, dataEnd - total));
                if (n <= 0) break;
                output.Write(buffer, 0, n);
                total += n;
                unflushed += n;
                // Duży plik: zapis na dysk co 64 MB, żeby w pamięci nie rosła kolejka danych do zapisu.
                if (unflushed >= FlushEvery)
                {
                    output.Flush(flushToDisk: true);
                    unflushed = 0;
                }
                onBytes(total);
            }
            if (output.Length != total) output.SetLength(total);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>
    /// Kopia przez plik tymczasowy obok celu (<see cref="PartSuffix"/>), potem podmiana: przerwanie albo błąd
    /// w połowie nie zostawia uciętego pliku i nie niszczy pliku, który miał zostać zastąpiony. Wynik jak w <see cref="Copy"/>.
    /// </summary>
    public static CopyLoss CopySafe(string src, string dst, bool overwrite, Action<long> onBytes, CancellationToken ct, bool clone = false)
    {
        WinNames.Check(src);
        WinNames.Check(dst);
        if (!overwrite && PathUtil.Exists(dst)) throw new IOException(L.T($"Plik „{Path.GetFileName(dst)}” już istnieje."));
        var (part, reserved) = ReservePart(dst);
        try
        {
            var loss = Copy(src, part, onBytes, ct, overwrite ? dst : null, clone, reserved);
            if (overwrite) MoveOver(part, dst);
            else PathUtil.Move(part, dst); // nie zastąpi nawet pliku, który pojawił się w trakcie kopiowania
            return loss;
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
    static (string Path, FileStream Open) ReservePart(string dst)
    {
        while (true)
        {
            var part = PartName(dst);
            try
            {
                return (part, new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0));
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
