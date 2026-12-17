using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Miniatury do widoku miniatur (faza 1.5): pliki z dysku przez powłokę (<see cref="ShellThumbnail"/>, jak Eksplorator),
/// obrazy z serwera pobierane tylko w folderach z włączonym pobieraniem (D6), reszta - duża ikona typu.
/// Kolejka w tle: najpierw najnowsze prośby (to, co właśnie widać), prośby elementów już przewiniętych są pomijane.
/// </summary>
public static class Thumbnails
{
    sealed record Request(string Key, Func<CancellationToken, ImageSource?> Make, Func<bool> Wanted, TaskCompletionSource<ImageSource?> Done);

    const int Workers = 3;
    const int CacheLimit = 800;

    static readonly LinkedList<Request> Pending = new();
    static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly LinkedList<string> CacheOrder = new();
    static readonly SemaphoreSlim Signal = new(0);
    static bool _started;

    /// <summary>Miniatura z pamięci (bez pracy w tle) albo null.</summary>
    public static ImageSource? Cached(FileItem item, int px, bool remoteAllowed)
    {
        lock (Cache) return Cache.TryGetValue(KeyFor(item, px, remoteAllowed), out var img) ? img : null;
    }

    /// <summary>
    /// Miniatura w tle. <paramref name="wanted"/> wołane z wątku roboczego: fałsz = element już niewidoczny, pomiń.
    /// Wynik null = zostaje ikona.
    /// </summary>
    public static Task<ImageSource?> GetAsync(FileItem item, int px, bool remoteAllowed, Func<bool> wanted)
    {
        var key = KeyFor(item, px, remoteAllowed);
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit)) return Task.FromResult<ImageSource?>(hit);
        Func<CancellationToken, ImageSource?> make = MakerFor(item, px, remoteAllowed);
        var req = new Request(key, make, wanted, new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (Pending)
        {
            Pending.AddLast(req);
            if (!_started)
            {
                _started = true;
                for (int i = 0; i < Workers; i++)
                    new Thread(Work) { IsBackground = true, Name = "Miniatury", Priority = ThreadPriority.BelowNormal }.Start();
            }
        }
        Signal.Release();
        return req.Done.Task;
    }

    static string KeyFor(FileItem item, int px, bool remoteAllowed) =>
        $"{item.FullPath}|{item.Modified.Ticks}|{item.Size}|{px}|{(remoteAllowed ? 1 : 0)}";

    static Func<CancellationToken, ImageSource?> MakerFor(FileItem item, int px, bool remoteAllowed)
    {
        var path = item.FullPath;
        if (RemotePath.IsRemote(path))
        {
            if (remoteAllowed && !item.IsDirectory && ViewPrefs.IsImage(item.Name) && item.Size is > 0 and <= ViewPrefs.MaxRemoteImageBytes)
                return ct => DownloadImage(path, px, ct) ?? TypeIcon(item.Name, false, px);
            return _ => TypeIcon(item.Name, item.IsDirectory, px);
        }
        // Wnętrze archiwum: plików nie ma na dysku - ikona typu.
        if (Archives.IsInside(path)) return _ => TypeIcon(item.Name, item.IsDirectory, px);
        return _ => ShellThumbnail.Get(path, px) ?? TypeIcon(item.Name, item.IsDirectory, px);
    }

    static void Work()
    {
        while (true)
        {
            Signal.Wait();
            Request? req;
            lock (Pending)
            {
                if (Pending.Count == 0) continue;
                req = Pending.Last!.Value; // najnowsze pierwsze: to, co użytkownik właśnie ogląda
                Pending.RemoveLast();
            }
            if (!req.Wanted())
            {
                req.Done.TrySetResult(null);
                continue;
            }
            ImageSource? img = null;
            try
            {
                lock (Cache)
                    if (Cache.TryGetValue(req.Key, out var hit)) img = hit;
                img ??= req.Make(CancellationToken.None);
            }
            catch
            {
                img = null;
            }
            if (img != null)
            {
                if (img.CanFreeze && !img.IsFrozen) img.Freeze();
                lock (Cache)
                {
                    if (!Cache.ContainsKey(req.Key))
                    {
                        Cache[req.Key] = img;
                        CacheOrder.AddLast(req.Key);
                        while (CacheOrder.Count > CacheLimit)
                        {
                            Cache.Remove(CacheOrder.First!.Value);
                            CacheOrder.RemoveFirst();
                        }
                    }
                }
            }
            req.Done.TrySetResult(img);
        }
    }

    /// <summary>Obraz z serwera do pamięci i zmniejszony przy dekodowaniu (bez pliku tymczasowego).</summary>
    static ImageSource? DownloadImage(string uri, int px, CancellationToken ct)
    {
        try
        {
            using var ms = new MemoryStream();
            Remote.DownloadAsync(uri, ms, null, ct).GetAwaiter().GetResult();
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.StreamSource = ms;
            bmp.DecodePixelWidth = px;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------- duża ikona typu (bez pliku na dysku)

    static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ikona typu (po rozszerzeniu) z listy ikon powłoki: 256 px dla dużych miniatur, 48 px dla małych.</summary>
    public static ImageSource? TypeIcon(string name, bool directory, int px)
    {
        var ext = directory ? "<folder>" : Path.GetExtension(name);
        int list = px > 64 ? SHIL_JUMBO : SHIL_EXTRALARGE;
        var key = $"{ext}|{list}";
        lock (Icons)
            if (Icons.TryGetValue(key, out var hit)) return hit;
        ImageSource? img = null;
        var info = new SHFILEINFO();
        uint attrs = directory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
        var fake = directory ? "folder" : "plik" + ext;
        if (SHGetFileInfo(fake, attrs, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_SYSICONINDEX | SHGFI_USEFILEATTRIBUTES) != IntPtr.Zero)
        {
            var iid = typeof(IImageList).GUID;
            if (SHGetImageList(list, ref iid, out var imageList) == 0 && imageList != null)
            {
                IntPtr hicon = IntPtr.Zero;
                try
                {
                    if (imageList.GetIcon(info.iIcon, ILD_TRANSPARENT, out hicon) == 0 && hicon != IntPtr.Zero)
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(hicon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        img = src;
                    }
                }
                catch { }
                finally
                {
                    if (hicon != IntPtr.Zero) DestroyIcon(hicon);
                    Marshal.ReleaseComObject(imageList);
                }
            }
        }
        lock (Icons) Icons[key] = img;
        return img;
    }

    const int SHIL_EXTRALARGE = 2, SHIL_JUMBO = 4;
    const uint SHGFI_SYSICONINDEX = 0x4000, SHGFI_USEFILEATTRIBUTES = 0x10;
    const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;
    const int ILD_TRANSPARENT = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("shell32.dll", EntryPoint = "#727")]
    static extern int SHGetImageList(int list, ref Guid iid, out IImageList? imageList);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hicon);

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
        [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        [PreserveSig] int Draw(IntPtr pimldp);
        [PreserveSig] int Remove(int i);
        [PreserveSig] int GetIcon(int i, int flags, out IntPtr picon);
    }
}
