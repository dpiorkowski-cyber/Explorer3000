using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>
/// Pliki robocze, które bywają duże, i sprzątanie tego, co zostało po awarii programu albo braku prądu.
/// </summary>
public static partial class TempFiles
{
    const UnixFileMode OnlyOwner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    static readonly TimeSpan CacheAge = TimeSpan.FromDays(2);

    /// <summary>Folder na notatki o folderach roboczych założonych poza pamięcią podręczną.</summary>
    internal static string Notes { get => _notes ?? Path.Combine(ConfigService.Dir, "tymczasowe"); set => _notes = value; } // i18n: bez tłumaczenia (nazwa folderu)
    static string? _notes;

    /// <summary>Linux: pamięć podręczna użytkownika.</summary>
    internal static string CacheHome => Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } cache && Path.IsPathFullyQualified(cache)
        ? cache
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");

    /// <summary>
    /// Folder w pamięci podręcznej użytkownika (powstaje od razu, dostępny tylko dla niego). Na Linuksie nie w /tmp: ten
    /// jest wspólny dla wszystkich i często leży w pamięci RAM, w której duży plik się nie zmieści.
    /// </summary>
    public static string Cache(string name)
    {
        var temp = Path.Combine(Path.GetTempPath(), "Explorer3000", name);
        if (!OperatingSystem.IsLinux()) return temp;
        var dir = Path.Combine(CacheHome, "Explorer3000", name);
        try
        {
            Directory.CreateDirectory(dir, OnlyOwner);
            return dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return temp; }
    }

    /// <summary>
    /// Nowy, ukryty folder roboczy w <paramref name="folder"/>: gotowe pliki tylko zmieniają potem miejsce. Notatka o nim
    /// powstaje przed nim, więc po awarii posprząta go <see cref="CleanUp"/>.
    /// </summary>
    public static string Beside(string folder, string kind)
    {
        var path = Path.GetFullPath(Path.Combine(folder, $".e3k-{kind}-{Guid.NewGuid().ToString("N")[..8]}"));
        try
        {
            Directory.CreateDirectory(Notes);
            File.WriteAllText(NoteOf(path), $"{Environment.ProcessId}\n{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // bez notatki też da się pracować
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path).Attributes |= FileAttributes.Hidden;
        else Directory.CreateDirectory(path, OnlyOwner);
        return path;
    }

    static string NoteOf(string path) => Path.Combine(Notes, Path.GetFileName(path).TrimStart('.') + ".txt");

    /// <summary>Usuwa folder roboczy razem z notatką. Na odłączonym dysku czeka do następnego sprzątania.</summary>
    public static void Delete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) TreeDelete.DeleteForced(dir);
            if (!Directory.Exists(dir) && Directory.Exists(Path.GetDirectoryName(dir))) File.Delete(NoteOf(dir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Przy starcie programu: foldery robocze po przerwanej pracy i stare pliki z pamięci podręcznej.</summary>
    public static void CleanUp()
    {
        try
        {
            if (Directory.Exists(Notes))
                foreach (var note in Directory.GetFiles(Notes, "*.txt")) CleanNoted(note);
            RemoteCopies.CleanUp(RemoteCopies.Root, DateTime.UtcNow - CacheAge);
            foreach (var name in new[] { "archiwa", "przesylanie", "pakowanie" }) // i18n: bez tłumaczenia (nazwy folderów)
                if (new DirectoryInfo(Cache(name)) is { Exists: true } cache)
                    foreach (var old in cache.EnumerateFileSystemInfos().Where(e => e.LastWriteTimeUtc < DateTime.UtcNow - CacheAge).ToList())
                        try { TreeDelete.DeleteForced(old.FullName); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void CleanNoted(string note)
    {
        try
        {
            if (File.ReadAllText(note).Split('\n') is not [var id, var path] || !int.TryParse(id, out int pid)) return;
            // Usuwamy tylko to, co sami zakładamy: nazwa musi się zgadzać z notatką i z naszym wzorem.
            if (!OurName().IsMatch(Path.GetFileName(path)) || !PathUtil.SamePath(NoteOf(path), note)) return;
            if (IsWorking(pid, File.GetLastWriteTimeUtc(note)) || FsEntry.LinkTarget(path) != null) return;
            Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"^\.e3k-(archiwum|wersja)-[0-9a-f]{8}\z")]
    private static partial Regex OurName();

    /// <summary>Program, który założył folder, wciąż działa. Ten sam numer mógł po restarcie dostać inny proces.</summary>
    static bool IsWorking(int pid, DateTime noted)
    {
        try
        {
            using var other = Process.GetProcessById(pid);
            using var own = Process.GetCurrentProcess();
            return other.ProcessName == own.ProcessName && other.StartTime.ToUniversalTime() <= noted.AddSeconds(5);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}
