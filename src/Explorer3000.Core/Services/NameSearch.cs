using System.IO;
using System.IO.Enumeration;

namespace Explorer3000.Services;

/// <summary>
/// Szukanie po nazwie w folderze i podfolderach (bez Everything). Dowiązania i junctiony są na liście, ale w nie nie
/// wchodzimy: Windows szedł przez nie w kółko (node_modules z pnpm, dowiązanie do folderu nadrzędnego) i szukanie nie
/// miało końca. Nieczytelny podfolder (brak praw, odłączony dysk sieciowy) jest pomijany, reszta idzie dalej.
/// </summary>
public static class NameSearch
{
    /// <param name="text">Fragment nazwy albo wzorzec z <c>*</c> i <c>?</c>.</param>
    /// <param name="skip">Elementy z tymi atrybutami są pomijane razem z zawartością.</param>
    public static IEnumerable<FileSystemInfo> Find(string root, string text, FileAttributes skip, CancellationToken ct)
    {
        var pattern = text.Contains('*') || text.Contains('?') ? text : $"*{text}*";
        // Poza Windows „\”, „"”, „<” i „>” to zwykłe znaki w nazwach, a we wzorcu Windows mają swoje znaczenie.
        bool plain = !OperatingSystem.IsWindows() && text.AsSpan().IndexOfAny("\\\"<>") >= 0;
        using var walker = new Walker(root, plain ? pattern.Replace(@"\", @"\\") : FileSystemName.TranslateWin32Expression(pattern), plain, skip);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!walker.MoveNext()) yield break;
            // Bez trafień też trzeba móc przerwać: element spoza wzorca wychodzi jako null.
            if (walker.Current is { } item) yield return item;
        }
    }

    sealed class Walker : FileSystemEnumerator<FileSystemInfo?>
    {
        readonly string _expression;
        readonly bool _plain, _opened;

        public Walker(string root, string expression, bool plain, FileAttributes skip)
            : base(root, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = skip })
        {
            _expression = expression;
            _plain = plain;
            _opened = true;
        }

        // Błąd samego folderu startowego (konstruktor) ma być zgłoszony, błąd podfolderu - nie zatrzymuje szukania.
        protected override bool ContinueOnError(int error) => _opened;

        protected override FileSystemInfo? TransformEntry(ref FileSystemEntry entry) =>
            (_plain ? FileSystemName.MatchesSimpleExpression(_expression, entry.FileName, ignoreCase: true)
                : FileSystemName.MatchesWin32Expression(_expression, entry.FileName, ignoreCase: true)) ? entry.ToFileSystemInfo() : null;

        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry)
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                // OneDrive też ma ReparsePoint, ale bez celu - to zwykły folder.
                try { if (entry.ToFileSystemInfo().LinkTarget != null) return false; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            }
            return !entry.FileName.Equals(TreeCopy.DeletedStaging, StringComparison.OrdinalIgnoreCase);
        }
    }
}
