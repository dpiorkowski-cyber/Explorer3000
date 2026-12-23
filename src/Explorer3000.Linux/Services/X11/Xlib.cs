using System.Runtime.InteropServices;
using System.Text;

namespace Explorer3000.Linux.Services.X11;

/// <summary>
/// Minimum libX11 / libXext / libXtst przez P/Invoke (bez xdotool). Każdy użytkownik ma własne połączenie (<see cref="XDisplay"/>)
/// i używa go z jednego wątku. Globalnej obsługi błędów X nie podmieniamy: ustawia ją Avalonia i tylko zapisuje błąd
/// (BadWindow dla zamkniętego okna nie kończy procesu). Dlatego połączenia otwieramy dopiero po starcie Avalonii.
/// </summary>
internal static class Xlib
{
    const string X = "libX11.so.6";
    const string Xext = "libXext.so.6";
    const string Xtst = "libXtst.so.6";

    public const int Success = 0;
    public const int PropertyNotify = 28;
    public const long PropertyChangeMask = 1L << 22;
    public const long SubstructureNotifyMask = 1L << 19;
    public const long SubstructureRedirectMask = 1L << 20;
    public const int ClientMessage = 33;
    public const uint XkbUseCoreKbd = 0x0100;
    public const byte LockMask = 1 << 1;

    [DllImport(X)] public static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(X)] public static extern int XCloseDisplay(IntPtr d);
    [DllImport(X)] public static extern IntPtr XDefaultRootWindow(IntPtr d);
    [DllImport(X)] public static extern IntPtr XInternAtom(IntPtr d, string name, bool onlyIfExists);
    [DllImport(X)] public static extern IntPtr XGetAtomName(IntPtr d, IntPtr atom);
    [DllImport(X)] public static extern int XFree(IntPtr data);
    [DllImport(X)] public static extern int XSelectInput(IntPtr d, IntPtr w, IntPtr mask);
    [DllImport(X)] public static extern int XPending(IntPtr d);
    [DllImport(X)] public static extern int XNextEvent(IntPtr d, IntPtr ev);
    [DllImport(X)] public static extern int XConnectionNumber(IntPtr d);
    [DllImport(X)] public static extern int XFlush(IntPtr d);
    [DllImport(X)] public static extern int XSync(IntPtr d, bool discard);

    [DllImport(X)]
    public static extern int XGetWindowProperty(IntPtr d, IntPtr w, IntPtr property, IntPtr offset, IntPtr length, bool delete,
        IntPtr reqType, out IntPtr actualType, out int actualFormat, out IntPtr nitems, out IntPtr bytesAfter, out IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    public struct XClassHint
    {
        public IntPtr ResName;
        public IntPtr ResClass;
    }

    [DllImport(X)] public static extern int XGetClassHint(IntPtr d, IntPtr w, out XClassHint hint);
    [DllImport(X)] public static extern int XGetTransientForHint(IntPtr d, IntPtr w, out IntPtr parent);
    [DllImport(X)] public static extern int XSetTransientForHint(IntPtr d, IntPtr w, IntPtr parent);

    [DllImport(X)]
    public static extern bool XTranslateCoordinates(IntPtr d, IntPtr src, IntPtr dest, int x, int y, out int dx, out int dy, out IntPtr child);

    [DllImport(X)]
    public static extern int XGetGeometry(IntPtr d, IntPtr drawable, out IntPtr root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);

    /// <summary>XClientMessageEvent dopełniony do rozmiaru XEvent (192 bajty na 64 bitach).</summary>
    [StructLayout(LayoutKind.Sequential, Size = 192)]
    public struct XClientMessageEvent
    {
        public int Type;
        public IntPtr Serial;
        public int SendEvent;
        public IntPtr Display;
        public IntPtr Window;
        public IntPtr MessageType;
        public int Format;
        public IntPtr L0, L1, L2, L3, L4;
    }

    [DllImport(X)] public static extern int XSendEvent(IntPtr d, IntPtr w, bool propagate, IntPtr mask, ref XClientMessageEvent ev);

    [DllImport(X)] public static extern int XDisplayKeycodes(IntPtr d, out int min, out int max);
    [DllImport(X)] public static extern IntPtr XGetKeyboardMapping(IntPtr d, byte first, int count, out int keysymsPerKeycode);
    [DllImport(X)] public static extern int XChangeKeyboardMapping(IntPtr d, int first, int keysymsPerKeycode, IntPtr[] keysyms, int count);
    [DllImport(X)] public static extern byte XKeysymToKeycode(IntPtr d, IntPtr keysym);
    [DllImport(X)] public static extern IntPtr XkbKeycodeToKeysym(IntPtr d, byte keycode, int group, int level);

    [StructLayout(LayoutKind.Sequential)]
    public struct XkbStateRec
    {
        public byte Group;
        public byte LockedGroup;
        public ushort BaseGroup;
        public ushort LatchedGroup;
        public byte Mods;
        public byte BaseMods;
        public byte LatchedMods;
        public byte LockedMods;
        public byte CompatState;
        public byte GrabMods;
        public byte CompatGrabMods;
        public byte LookupMods;
        public byte CompatLookupMods;
        public ushort PtrButtons;
    }

    [DllImport(X)] public static extern int XkbGetState(IntPtr d, uint deviceSpec, out XkbStateRec state);

    public const int ShapeSet = 0;
    public const int ShapeInput = 2;

    /// <summary>Kształt okna z listy prostokątów; ShapeInput bez prostokątów = okno niewidoczne dla myszy.</summary>
    [DllImport(Xext)]
    public static extern void XShapeCombineRectangles(IntPtr d, IntPtr w, int kind, int xOff, int yOff, IntPtr rectangles, int count, int op, int ordering);

    [DllImport(Xtst)] public static extern int XTestFakeKeyEvent(IntPtr d, uint keycode, bool isPress, IntPtr delay);
    [DllImport(Xtst)] public static extern bool XTestQueryExtension(IntPtr d, out int eventBase, out int errorBase, out int major, out int minor);

    [DllImport("libc", SetLastError = true)]
    public static extern int poll([In, Out] PollFd[] fds, nuint nfds, int timeout);

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    public static bool IsX11Session =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) && !IsWaylandSession;

    public static bool IsWaylandSession =>
        string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase) ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
}

