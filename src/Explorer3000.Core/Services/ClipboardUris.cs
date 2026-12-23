using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>
/// Adresy ze schowka menedżera plików (<c>text/uri-list</c>, <c>x-special/gnome-copied-files</c>): wkleić da się
/// tylko <c>file://</c> z tego komputera. Reszta (sftp://, smb://, trash://…) jest liczona, żeby to powiedzieć.
/// </summary>
public static class ClipboardUris
{
    /// <summary>URI <c>file://</c> (także <c>file://localhost/</c>) -> ścieżka; null dla innych adresów.</summary>
    public static string? ToPath(string uri)
    {
        uri = uri.Trim();
        if (!uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = uri[7..];
        if (rest.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase)) rest = rest[9..];
        if (!rest.StartsWith('/')) return null; // file://inny-komputer/... - nie lokalny plik
        var path = Uri.UnescapeDataString(rest);
        return path.Length > 1 ? path.TrimEnd('/') : path;
    }

    /// <summary>Wiersze z adresami: ścieżki do wklejenia i adresy, których wkleić się nie da.</summary>
    public static (List<string> Paths, List<string> Skipped) Split(IEnumerable<string> uris)
    {
        var paths = new List<string>();
        var skipped = new List<string>();
        foreach (var uri in uris)
            if (ToPath(uri) is { } path) paths.Add(path);
            else skipped.Add(uri.Trim());
        return (paths, skipped);
    }

    /// <summary>
    /// Lista wszystkich adresów (KDE) przy <paramref name="local"/> ścieżkach przyjętych przez system: te, których brakuje.
    /// Liczone różnicą, bo np. trash:/ bywa jednocześnie zwykłym plikiem na dysku.
    /// </summary>
    public static List<string> Missing(IReadOnlyList<string> all, int local) =>
        all.Where(u => ToPath(u) == null).Take(Math.Max(0, all.Count - local)).ToList();

    /// <summary>Adresy z innego komputera w zwykłym tekście ze schowka (ścieżki i file:// pomijane).</summary>
    public static List<string> Foreign(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => Address.IsMatch(l) && ToPath(l) == null).ToList();

    static readonly Regex Address = new("^[a-zA-Z][a-zA-Z0-9+.-]+://", RegexOptions.CultureInvariant);

    /// <summary>Ile pominięto i dlaczego. Pusty napis, gdy nic.</summary>
    public static string Describe(IReadOnlyList<string> skipped)
    {
        if (skipped.Count == 0) return "";
        // Same początki adresów (sftp://) - bez nazw użytkowników i serwerów.
        var schemes = skipped.Select(s => s.IndexOf("://", StringComparison.Ordinal) is > 0 and var i ? s[..(i + 3)] : null)
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
        var kinds = schemes.Count > 0 ? " (" + PathUtil.Printable(string.Join(", ", schemes)) + ")" : "";
        return L.T($"Pozycje ze schowka, których nie da się wkleić: {skipped.Count}{kinds}. To nie są pliki na tym komputerze (np. serwer otwarty w innym programie). Otwórz ten serwer w Explorer3000 albo podłącz go jako dysk i skopiuj pliki stamtąd.");
    }
}
