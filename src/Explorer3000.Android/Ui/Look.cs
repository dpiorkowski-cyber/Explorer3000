using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Android.Ui;

/// <summary>Wygląd jak w wersji na Linuksa (Explorer3000.Linux/Ui/Look.cs): te same kolory typów i kształty ikon.</summary>
public static class Look
{
    public static readonly IBrush FolderBrush = new SolidColorBrush(Color.Parse("#E0A23A"));
    static readonly IBrush DriveBrush = new SolidColorBrush(Color.Parse("#8A949E"));
    static readonly IBrush FileBrush = new SolidColorBrush(Color.Parse("#9AA3AD"));
    static readonly IBrush ImageBrush = new SolidColorBrush(Color.Parse("#9B6BD3"));
    static readonly IBrush ArchiveBrush = new SolidColorBrush(Color.Parse("#D2C3EE"));
    static readonly IBrush CodeBrush = new SolidColorBrush(Color.Parse("#3F8FD8"));
    static readonly IBrush ExecBrush = new SolidColorBrush(Color.Parse("#D9534F"));
    static readonly IBrush MediaBrush = new SolidColorBrush(Color.Parse("#3BAA5C"));
    static readonly IBrush DocBrush = new SolidColorBrush(Color.Parse("#2F6FB5"));

    public static readonly Geometry FolderGeo = Geometry.Parse("M1,3 C1,2.4 1.4,2 2,2 L6,2 L7.5,3.5 L14,3.5 C14.6,3.5 15,3.9 15,4.5 L15,13 C15,13.6 14.6,14 14,14 L2,14 C1.4,14 1,13.6 1,13 Z");
    public static readonly Geometry FileGeo = Geometry.Parse("M3,1 L10,1 L13,4 L13,15 L3,15 Z");
    public static readonly Geometry DriveGeo = Geometry.Parse("M1,5 L15,5 L15,11 L1,11 Z");
    public static readonly Geometry BackGeo = Geometry.Parse("M10,2 L4,8 L10,14");
    public static readonly Geometry PlusGeo = Geometry.Parse("M8,2 L8,14 M2,8 L14,8");
    public static readonly Geometry CheckGeo = Geometry.Parse("M2,8.5 L6,12.5 L14,3.5");
    public static readonly Geometry CloseGeo = Geometry.Parse("M3,3 L13,13 M13,3 L3,13");
    /// <summary>Serwer: chmura jak w pasku bocznym wersji na Linuksa (CloudGeo).</summary>
    public static readonly Geometry ServerGeo = Geometry.Parse("M4.5,13 C2.5,13 1,11.6 1,9.8 C1,8.2 2.2,6.9 3.8,6.7 C4.3,4.6 6,3 8.2,3 C10.4,3 12.2,4.6 12.6,6.7 C14,6.9 15,8.1 15,9.6 C15,11.5 13.6,13 11.7,13 Z");

    public static readonly IBrush LineBrush = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80));
    static readonly IBrush ServerBrush = new SolidColorBrush(Color.Parse("#3F8FD8"));
    static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#007063"));

    static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico", ".tif", ".tiff", ".heic", ".raw", ".dng" };
    static readonly HashSet<string> Code = new(StringComparer.OrdinalIgnoreCase) { ".cs", ".py", ".js", ".ts", ".json", ".xml", ".yml", ".yaml", ".sh", ".ps1", ".c", ".h", ".cpp", ".rs", ".go", ".java", ".kt", ".html", ".css", ".md", ".txt", ".log", ".conf", ".ini", ".toml", ".sql" };
    static readonly HashSet<string> Exec = new(StringComparer.OrdinalIgnoreCase) { ".apk", ".exe", ".dll", ".msi", ".bat", ".cmd", ".bin", ".so", ".jar" };
    static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".ogg", ".opus", ".wav", ".m4a", ".mp4", ".mkv", ".avi", ".mov", ".webm", ".3gp" };
    static readonly HashSet<string> Docs = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".doc", ".docx", ".odt", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".rtf", ".epub" };

    public static IBrush BrushFor(FileItem item)
    {
        if (item.IsDrive) return DriveBrush;
        if (item.IsDirectory) return FolderBrush;
        var ext = Path.GetExtension(item.Name);
        if (Images.Contains(ext)) return ImageBrush;
        if (FileKinds.Archives.Contains(ext)) return ArchiveBrush;
        if (Exec.Contains(ext)) return ExecBrush;
        if (Media.Contains(ext)) return MediaBrush;
        if (Docs.Contains(ext)) return DocBrush;
        if (Code.Contains(ext)) return CodeBrush;
        return FileBrush;
    }

    public static Geometry GeometryFor(FileItem item) => item.IsDrive ? DriveGeo : item.IsDirectory ? FolderGeo : FileGeo;

    /// <summary>Ikona elementu; <paramref name="special"/> - kształt zamiast domyślnego (serwer, „Dodaj serwer”).</summary>
    public static Control Icon(FileItem item, Geometry? special, double size)
    {
        bool plus = ReferenceEquals(special, PlusGeo);
        return new Avalonia.Controls.Shapes.Path
        {
            Data = special ?? GeometryFor(item),
            Fill = plus ? null : ReferenceEquals(special, ServerGeo) ? ServerBrush : BrushFor(item),
            Stroke = plus ? AccentBrush : null,
            StrokeThickness = 2.5,
            Width = plus ? size * 0.7 : size,
            Height = plus ? size * 0.7 : size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
    }
}