/// <summary>Własne połączenie z serwerem X z odczytem właściwości okien.</summary>
internal sealed class XDisplay : IDisposable
{
    public IntPtr Handle { get; private set; }
    public IntPtr Root { get; }
    readonly Dictionary<string, IntPtr> _atoms = new();

    XDisplay(IntPtr handle)
    {
        Handle = handle;
        Root = Xlib.XDefaultRootWindow(handle);
    }

    public static XDisplay? Open()
    {
        try
        {
            var h = Xlib.XOpenDisplay(IntPtr.Zero);
            return h == IntPtr.Zero ? null : new XDisplay(h);
        }
        catch (Exception)
        {
            return null; // brak libX11
        }
    }

    public IntPtr Atom(string name)
    {
        if (!_atoms.TryGetValue(name, out var a)) _atoms[name] = a = Xlib.XInternAtom(Handle, name, false);
        return a;
    }

    public string? AtomName(IntPtr atom)
    {
        if (atom == IntPtr.Zero) return null;
        var p = Xlib.XGetAtomName(Handle, atom);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { Xlib.XFree(p); }
    }

    /// <summary>Właściwość jako bajty (format 8) albo wartości long (format 32). Null, gdy brak albo okno zniknęło.</summary>
    (int Format, byte[] Bytes, long[] Longs)? Property(IntPtr w, string name, int maxItems = 1024)
    {
        int rc = Xlib.XGetWindowProperty(Handle, w, Atom(name), IntPtr.Zero, (IntPtr)maxItems, false, IntPtr.Zero,
            out var type, out var format, out var nitems, out _, out var data);
        if (rc != Xlib.Success) return null;
        try
        {
            if (type == IntPtr.Zero || data == IntPtr.Zero) return null;
            int n = (int)Math.Min(nitems.ToInt64(), maxItems);
            if (format == 8)
            {
                var b = new byte[n];
                Marshal.Copy(data, b, 0, n);
                return (8, b, Array.Empty<long>());
            }
            if (format == 32)
            {
                // Format 32 w Xlib to tablica C long (8 bajtów na 64 bitach).
                var l = new long[n];
                for (int i = 0; i < n; i++) l[i] = Marshal.ReadIntPtr(data, i * IntPtr.Size).ToInt64();
                return (32, Array.Empty<byte>(), l);
            }
            return null;
        }
        finally
        {
            if (data != IntPtr.Zero) Xlib.XFree(data);
        }
    }

