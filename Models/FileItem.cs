using System.Windows.Media;
using Explorer3000.Services;

namespace Explorer3000.Models;

public sealed class FileItem
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public DateTime Modified { get; init; }
    public long? Size { get; init; }

    /// <summary>Pozycja w widoku "Ten komputer".</summary>
    public bool IsDrive { get; init; }
    public double DriveUsage { get; init; }
    public string DriveSpaceText { get; init; } = "";

    public ImageSource? Icon { get; set; }
    public string TypeName { get; set; } = "";

    public string ModifiedText => Modified == default ? "" : Modified.ToString("dd.MM.yyyy HH:mm");
    public string SizeText => IsDrive ? DriveSpaceText : Size is long s ? Fmt.Size(s) : "";

    /// <summary>
    /// Foldery zawsze nad plikami. Potem wybrana kolumna, a przy remisie nazwa
    /// (sortowanie "naturalne" jak w Explorerze: plik2 przed plik10).
    /// </summary>
    public static int Compare(FileItem a, FileItem b, string key, bool descending)
    {
        if (a.IsDirectory != b.IsDirectory)
            return a.IsDirectory ? -1 : 1;

        int r = key switch
        {
            "Modified" => a.Modified.CompareTo(b.Modified),
            "Size" => (a.Size ?? -1).CompareTo(b.Size ?? -1),
            "Type" => string.Compare(a.TypeName, b.TypeName, StringComparison.CurrentCultureIgnoreCase),
            _ => NativeMethods.StrCmpLogicalW(a.Name, b.Name),
        };
        if (descending) r = -r;
        if (r == 0 && key != "Name")
            r = NativeMethods.StrCmpLogicalW(a.Name, b.Name);
        return r;
    }
}
