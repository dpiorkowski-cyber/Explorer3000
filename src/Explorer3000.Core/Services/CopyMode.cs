namespace Explorer3000.Services;

/// <summary>
/// Uprawnienia kopii na Linuksie. NTFS, FAT i exFAT nie przechowują uprawnień Uniksa: system pokazuje przy każdym
/// pliku te same, z opcji montowania (zwykle <c>rwxr-xr-x</c>). Przepisane na dysk linuksowy robiłyby program
/// z każdego zdjęcia, więc kopia dostaje stamtąd zwykłe uprawnienia nowego pliku. Między dyskami, które mają
/// uprawnienia, kopia zachowuje je bez zmian.
/// </summary>
public static class CopyMode
{
    const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
    const UnixFileMode OwnerAll = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    const UnixFileMode Permissions = (UnixFileMode)0x1FF; // 0777, bez setuid, setgid i sticky

    static readonly Lazy<UnixFileMode> ProcessUmask = new(() => ReadUmask("/proc/self/status"));

    /// <summary>Uprawnienia, które system zabiera nowym plikom tego programu.</summary>
    internal static UnixFileMode Umask => ProcessUmask.Value;

    /// <summary>
    /// Nadaje kopii uprawnienia. <paramref name="replaces"/> to plik, którego miejsce kopia zajmie („Zastąp”,
    /// synchronizacja). Zwraca true, gdy program albo skrypt stracił przy tym prawo wykonywania.
    /// </summary>
    internal static bool ApplyToFile(string source, string copy, string? replaces)
    {
        if (OperatingSystem.IsWindows()) return false;
        var mode = CopyOwner.Allowed(File.GetUnixFileMode(source));
        UnixFileMode? old = replaces != null && FsEntry.LinkTarget(replaces) == null && File.Exists(replaces) ? File.GetUnixFileMode(replaces) : null;
        // Najczęstszy przypadek (rw-r--r--) nie wymaga pytania o system plików: wynik byłby ten sam.
        if (old == null && mode == Ordinary(mode, Umask) || !FromForeign(source, copy))
        {
            File.SetUnixFileMode(copy, mode);
            return false;
        }
        bool program = ((mode | old.GetValueOrDefault()) & Execute) != 0 && Executables.Detect(source) != ExecKind.None;
        var result = ForFile(mode, old, program, Umask);
        File.SetUnixFileMode(copy, result);
        return program && (result & Execute) == 0;
    }

    /// <summary>Uprawnienia nowego folderu <paramref name="dest"/> (jeszcze go nie ma) skopiowanego z <paramref name="source"/>.</summary>
    internal static UnixFileMode? ForNewFolder(string source, string dest)
    {
        if (OperatingSystem.IsWindows()) return null;
        var mode = File.GetUnixFileMode(source);
        var ordinary = ForFolder(mode, Umask);
        return mode == ordinary || !FromForeign(source, Path.GetDirectoryName(dest) ?? dest) ? mode : ordinary;
    }

    /// <summary>
    /// Plik z dysku bez uprawnień. Zastępowany plik oddaje swoje (jak przy <c>cp</c>), ale prawo wykonywania zostaje
    /// tylko programom i skryptom: to, co skopiowano dawniej z nadmiarowym, „Zastąp” naprawia.
    /// </summary>
    internal static UnixFileMode ForFile(UnixFileMode source, UnixFileMode? replaced, bool isProgram, UnixFileMode umask) =>
        replaced is not { } old ? Ordinary(source, umask)
        : isProgram ? old & Permissions & ~umask
        : old & Permissions & ~umask & ~Execute;

    /// <summary>
    /// Bez prawa wykonywania i bez tego, co zabiera umask. Nigdy szerzej niż w źródle: dysk zamontowany tylko dla
    /// właściciela i pliki „tylko do odczytu” z Windows zostają takie w kopii.
    /// </summary>
    static UnixFileMode Ordinary(UnixFileMode source, UnixFileMode umask) =>
        source & Permissions & ~Execute & ~umask | UnixFileMode.UserRead;

    /// <summary>W folderze prawo wykonywania to prawo wejścia, więc zostaje.</summary>
    internal static UnixFileMode ForFolder(UnixFileMode source, UnixFileMode umask) => source & Permissions & ~umask | OwnerAll;

    /// <summary>Kopia z dysku bez uprawnień na dysk, który je ma.</summary>
    static bool FromForeign(string source, string dest)
    {
        var mounts = FileSystems.Mounts();
        return FileSystems.LacksPermissions(FsEntry.RealPath(source), mounts) && !FileSystems.LacksPermissions(FsEntry.RealPath(dest), mounts);
    }

    /// <summary>Umask programu z <c>/proc/self/status</c> (sama funkcja <c>umask</c> umie ją tylko podmienić); bez niej 022.</summary>
    internal static UnixFileMode ReadUmask(string statusFile)
    {
        try
        {
            foreach (var line in File.ReadLines(statusFile))
                if (line.StartsWith("Umask:", StringComparison.Ordinal)) return (UnixFileMode)Convert.ToInt32(line[6..].Trim(), 8) & Permissions;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { }
        return UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
    }
}