    public string? StringProperty(IntPtr w, string name)
    {
        var p = Property(w, name);
        if (p is not { Format: 8 } v) return null;
        var bytes = v.Bytes;
        int len = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes, 0, len < 0 ? bytes.Length : len);
    }

    public long[] LongsProperty(IntPtr w, string name) => Property(w, name) is { Format: 32 } v ? v.Longs : Array.Empty<long>();

    public IntPtr ActiveWindow() => LongsProperty(Root, "_NET_ACTIVE_WINDOW") is { Length: > 0 } a ? (IntPtr)a[0] : IntPtr.Zero;

    public string? Title(IntPtr w) => StringProperty(w, "_NET_WM_NAME") ?? StringProperty(w, "WM_NAME");

    public int Pid(IntPtr w) => LongsProperty(w, "_NET_WM_PID") is { Length: > 0 } p ? (int)p[0] : 0;

    public (string? Name, string? Class) ClassHint(IntPtr w)
    {
        if (Xlib.XGetClassHint(Handle, w, out var hint) == 0) return (null, null);
        try { return (Marshal.PtrToStringUTF8(hint.ResName), Marshal.PtrToStringUTF8(hint.ResClass)); }
        finally
        {
            if (hint.ResName != IntPtr.Zero) Xlib.XFree(hint.ResName);
            if (hint.ResClass != IntPtr.Zero) Xlib.XFree(hint.ResClass);
        }
    }

    public bool HasTransientFor(IntPtr w) => Xlib.XGetTransientForHint(Handle, w, out var p) != 0 && p != IntPtr.Zero;

    public List<string> WindowTypes(IntPtr w) => LongsProperty(w, "_NET_WM_WINDOW_TYPE").Select(a => AtomName((IntPtr)a)).OfType<string>().ToList();

    /// <summary>Położenie okna na ekranie z ramką menedżera okien (<c>_NET_FRAME_EXTENTS</c>). Null, gdy okno zniknęło.</summary>
    public (int X, int Y, int Width, int Height)? FrameGeometry(IntPtr w)
    {
        if (Xlib.XGetGeometry(Handle, w, out _, out _, out _, out var width, out var height, out _, out _) == 0) return null;
        if (!Xlib.XTranslateCoordinates(Handle, w, Root, 0, 0, out var x, out var y, out _)) return null;
        var ext = LongsProperty(w, "_NET_FRAME_EXTENTS");
        int left = 0, right = 0, top = 0, bottom = 0;
        if (ext.Length >= 4)
        {
            left = (int)ext[0];
            right = (int)ext[1];
            top = (int)ext[2];
            bottom = (int)ext[3];
        }
        return (x - left, y - top, (int)width + left + right, (int)height + top + bottom);
    }

    /// <summary>Prośba do menedżera okien o aktywację (źródło 2 = jak z paska zadań, bez blokady kradzieży fokusu).</summary>
    public void RequestActivate(IntPtr w)
    {
        var ev = new Xlib.XClientMessageEvent
        {
            Type = Xlib.ClientMessage,
            SendEvent = 1,
            Display = Handle,
            Window = w,
            MessageType = Atom("_NET_ACTIVE_WINDOW"),
            Format = 32,
            L0 = (IntPtr)2,
            L1 = IntPtr.Zero,
            L2 = IntPtr.Zero,
        };
        Xlib.XSendEvent(Handle, Root, false, (IntPtr)(Xlib.SubstructureRedirectMask | Xlib.SubstructureNotifyMask), ref ev);
        Xlib.XFlush(Handle);
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero) return;
        try { Xlib.XCloseDisplay(Handle); } catch { }
        Handle = IntPtr.Zero;
    }
}

/// <summary>Pojedyncze operacje z krótkim połączeniem (okno wyboru w procesie portalu).</summary>
internal static class X11Window
{
    /// <summary>Położenie okna programu (z ramką), żeby wyśrodkować nad nim okno wyboru.</summary>
    public static (int X, int Y, int Width, int Height)? Geometry(ulong xid)
    {
        if (!Xlib.IsX11Session && Environment.GetEnvironmentVariable("DISPLAY") == null) return null;
        using var d = XDisplay.Open();
        return d?.FrameGeometry((IntPtr)(long)xid);
    }

    /// <summary><c>WM_TRANSIENT_FOR</c>: menedżer okien trzyma okno wyboru nad oknem programu.</summary>
    public static void SetTransientFor(IntPtr own, ulong parent)
    {
        using var d = XDisplay.Open();
        if (d == null) return;
        // Sprawdzenie, że okno rodzica istnieje (inaczej BadWindow tylko w logu, ale bez sensu).
        if (d.FrameGeometry((IntPtr)(long)parent) == null) return;
        Xlib.XSetTransientForHint(d.Handle, own, (IntPtr)(long)parent);
        Xlib.XSync(d.Handle, false);
    }
}
