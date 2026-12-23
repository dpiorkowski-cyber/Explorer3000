namespace Explorer3000.Services;

public enum ExecKind
{
    /// <summary>Zwykły plik - otwiera go domyślny program.</summary>
    None,
    /// <summary>Program ELF (Linux).</summary>
    Program,
    /// <summary>AppImage (ELF z sygnaturą „AI” albo rozszerzenie .AppImage).</summary>
    AppImage,
    /// <summary>Skrypt z <c>#!</c>.</summary>
    Script,
}

/// <summary>
/// Rozpoznanie plików wykonywalnych na Linuksie po zawartości (nagłówek ELF, sygnatura AppImage, <c>#!</c>), a nie po
/// rozszerzeniu: menedżer plików uruchamia je sam, bo <c>xdg-open</c> w KDE / GNOME ich nie uruchamia (ze względów
/// bezpieczeństwa otwiera je jak dokument albo nie robi nic).
/// </summary>
public static class Executables
{
    /// <summary>Rodzaj pliku po pierwszych bajtach. AppImage rozpoznawany także bez prawa wykonywania.</summary>
    public static ExecKind Detect(string path)
    {
        try
        {
            if (PathUtil.IsSpecialFile(path)) return ExecKind.None;
            Span<byte> head = stackalloc byte[16];
            int n;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1))
                n = fs.Read(head);
            return Detect(head[..n], Path.GetFileName(path));
        }
        catch
        {
            return ExecKind.None;
        }
    }

    public static ExecKind Detect(ReadOnlySpan<byte> head, string fileName)
    {
        bool elf = head.Length >= 4 && head[0] == 0x7F && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F';
        if (elf)
        {
            // AppImage typ 1 i 2: „AI” + numer typu pod przesunięciem 8 nagłówka ELF.
            bool aiMagic = head.Length >= 11 && head[8] == (byte)'A' && head[9] == (byte)'I' && head[10] is 1 or 2;
            return aiMagic || fileName.EndsWith(".appimage", StringComparison.OrdinalIgnoreCase) ? ExecKind.AppImage : ExecKind.Program;
        }
        if (head.Length >= 2 && head[0] == (byte)'#' && head[1] == (byte)'!') return ExecKind.Script;
        return ExecKind.None;
    }

    /// <summary>Bieżący użytkownik może uruchomić plik (bit x właściciela, grupy albo innych - jak <c>access(X_OK)</c> w przybliżeniu).</summary>
    public static bool IsExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return false;
        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Dodaje prawo wykonywania tam, gdzie jest prawo odczytu (jak <c>chmod +x</c> z umask 022).</summary>
    public static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        var mode = File.GetUnixFileMode(path);
        mode |= UnixFileMode.UserExecute;
        if (mode.HasFlag(UnixFileMode.GroupRead)) mode |= UnixFileMode.GroupExecute;
        if (mode.HasFlag(UnixFileMode.OtherRead)) mode |= UnixFileMode.OtherExecute;
        File.SetUnixFileMode(path, mode);
    }

    /// <summary>
    /// Wyjaśnienie typowego błędu startu AppImage na podstawie tego, co program wypisał (pierwsze sekundy).
    /// Null = brak znanej przyczyny.
    /// </summary>
    public static string? AppImageHint(string output)
    {
        if (output.Contains("libfuse.so.2", StringComparison.Ordinal) || output.Contains("dlopen(): error loading libfuse", StringComparison.Ordinal)
            || output.Contains("AppImages require FUSE", StringComparison.Ordinal))
            return "fuse2";
        return null;
    }
}
