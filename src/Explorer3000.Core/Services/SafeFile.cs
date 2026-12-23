using System.Text.Json;

namespace Explorer3000.Services;

/// <summary>
/// Zapis plików z ustawieniami i sekretami (config.json, baza hostów, kopie): przez osobny plik tymczasowy i zamianę,
/// więc przerwanie w połowie albo pełny dysk zostawia poprzednią zawartość. Prawa 600 od utworzenia (foldery 700),
/// dowiązanie symboliczne (dotfiles) - zapis idzie do celu, plik tylko do odczytu - odmowa na obu systemach.
/// </summary>
public static class SafeFile
{
    const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    static int _sequence;

    /// <summary>Folder (z brakującymi nadrzędnymi) tylko dla właściciela; istniejącego nie zmienia.</summary>
    public static void CreateDirectory(string dir)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
        else Directory.CreateDirectory(dir, OwnerOnly | UnixFileMode.UserExecute);
    }

    /// <summary>Nowy plik tylko dla właściciela. Istniejący = wyjątek.</summary>
    public static FileStream CreateNew(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnly;
        return new FileStream(path, options);
    }

    /// <summary>Plik, do którego naprawdę idzie zapis: cel dowiązania (także jeszcze nieistniejący) albo ta ścieżka.</summary>
    public static string Target(string path)
    {
        path = Path.GetFullPath(path);
        if (new FileInfo(path).LinkTarget == null) return path;
        return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
    }

    /// <summary>Zastępuje zawartość pliku w całości albo wcale. Błędy (brak miejsca, brak praw) jako wyjątki.</summary>
    public static void Write(string path, ReadOnlySpan<byte> data)
    {
        var target = Target(path);
        var info = new FileInfo(target);
        if (info.Exists && info.IsReadOnly) throw new UnauthorizedAccessException(L.T($"Plik jest tylko do odczytu: {target}"));
        CreateDirectory(Path.GetDirectoryName(target)!);
        // Nazwa osobna dla procesu i zapisu: okno i przebieg z harmonogramu nie piszą do tego samego pliku.
        var tmp = $"{target}.{Environment.ProcessId}-{Interlocked.Increment(ref _sequence)}.tmp";
        try
        {
            File.Delete(tmp);
            using (var f = CreateNew(tmp))
            {
                f.Write(data);
                f.Flush(flushToDisk: true);
            }
            Move(tmp, target);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Kopia pliku obok (uszkodzonego albo sprzed przywrócenia) jako <c>plik.przyrostek</c>, z prawami 600.
    /// Wcześniejszej kopii z inną treścią nie nadpisuje - następna dostaje datę w nazwie. Zwraca ścieżkę kopii.
    /// </summary>
    public static string CopyAside(string path, string suffix)
    {
        var data = File.ReadAllBytes(path);
        var copy = $"{path}.{suffix}";
        for (int i = 1; File.Exists(copy); i++)
        {
            if (File.ReadAllBytes(copy).AsSpan().SequenceEqual(data)) return copy;
            copy = $"{path}.{suffix}-{DateTime.Now:yyyy-MM-dd_HHmmss}" + (i > 1 ? $"-{i}" : "");
        }
        using var f = CreateNew(copy);
        f.Write(data);
        return copy;
    }

    /// <summary>
    /// Słownik z pliku JSON przed zmianą i zapisem: brak pliku = pusty, uszkodzony = kopia obok (<c>plik.broken</c>)
    /// i pusty, nieodczytany = wyjątek (zapisu nie wolno zrobić, bo skasowałby pozostałe wpisy).
    /// </summary>
    public static Dictionary<string, T> ReadForUpdate<T>(string path)
    {
        if (!File.Exists(path)) return new();
        var json = File.ReadAllText(path);
        try { return JsonSerializer.Deserialize<Dictionary<string, T>>(json) ?? new(); }
        catch (JsonException)
        {
            CopyAside(path, "broken");
            return new();
        }
    }

    static void Move(string from, string to)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(from, to, overwrite: true);
                return;
            }
            // Windows: plik na chwilę otwarty przez inny program (antywirus, drugie okno).
            catch (Exception ex) when (attempt < 5 && OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
