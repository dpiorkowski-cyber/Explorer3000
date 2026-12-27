using System.Runtime.InteropServices;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Etykiety i komentarz jednego pliku albo folderu.</summary>
public sealed record LabelInfo(IReadOnlyList<string> Tags, string Comment)
{
    public static readonly LabelInfo None = new(Array.Empty<string>(), "");
    public bool IsEmpty => Tags.Count == 0 && Comment.Length == 0;

    // Po treści, nie po liście: ponowny odczyt tych samych etykiet nie przerysowuje wiersza ani podglądu.
    public bool Equals(LabelInfo? other) => other != null && Comment == other.Comment && Tags.SequenceEqual(other.Tags, StringComparer.Ordinal);
    public override int GetHashCode() => HashCode.Combine(Comment, Tags.Count);
}

/// <summary>
/// Etykiety i komentarze w atrybutach pliku, tak jak w Dolphinie: <c>user.xdg.tags</c> (po przecinku)
/// i <c>user.xdg.comment</c>. Tylko Linux: przechodzą przy kopiowaniu i przenoszeniu razem z plikiem.
/// </summary>
public static class FileLabels
{
    public const string TagsName = "user.xdg.tags", CommentName = "user.xdg.comment";

    public static bool Supported => OperatingSystem.IsLinux();

    /// <summary>Etykiety i komentarz; <see cref="LabelInfo.None"/> także wtedy, gdy nie da się ich odczytać.</summary>
    public static LabelInfo Read(string path)
    {
        if (!Supported) return LabelInfo.None;
        string tags = "", comment = "";
        foreach (var a in UnixAttributes.Read(path))
        {
            if (a.Name == TagsName) tags = Encoding.UTF8.GetString(a.Value);
            else if (a.Name == CommentName) comment = Encoding.UTF8.GetString(a.Value).TrimEnd('\0');
        }
        var split = Split(tags);
        return split.Count == 0 && comment.Length == 0 ? LabelInfo.None : new LabelInfo(split, comment);
    }

    /// <summary>Lista z tekstu „praca, ważne”: bez pustych i powtórzeń, w kolejności wpisania.</summary>
    public static IReadOnlyList<string> Split(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().Trim('\0').Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Etykiety jednego z kilku edytowanych naraz elementów: pole pokazywało wspólne (<paramref name="common"/>),
    /// użytkownik zostawił <paramref name="entered"/>. Usunięte ze wspólnych znikają, nowe dochodzą, własne zostają.
    /// </summary>
    public static IReadOnlyList<string> Merge(IReadOnlyList<string> own, IReadOnlyList<string> common, IReadOnlyList<string> entered)
    {
        var removed = common.Except(entered, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        return own.Where(t => !removed.Contains(t)).Concat(entered).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Etykiety, które ma każdy z elementów.</summary>
    public static IReadOnlyList<string> Common(IReadOnlyList<IReadOnlyList<string>> all) =>
        all.Count == 0 ? Array.Empty<string>() : all[0].Where(t => all.All(other => other.Contains(t, StringComparer.Ordinal))).ToArray();

    /// <summary>
    /// Zapisuje etykiety i komentarz (null: bez zmiany, puste: atrybut znika, jak w Dolphinie).
    /// Null, gdy się udało, inaczej powód do pokazania.
    /// </summary>
    public static string? Write(string path, IReadOnlyList<string>? tags, string? comment)
    {
        if (!Supported) return L.T("Etykiety i komentarze działają tylko na Linuksie.");
        if (tags != null && Set(path, TagsName, string.Join(",", Split(string.Join(",", tags)))) is { } tagError) return tagError;
        if (comment != null && Set(path, CommentName, comment.Trim()) is { } commentError) return commentError;
        return null;
    }

    static string? Set(string path, string name, string value)
    {
        bool ok = value.Length == 0
            ? UnixAttributes.Remove(path, name)
            : UnixAttributes.WriteUser(path, [new UnixAttribute(name, Encoding.UTF8.GetBytes(value))]);
        return ok ? null : Reason(Marshal.GetLastPInvokeError());
    }

    static string Reason(int error) => error switch
    {
        95 => L.T("Ten dysk nie przechowuje etykiet (np. pendrive z FAT albo NTFS)."),
        1 or 13 => L.T("Brak uprawnień do zmiany tego pliku."),
        30 => L.T("Dysk jest tylko do odczytu."),
        7 or 28 or 122 => L.T("Za dużo danych: system plików nie mieści takiej listy etykiet albo komentarza."),
        _ => L.T($"Nie udało się zapisać (błąd {error})."),
    };
}
