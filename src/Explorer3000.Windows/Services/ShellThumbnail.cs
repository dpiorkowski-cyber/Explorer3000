using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Explorer3000.Services;

/// <summary>
/// Miniatura pliku z powłoki Windows (IShellItemImageFactory) - ta sama, co w Eksploratorze: pierwsza strona PDF,
/// klatka filmu, dokument Office, okładka. Bez programu do miniatur zwraca duża ikonę typu.
/// </summary>
public static class ShellThumbnail
{
    public static ImageSource? Get(string path, int size, bool iconFallback = true)
    {
        IntPtr hbmp = IntPtr.Zero;
        object? item = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item) != 0 || item is not IShellItemImageFactory factory) return null;
            var flags = SIIGBF.BiggerSizeOk | (iconFallback ? 0 : SIIGBF.ThumbnailOnly);
            if (factory.GetImage(new SIZE { cx = size, cy = size }, flags, out hbmp) != 0 || hbmp == IntPtr.Zero) return null;
            return ToBitmapSource(hbmp);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
            if (item != null) Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>
    /// 32-bitowa sekcja DIB z kanałem alfa (premultiplied) wprost do WPF. CreateBitmapSourceFromHBitmap gubi
    /// przezroczystość - ikony miałyby czarne tło. Sekcja z dodatnią wysokością jest zapisana od dołu.
    /// </summary>
    static BitmapSource? ToBitmapSource(IntPtr hbmp)
    {
        var ds = new DIBSECTION();
        if (GetObject(hbmp, Marshal.SizeOf<DIBSECTION>(), ref ds) == 0 || ds.dsBm.bmBits == IntPtr.Zero || ds.dsBm.bmBitsPixel != 32)
        {
            var fallback = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            fallback.Freeze();
            return fallback;
        }
        int w = ds.dsBm.bmWidth, h = ds.dsBm.bmHeight, stride = ds.dsBm.bmWidthBytes;
        var pixels = new byte[stride * h];
        Marshal.Copy(ds.dsBm.bmBits, pixels, 0, pixels.Length);
        if (ds.dsBmih.biHeight > 0)
        {
            var flipped = new byte[pixels.Length];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(pixels, (h - 1 - y) * stride, flipped, y * stride, stride);
            pixels = flipped;
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public int biSize, biWidth, biHeight; public ushort biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }

    [StructLayout(LayoutKind.Sequential)]
    struct DIBSECTION { public BITMAP dsBm; public BITMAPINFOHEADER dsBmih; public int dsBitfield0, dsBitfield1, dsBitfield2; public IntPtr dshSection; public int dsOffset; }

    [DllImport("gdi32.dll")]
    static extern int GetObject(IntPtr h, int size, ref DIBSECTION ds);

    [Flags]
    enum SIIGBF { ResizeToFit = 0, BiggerSizeOk = 1, MemoryOnly = 2, IconOnly = 4, ThumbnailOnly = 8, InCacheOnly = 16 }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr hObject);
}
