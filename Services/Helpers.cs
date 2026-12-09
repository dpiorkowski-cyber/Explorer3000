using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Explorer3000.Services;

/// <summary>Ikony i nazwy typów z powłoki Windows, cache'owane po rozszerzeniu. Wywoływać z wątku UI.</summary>
public static class ShellInfo
{
    static readonly Dictionary<string, (ImageSource? Icon, string Type)> Cache = new();

    public static (ImageSource? Icon, string Type) Get(string name, bool isDirectory)
    {
        string key = isDirectory ? "<dir>" : Path.GetExtension(name).ToLowerInvariant();
        if (key.Length == 0) key = "<noext>";
        if (Cache.TryGetValue(key, out var hit)) return hit;

        string probe = isDirectory ? "folder" : key == "<noext>" ? "plik" : "plik" + key;
        uint attr = isDirectory ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY : NativeMethods.FILE_ATTRIBUTE_NORMAL;
        var info = new NativeMethods.SHFILEINFO();
        NativeMethods.SHGetFileInfo(probe, attr, ref info, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
            NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON | NativeMethods.SHGFI_TYPENAME | NativeMethods.SHGFI_USEFILEATTRIBUTES);

        ImageSource? icon = null;
        if (info.hIcon != IntPtr.Zero)
        {
            try
            {
                var bmp = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                icon = bmp;
            }
            catch { /* brak ikony nie jest problemem */ }
            finally { NativeMethods.DestroyIcon(info.hIcon); }
        }

        string type = string.IsNullOrWhiteSpace(info.szTypeName)
            ? (isDirectory ? "Folder" : key.TrimStart('.').ToUpperInvariant())
            : info.szTypeName;

        var result = (icon, type);
        Cache[key] = result;
        return result;
    }
}

public static class ShellPathIcons
{
    static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Prawdziwa ikona konkretnej ścieżki (dyski, Pobrane, Obrazy...). Wywoływać z wątku UI.</summary>
    public static ImageSource? Get(string path)
    {
        if (Cache.TryGetValue(path, out var hit)) return hit;
        ImageSource? icon = null;
        try
        {
            var info = new NativeMethods.SHFILEINFO();
            NativeMethods.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON);
            if (info.hIcon != IntPtr.Zero)
            {
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    icon = bmp;
                }
                finally { NativeMethods.DestroyIcon(info.hIcon); }
            }
        }
        catch { }
        icon ??= ShellInfo.Get("folder", true).Icon;
        Cache[path] = icon;
        return icon;
    }

    public static void Forget(string path) => Cache.Remove(path);
}

public static class Fmt
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{Math.Ceiling(kb):N0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:N1} MB";
        double gb = mb / 1024.0;
        if (gb < 1024) return $"{gb:N1} GB";
        return $"{gb / 1024.0:N1} TB";
    }

    /// <summary>1 element, 2 elementy, 5 elementów, 22 elementy...</summary>
    public static string Items(int n)
    {
        if (n == 1) return "element";
        int last = n % 10, lastTwo = n % 100;
        return last is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? "elementy" : "elementów";
    }

    public static string Count(int n) => $"{n} {Items(n)}";
}

public static class PathUtil
{
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Pełna ścieżka bez końcowego "\" (poza katalogiem głównym dysku).</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        return full.Length > root.Length ? full.TrimEnd('\\', '/') : full;
    }

    public static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    public static bool IsSameOrInside(string child, string parent)
    {
        child = Normalize(child);
        parent = Normalize(parent);
        return SamePath(child, parent) ||
               child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>"raport.pdf" -> "raport (2).pdf" (lub kolejny wolny numer).</summary>
    public static string UniqueName(string path, bool isDirectory)
    {
        var dir = Path.GetDirectoryName(path)!;
        var file = Path.GetFileName(path);
        var name = isDirectory ? file : Path.GetFileNameWithoutExtension(file);
        var ext = isDirectory ? "" : Path.GetExtension(file);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!Exists(candidate)) return candidate;
        }
    }

    public static void Move(string src, string dst)
    {
        if (Directory.Exists(src)) Directory.Move(src, dst);
        else File.Move(src, dst);
    }

    public static string DisplayName(string folder)
    {
        var name = Path.GetFileName(folder.TrimEnd('\\'));
        return string.IsNullOrEmpty(name) ? folder : name;
    }
}

public static class Visuals
{
    public static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    public static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            var deeper = FindChild<T>(child);
            if (deeper != null) return deeper;
        }
        return null;
    }
}
