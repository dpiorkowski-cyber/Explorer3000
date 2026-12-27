using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Komunikaty systemu, które .NET podaje po angielsku, zamienione na zrozumiałe.</summary>
public static partial class SystemMessages
{
    [GeneratedRegex("Read-only file system(?: : '(?<path>[^\\n]*)')?")]
    private static partial Regex ReadOnlyDisk();

    /// <summary>Tekst z „Read-only file system : '/a/b'” po ludzku; reszta bez zmian.</summary>
    public static string Explain(string text) => ReadOnlyDisk().Replace(text, m => m.Groups["path"] is { Success: true, Value: { Length: > 0 } path }
        ? L.F("Ten dysk jest tylko do odczytu, nie da się na nim nic zapisać ani zmienić: {0}", path)
        : L.T("Ten dysk jest tylko do odczytu, nie da się na nim nic zapisać ani zmienić."));
}
