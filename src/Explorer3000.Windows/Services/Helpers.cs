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

/// <summary>
/// Klik w element bez przycisku (wiersz, kafelek): tylko wciśnięcie i puszczenie na tym samym elemencie.
/// Samo puszczenie (np. kliknięcie, które otworzyło panel pod kursorem) niczego nie uruchamia.
/// </summary>
public static class Click
{
    public static void On(System.Windows.UIElement element, Action action)
    {
        bool pressed = false;
        element.MouseLeftButtonDown += (_, e) =>
        {
            pressed = true;
            e.Handled = true;
        };
        element.MouseLeave += (_, _) => pressed = false;
        element.MouseLeftButtonUp += (_, e) =>
        {
            if (!pressed) return;
            pressed = false;
            e.Handled = true;
            action();
        };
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
