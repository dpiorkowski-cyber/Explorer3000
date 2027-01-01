using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Kopie plików z serwera, otwarte na tym komputerze. Obok kopii leży notatka, jaka była po pobraniu albo wysłaniu, więc
/// także po ponownym uruchomieniu programu wiadomo, czy są w niej zmiany, których nie ma na serwerze. Takiej kopii program
/// nie nadpisuje i nie usuwa.
/// </summary>
public static class RemoteCopies
{
    /// <summary>Na Linuksie nie w /tmp, który często leży w pamięci RAM (<see cref="TempFiles.Cache"/>).</summary>
    public static string Root => TempFiles.Cache("zdalne"); // i18n: bez tłumaczenia (nazwa folderu)

    /// <summary>
    /// Miejsce na kopię: osobny podfolder na każdy folder z serwera, żeby ta sama nazwa z dwóch serwerów się nie zderzyła.
    /// Zajęte kopią innego pliku (<paramref name="taken"/>) albo kopią z niewysłanymi zmianami: następny podfolder.
    /// </summary>
    public static string PlaceFor(string uri, Func<string, bool> taken)
    {
        var name = RemotePath.LocalName(uri);
        var folder = Path.Combine(Root, Hash(RemotePath.Parent(uri) ?? uri));
        for (int i = 1; ; i++)
        {
            var place = Path.Combine(i == 1 ? folder : $"{folder}-{i}", name);
            if (!taken(place) && !HasOwnChanges(place)) return place;
        }
    }

    /// <summary>Kopia tego pliku z niewysłanymi zmianami, została po poprzednim uruchomieniu programu; null = nie ma.</summary>
    public static string? Unsent(string uri, Func<string, bool> taken)
    {
        var place = Path.Combine(Root, Hash(RemotePath.Parent(uri) ?? uri), RemotePath.LocalName(uri));
        return !taken(place) && File.Exists(NoteOf(place)) && HasOwnChanges(place) ? place : null;
    }

    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12].ToLowerInvariant();

    const string NoteStart = ".e3k-kopia-";

    static string NoteOf(string copy) => Path.Combine(Path.GetDirectoryName(copy)!, NoteStart + Hash(Path.GetFileName(copy)));

    static string StateOf(FileInfo copy) => string.Create(CultureInfo.InvariantCulture, $"{copy.LastWriteTimeUtc.Ticks} {copy.Length}");

    /// <summary>Po pobraniu i po wysłaniu: kopia o tym czasie zapisu i rozmiarze jest taka jak plik na serwerze.</summary>
    public static void NoteSynced(string copy, DateTime writtenUtc, long length)
    {
        try { File.WriteAllText(NoteOf(copy), string.Create(CultureInfo.InvariantCulture, $"{writtenUtc.Ticks} {length}")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // bez notatki kopia zostaje, nic nie ginie
    }

    /// <summary>Bez notatki nie wiadomo, więc też tak.</summary>
    internal static bool HasOwnChanges(string copy)
    {
        try
        {
            var file = new FileInfo(copy);
            return file.Exists && (!File.Exists(NoteOf(copy)) || File.ReadAllText(NoteOf(copy)) != StateOf(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Stare kopie bez własnych zmian. Pozostałe czekają na użytkownika.</summary>
    internal static void CleanUp(string root, DateTime olderThanUtc)
    {
        if (!Directory.Exists(root)) return;
        foreach (var folder in new DirectoryInfo(root).EnumerateDirectories().Where(d => d.LinkTarget == null).ToList())
            try
            {
                foreach (var copy in folder.EnumerateFiles().Where(f => !f.Name.StartsWith(NoteStart, StringComparison.Ordinal) && f.LastWriteTimeUtc < olderThanUtc).ToList())
                {
                    // „.e3k-part” to połowa pliku po przerwanym pobieraniu.
                    if (!copy.Name.EndsWith(".e3k-part", StringComparison.Ordinal) && HasOwnChanges(copy.FullName)) continue;
                    copy.Delete();
                    File.Delete(NoteOf(copy.FullName));
                }
                if (!folder.EnumerateFileSystemInfos().Any()) folder.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
