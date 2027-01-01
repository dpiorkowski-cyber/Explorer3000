using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>
/// Komunikaty systemu, które .NET i programy pomocnicze podają po angielsku („Access to the path '/x' is denied.”), zamienione
/// na zrozumiałe. Okna i komunikaty programu przepuszczają przez to każdy tekst błędu; w dzienniku zostaje oryginał.
/// </summary>
public static class SystemMessages
{
    // Ścieżka stoi w apostrofach i sama może je mieć, dlatego sięga do ostatniego w wierszu.
    const string At = @"(?: ?: '(?<path>[^\n]*)')?";

    static readonly (Regex Text, Func<Match, string> Say)[] Known =
    [
        // Dłuższe i dokładniejsze najpierw: zawierają te krótsze.
        (Of(@"An error occurred trying to start process '(?<path>[^\n]*?)' with working directory '[^\n]*?'\. (?<why>[^\n]*)"), m => m.Groups["why"].Value switch
        {
            var w when w.StartsWith("No such file") => L.F("Nie udało się uruchomić „{0}”: tego programu nie ma w systemie.", m.Groups["path"].Value),
            var w when w.StartsWith("Permission denied") => L.F("Nie udało się uruchomić „{0}”: plik nie ma zaznaczonego prawa do wykonywania.", m.Groups["path"].Value),
            var w when w.StartsWith("Exec format error") => L.F("Nie udało się uruchomić „{0}”: to nie jest program dla tego komputera.", m.Groups["path"].Value),
            var w => L.F("Nie udało się uruchomić „{0}”: {1}", m.Groups["path"].Value, w),
        }),
        (Of(@"Permission denied \((?:publickey|password|keyboard-interactive|gssapi|hostbased)[^)\n]*\)\.?"), _ => L.T("Serwer nie przyjął klucza ani hasła.")),
        (Of(@"Response status code does not indicate success: (?<code>\d+)(?: \([^)\n]*\))?\.?"), m => L.F("Serwer odpowiedział błędem {0}.", m.Groups["code"].Value)),
        (Of(@"The request was canceled due to the configured HttpClient\.Timeout of [^\n]*? elapsing\.?|The operation has timed out\.?|(?:Connection|Operation) timed out(?: \([^)\n]*\))?\.?"), _ => L.T("Serwer nie odpowiedział na czas.")),
        (Of(@"The SSL connection could not be established, see inner exception\.?"), _ => L.T("Nie udało się nawiązać bezpiecznego połączenia: serwer ma zły certyfikat albo zegar komputera pokazuje złą datę.")),
        (Of(@"(?:Name or service not known|No such host is known|Temporary failure in name resolution|nodename nor servname provided, or not known)\.?(?: \((?<path>[^)\n]*)\))?\.?"), m => Where(L.T("Nie znaleziono serwera o tej nazwie"), m)),
        (Of(@"Connection refused(?: \((?<path>[^)\n]*)\))?\.?"), m => Where(L.T("Serwer odrzucił połączenie, usługa na nim nie działa albo ma inny port"), m)),
        (Of(@"(?:No route to host|Host is down)(?: \((?<path>[^)\n]*)\))?\.?"), m => Where(L.T("Serwer jest wyłączony albo w innej sieci"), m)),
        (Of(@"Network is (?:unreachable|down)(?: \((?<path>[^)\n]*)\))?\.?"), m => Where(L.T("Brak połączenia z siecią"), m)),
        (Of(@"Connection reset by peer\.?|Broken pipe\.?"), _ => L.T("Połączenie zostało przerwane.")),
        (Of($"(?:Stale file handle|Transport endpoint is not connected){At}"), m => Where(L.T("Dysk sieciowy stracił połączenie, podłącz go ponownie"), m)),

        (Of($"Read-only file system{At}"), m => Where(L.T("Ten dysk jest tylko do odczytu, nie da się na nim nic zapisać ani zmienić"), m)),
        (Of(@"Access to the path (?:'(?<path>[^\n]*?)' )?is denied\.?"), m => Where(L.T("Brak uprawnień, ten plik albo folder jest chroniony lub należy do innego użytkownika"), m)),
        (Of($"Permission denied{At}"), m => Where(L.T("Brak uprawnień, ten plik albo folder jest chroniony lub należy do innego użytkownika"), m)),
        (Of($"Operation not permitted{At}"), m => Where(L.T("System nie pozwala na tę zmianę"), m)),
        (Of(@"Could not find a part of the path(?: '(?<path>[^\n]*?)')?\.?(?=\s|$)"), m => Where(L.T("Nie ma takiego folderu"), m)),
        (Of(@"Could not find file(?: '(?<path>[^\n]*?)')?\.?(?=\s|$)"), m => Where(L.T("Nie ma takiego pliku"), m)),
        (Of($"No such file or directory{At}"), m => Where(L.T("Nie ma takiego pliku ani folderu"), m)),
        (Of($@"(?:No space left on device|There is not enough space on the disk\.?){At}"), m => Where(L.T("Na dysku zabrakło miejsca"), m)),
        (Of($"Disk quota exceeded{At}"), m => Where(L.T("Wykorzystane jest całe miejsce przydzielone temu kontu na dysku"), m)),
        (Of(@"The process cannot access the file '(?<path>[^\n]*?)' because it is being used by another process\.?"), m => Where(L.T("Plik jest otwarty w innym programie, zamknij go tam i spróbuj ponownie"), m)),
        (Of(@"(?:The file '(?<path>[^\n]*?)' already exists|Cannot create '(?<path>[^\n]*?)' because a file or directory with the same name already exists)\.?"), m => Where(L.T("Plik albo folder o tej nazwie już istnieje"), m)),
        (Of($"File exists{At}"), m => Where(L.T("Plik albo folder o tej nazwie już istnieje"), m)),
        (Of($"Directory not empty{At}"), m => Where(L.T("Folder nie jest pusty"), m)),
        (Of($"File name too long{At}"), m => Where(L.T("Nazwa albo ścieżka jest za długa"), m)),
        (Of(@"The (?:path '(?<path>[^\n]*?)'|specified file name or path) is too long, or a component of the specified path is too long\.?"), m => Where(L.T("Nazwa albo ścieżka jest za długa"), m)),
        (Of($"Input/output error{At}"), m => Where(L.T("Błąd odczytu albo zapisu, dysk może być uszkodzony albo odłączony"), m)),
        (Of($"(?:Device or resource busy|Text file busy){At}"), m => Where(L.T("Plik albo dysk jest teraz używany przez inny program"), m)),
        (Of($"Too many open files{At}"), m => Where(L.T("Otwartych jest za dużo plików naraz, zamknij część programów"), m)),
        (Of($"(?:Operation not supported|Function not implemented){At}"), m => Where(L.T("Ten dysk nie obsługuje takiej operacji"), m)),
        (Of(@"The name org\.freedesktop\.secrets was not provided by any \.service files\.?"), _ => L.T("W systemie nie działa pęk kluczy (KWallet albo GNOME Keyring).")),
        (Of(@"The identity of the server cannot be verified\.?"), _ => L.T("Nie da się potwierdzić, że to ten serwer.")),
        (Of(@"Cannot determine compressed stream type\.[^\n]*"), _ => L.T("To nie jest archiwum, które program umie otworzyć (zip, 7z, rar, tar, gz), albo plik jest uszkodzony.")),
        (Of(@"(?:End of Central Directory record could not be found|Central Directory corrupt|Found invalid data while decoding|A local file header is corrupt|Unexpected end of (?:data|stream|file))\.?"), _ => L.T("Archiwum jest uszkodzone albo niepełne. Pobierz je albo skopiuj jeszcze raz.")),
        (Of(@"(?:The operation was canceled|A task was canceled)\.?"), _ => L.T("Przerwano.")),
    ];

    static Regex Of(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture);

    static string Where(string text, Match m) => m.Groups["path"] is { Success: true, Value: { Length: > 0 } path } ? $"{text}: {path}" : text + ".";

    /// <summary>Znane komunikaty systemu po ludzku, razem ze ścieżką, o którą chodzi; reszta tekstu bez zmian.</summary>
    public static string Explain(string text)
    {
        foreach (var (known, say) in Known) text = known.Replace(text, m => say(m));
        return text;
    }

    public static string Explain(Exception ex) => Explain(ex.Message);
}
