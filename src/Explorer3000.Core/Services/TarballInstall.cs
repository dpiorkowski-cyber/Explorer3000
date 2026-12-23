using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Explorer3000.Services;

/// <summary>Aktualizacja wersji z archiwum tar.gz w folderze użytkownika (folder roota: <see cref="UpdateCommands.SystemTarballScript"/>).</summary>
public static class TarballInstall
{
    const string Package = "explorer3000";

    /// <summary>Folder z archiwum tar.gz: program, licencja i plik .desktop (tak jak pakuje build-linux.sh).</summary>
    public static bool IsLayout(string dir) =>
        File.Exists(Path.Combine(dir, Package)) && File.Exists(Path.Combine(dir, "LICENSE")) && File.Exists(Path.Combine(dir, Package + ".desktop"));

    public static string ForeignFiles(string appDir, string names) =>
        L.T($"W folderze programu ({appDir}) są też inne pliki ({names}), a aktualizacja podmienia cały folder. Przenieś program do osobnego folderu albo pobierz nową wersję ze strony wydania.");

    [DllImport("libc.so.6", SetLastError = true)]
    static extern int renameat2(int oldDirFd, string oldPath, int newDirFd, string newPath, uint flags);

    /// <summary>Zamienia dwa foldery miejscami w jednym kroku; false = system albo system plików tego nie umie.</summary>
    static bool TryExchange(string a, string b)
    {
        const int AtFdCwd = -100;
        const uint RenameExchange = 2;
        if (!OperatingSystem.IsLinux()) return false;
        try { return renameat2(AtFdCwd, a, AtFdCwd, b, RenameExchange) == 0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; } // np. musl
    }

    /// <summary>Podmieniane w testach (droga zapasowa).</summary>
    internal static Func<string, string, bool> Exchange = TryExchange;

    static bool CarryOver(string old, string appDir)
    {
        bool all = true;
        foreach (var entry in Directory.EnumerateFileSystemEntries(old).ToList())
        {
            var target = Path.Combine(appDir, Path.GetFileName(entry));
            if (PathUtil.Exists(target)) continue;
            try { PathUtil.Move(entry, target); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { all = false; }
        }
        return all;
    }

    /// <summary>
    /// Stary folder po podmianie: własne pliki użytkownika przechodzą do nowego, reszta jest usuwana; gdy któregoś nie
    /// da się przenieść, folder zostaje obok.
    /// </summary>
    static void Retire(string old, string appDir)
    {
        if (CarryOver(old, appDir))
        {
            try { TreeDelete.Delete(old); } catch { }
        }
        else Directory.Move(old, Path.Combine(Path.GetDirectoryName(appDir)!, $"{Path.GetFileName(appDir)}-old-{DateTime.Now:yyyyMMdd-HHmmss}"));
    }

    /// <summary>
    /// Podmienia folder programu na zawartość nowego archiwum: rozpakowanie obok (ten sam dysk), sprawdzenie,
    /// zamiana nazw folderów, usunięcie starego. Działający program można przenieść i usunąć - Linux trzyma
    /// otwarty plik do końca procesu. Przy błędzie zamiany stary folder wraca na miejsce.
    /// Na Linuksie foldery zamieniają się w jednym kroku (renameat2), więc przerwanie w dowolnej chwili zostawia
    /// program na swoim miejscu; bez tego dwie zmiany nazw.
    /// </summary>
    public static string? Apply(string archive, string? appDir)
    {
        if (string.IsNullOrEmpty(appDir) || Path.GetDirectoryName(appDir) is not { } parent) return L.T("Nie znaleziono folderu programu.");
        var name = Path.GetFileName(appDir);
        var staging = Path.Combine(parent, $".{name}-update");
        var old = Path.Combine(parent, $".{name}-old");
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            if (Directory.Exists(old)) Retire(old, appDir); // pozostałość przerwanej aktualizacji
            Directory.CreateDirectory(staging);
            using (var file = File.OpenRead(archive))
            using (var gz = new GZipStream(file, CompressionMode.Decompress))
                TarFile.ExtractToDirectory(gz, staging, overwriteFiles: false); // wpisy spoza folderu rzucają wyjątek

            var fresh = Path.Combine(staging, Package);
            var freshExe = Path.Combine(fresh, Package);
            if (!File.Exists(freshExe) || !IsLayout(fresh)) return L.T("Archiwum nie zawiera programu w oczekiwanym układzie.");
            // Folder, który nie jest nasz z nazwy (np. ~/bin albo katalog domowy), z cudzymi plikami: podmiana by je skasowała.
            if (!name.StartsWith(Package, StringComparison.OrdinalIgnoreCase))
            {
                var foreign = Directory.EnumerateFileSystemEntries(appDir).Select(Path.GetFileName)
                    .Where(n => n != ".directory" && !PathUtil.Exists(Path.Combine(fresh, n!))).Take(5).ToList();
                if (foreign.Count > 0) return ForeignFiles(appDir, string.Join(", ", foreign));
            }
            // Prawa wykonywania z archiwum; na wszelki wypadek ustawiamy je jawnie.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(freshExe, File.GetUnixFileMode(freshExe) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);

            // Nowa wersja najpierw pod „old”: po zamianie w tym samym miejscu jest stara, więc przerwanie nie zostawia
            // jej w folderze roboczym, który następna aktualizacja czyści.
            Directory.Move(fresh, old);
            if (!Exchange(old, appDir))
            {
                Directory.Move(old, fresh);
                Directory.Move(appDir, old);
                try
                {
                    Directory.Move(fresh, appDir);
                }
                catch
                {
                    Directory.Move(old, appDir);
                    throw;
                }
            }
            Retire(old, appDir);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
            catch { }
        }
    }
}
