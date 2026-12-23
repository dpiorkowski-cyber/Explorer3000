using System.IO;
using System.Text;

namespace Explorer3000.Services;

public enum PreviewKind { None, Folder, Image, Text, Other }

/// <summary>Treść okienka podglądu: rodzaj pliku i początek tekstu (bez blokowania pliku i bez czytania całości).</summary>
public static class Preview
{
    /// <summary>Obrazy, które UI potrafi zdekodować samo (WPF / Skia).</summary>
    public static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".ico", ".webp", ".tif", ".tiff",
    };

    /// <summary>Rozszerzenia na pewno tekstowe. Inne pliki są sprawdzane po zawartości (brak bajtów zerowych).</summary>
    public static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".jsonl", ".xml", ".yml", ".yaml", ".toml", ".ini", ".cfg", ".conf",
        ".cs", ".csproj", ".sln", ".props", ".targets", ".xaml", ".py", ".js", ".mjs", ".ts", ".tsx", ".jsx", ".css", ".scss",
        ".html", ".htm", ".sh", ".bash", ".zsh", ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".c", ".h", ".cpp", ".hpp",
        ".rs", ".go", ".java", ".kt", ".kts", ".rb", ".php", ".sql", ".kql", ".lua", ".r", ".swift", ".gradle", ".dockerfile",
        ".gitignore", ".gitattributes", ".editorconfig", ".env", ".reg", ".srt", ".vtt", ".nfo", ".service", ".desktop",
    };

    /// <summary>Rozszerzenia na pewno binarne - bez zaglądania do środka.</summary>
    static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".msi", ".iso", ".img", ".zip", ".7z", ".rar", ".gz", ".xz", ".bz2", ".zst", ".tar",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".mp3", ".mp4", ".mkv",
        ".avi", ".mov", ".wav", ".flac", ".ogg", ".webm", ".m4a", ".psd", ".heic", ".raw", ".cr2", ".nef", ".so", ".bin",
        ".class", ".jar", ".pyc", ".db", ".sqlite", ".vhdx", ".vmdk", ".qcow2", ".deb", ".rpm", ".appimage", ".apk",
    };

    public const int MaxTextBytes = 256 * 1024;

    public static PreviewKind KindOf(string path, bool isDirectory)
    {
        if (isDirectory) return PreviewKind.Folder;
        if (PathUtil.IsSpecialFile(path)) return PreviewKind.Other;
        var ext = Path.GetExtension(path);
        if (ImageExtensions.Contains(ext)) return PreviewKind.Image;
        if (TextExtensions.Contains(ext) || Path.GetFileName(path) is "Dockerfile" or "Makefile" or "LICENSE" or "README") return PreviewKind.Text;
        if (BinaryExtensions.Contains(ext)) return PreviewKind.Other;
        return LooksLikeText(path) ? PreviewKind.Text : PreviewKind.Other;
    }

    /// <summary>Pierwsze 8 KB bez bajtów zerowych (poza UTF-16 z BOM) - traktujemy jako tekst.</summary>
    public static bool LooksLikeText(string path)
    {
        try
        {
            if (PathUtil.IsSpecialFile(path)) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[8192];
            int n = fs.Read(buf, 0, buf.Length);
            if (n == 0) return true;
            if (n >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return true;
            return Array.IndexOf(buf, (byte)0, 0, n) < 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Początek pliku jako tekst (BOM rozpoznawany, domyślnie UTF-8). Truncated: plik jest dłuższy niż pokazany.</summary>
    public static (string Text, bool Truncated) ReadText(string path, int maxBytes = MaxTextBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[(int)Math.Min(maxBytes, Math.Max(0, fs.Length))];
        int read = 0;
        while (read < buf.Length)
        {
            int n = fs.Read(buf, read, buf.Length - read);
            if (n == 0) break;
            read += n;
        }
        bool truncated = fs.Length > read;
        using var reader = new StreamReader(new MemoryStream(buf, 0, read), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        // Ucięty w połowie znaku UTF-8 - bez śmieci na końcu.
        if (truncated && text.Length > 0 && text[^1] == '�') text = text[..^1];
        return (text.Replace("\r\n", "\n"), truncated);
    }

    /// <summary>Szerokość i wysokość obrazu z nagłówka PNG / JPEG / GIF / BMP (bez dekodowania całości), albo null.</summary>
    public static (int Width, int Height)? ImageSize(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var h = new byte[32];
            if (fs.Read(h, 0, h.Length) < 26) return null;
            if (h[0] == 0x89 && h[1] == 'P' && h[2] == 'N' && h[3] == 'G')
                return (BigEndian(h, 16), BigEndian(h, 20));
            if (h[0] == 'G' && h[1] == 'I' && h[2] == 'F')
                return (h[6] | h[7] << 8, h[8] | h[9] << 8);
            if (h[0] == 'B' && h[1] == 'M')
                return (BitConverter.ToInt32(h, 18), Math.Abs(BitConverter.ToInt32(h, 22)));
            if (h[0] == 0xFF && h[1] == 0xD8)
            {
                // JPEG: szukaj znacznika SOFn z wymiarami.
                fs.Position = 2;
                for (int guard = 0; guard < 200; guard++)
                {
                    int ff = fs.ReadByte();
                    if (ff != 0xFF) return null;
                    int marker = fs.ReadByte();
                    while (marker == 0xFF) marker = fs.ReadByte();
                    if (marker < 0) return null;
                    var lenBytes = new byte[2];
                    if (fs.Read(lenBytes, 0, 2) < 2) return null;
                    int len = lenBytes[0] << 8 | lenBytes[1];
                    if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                    {
                        var sof = new byte[5];
                        if (fs.Read(sof, 0, 5) < 5) return null;
                        return (sof[3] << 8 | sof[4], sof[1] << 8 | sof[2]);
                    }
                    fs.Position += len - 2;
                }
            }
        }
        catch { }
        return null;
    }

    static int BigEndian(byte[] b, int i) => b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];

    /// <summary>Liczba elementów w folderze (do pewnego limitu - foldery z milionem plików nie blokują podglądu).</summary>
    public static (int Folders, int Files, bool More) CountFolder(string path, int limit = 10000, CancellationToken ct = default)
    {
        int folders = 0, files = 0;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (e is DirectoryInfo) folders++; else files++;
            if (folders + files >= limit) return (folders, files, true);
        }
        return (folders, files, false);
    }
}
