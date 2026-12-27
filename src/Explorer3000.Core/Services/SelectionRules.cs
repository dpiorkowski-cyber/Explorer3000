using System.IO.Enumeration;

namespace Explorer3000.Services;

/// <summary>
/// Wzorzec do zaznaczania plików: części po średniku, po znaku <c>|</c> wyjątki („*.jpg;*.png|*kopia*”). Część z gwiazdką albo
/// znakiem zapytania pasuje do całej nazwy, bez nich do fragmentu. Wielkość liter nie ma znaczenia.
/// </summary>
public sealed class NamePattern
{
    readonly string[] _include, _exclude;

    NamePattern(string[] include, string[] exclude) => (_include, _exclude) = (include, exclude);

    /// <summary>Null, gdy we wzorcu nic nie ma.</summary>
    public static NamePattern? Parse(string? text)
    {
        var halves = (text ?? "").Split('|', 2);
        var include = Parts(halves[0]);
        var exclude = halves.Length > 1 ? Parts(halves[1]) : Array.Empty<string>();
        return include.Length + exclude.Length == 0 ? null : new NamePattern(include, exclude);
    }

    static string[] Parts(string text) => text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.IndexOfAny(['*', '?']) >= 0 ? p : "*" + p + "*").Distinct().ToArray();

    public bool Matches(string name) => (_include.Length == 0 || Any(_include, name)) && !Any(_exclude, name);

    // Ukośnik wsteczny jest w MatchesSimpleExpression znakiem ucieczki, a w nazwie pliku na Linuksie zwykłym znakiem.
    static bool Any(string[] patterns, string name) =>
        patterns.Any(p => FileSystemName.MatchesSimpleExpression(p.Replace("\\", "\\\\"), name, ignoreCase: true));
}

/// <summary>Zaznaczanie według reguł, wspólne dla listy, miniatur i obu systemów.</summary>
public static class SelectionRules
{
    /// <summary>
    /// Typ do „zaznacz ten sam typ”: rozszerzenie małymi literami, foldery razem. Plik bez rozszerzenia (także „.bashrc”) ma pusty typ.
    /// </summary>
    public static string TypeOf(string name, bool directory)
    {
        if (directory) return "/";
        int dot = name.LastIndexOf('.');
        return dot <= 0 || dot == name.Length - 1 ? "" : name[dot..].ToLowerInvariant();
    }

    /// <summary>Wzorzec proponowany w oknie: „*.jpg” po zaznaczonym pliku, inaczej „*”.</summary>
    public static string Suggest(string? selectedName, bool directory) =>
        selectedName != null && TypeOf(selectedName, directory) is { Length: > 1 } type ? "*" + type : "*";
}
