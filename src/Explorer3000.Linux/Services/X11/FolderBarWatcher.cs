using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Explorer3000.Services.Portal;

namespace Explorer3000.Linux.Services.X11;

/// <summary>Okno wyboru pliku innego programu, przy którym stoi pasek.</summary>
public sealed record ForeignDialog(IntPtr Xid, DialogKind Kind, bool Save, string Title, string? Role, int X, int Y, int Width, int Height);

/// <summary>
/// Obserwuje aktywne okno (<c>_NET_ACTIVE_WINDOW</c>) we własnym połączeniu X i wątku. Zdarzenia idą do wywołującego
/// przez <see cref="DialogChanged"/> (z wątku obserwatora). Klawisze wysyła tylko <see cref="RequestSwitch"/>, czyli po kliknięciu
/// w pasek, i tylko do tego samego okna (ten sam XID, rola i tytuł), które musi być aktywne przed każdą porcją znaków.
/// </summary>
public sealed class FolderBarWatcher : IDisposable
{
    readonly int _ownPid = Environment.ProcessId;
    readonly ConcurrentQueue<(ForeignDialog Dialog, string Path, Action<SwitchResult> Done)> _requests = new();
    readonly ConcurrentDictionary<long, byte> _ownWindows = new();
    readonly Thread _thread;
    volatile bool _stop;
    ForeignDialog? _current;

    /// <summary>Nowe okno wyboru albo null (zniknęło / aktywne jest inne okno). Wołane z wątku obserwatora.</summary>
    public event Action<ForeignDialog?>? DialogChanged;

    public enum SwitchResult { Done, DialogGone, NotActive, CapsLock, Failed }

    FolderBarWatcher()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Explorer3000 pasek folderów" }; // i18n: bez tłumaczenia (nazwa wątku)
    }

    /// <summary>Start obserwatora; null poza X11 albo bez libX11/libXtst.</summary>
    public static FolderBarWatcher? Start()
    {
        if (!Xlib.IsX11Session) return null;
        var w = new FolderBarWatcher();
        w._thread.Start();
        return w;
    }

    /// <summary>Własne okna (pasek): ich aktywacja nie chowa paska.</summary>
    public void AddOwnWindow(IntPtr xid) => _ownWindows[xid.ToInt64()] = 0;

    /// <summary>Po kliknięciu w pasek: przełącz okno wyboru na folder. Wynik przychodzi z wątku obserwatora.</summary>
    public void RequestSwitch(ForeignDialog dialog, string path, Action<SwitchResult> done) => _requests.Enqueue((dialog, path, done));

    public void Dispose() => _stop = true;

    // ------------------------------------------------------------------ wątek

    void Run()
    {
        XDisplay? d = null;
        IntPtr ev = IntPtr.Zero;
        try
        {
            d = XDisplay.Open();
            if (d == null) return;
            ev = Marshal.AllocHGlobal(256);
            var activeAtom = d.Atom("_NET_ACTIVE_WINDOW");
            Xlib.XSelectInput(d.Handle, d.Root, (IntPtr)Xlib.PropertyChangeMask);
            Xlib.XFlush(d.Handle);
            Evaluate(d);
            var fds = new[] { new Xlib.PollFd { Fd = Xlib.XConnectionNumber(d.Handle), Events = 1 } };
            var lastCheck = DateTime.UtcNow;
            while (!_stop)
            {
                bool changed = false;
                while (Xlib.XPending(d.Handle) > 0)
                {
                    Xlib.XNextEvent(d.Handle, ev);
                    if (Marshal.ReadInt32(ev, 0) == Xlib.PropertyNotify && Marshal.ReadIntPtr(ev, 40) == activeAtom) changed = true;
                }
                if (changed) Evaluate(d);

                while (_requests.TryDequeue(out var req))
                {
                    SwitchResult result;
                    try { result = Switch(d, req.Dialog, req.Path); }
                    catch { result = SwitchResult.Failed; }
                    try { req.Done(result); } catch { }
                }

                // Okno mogło się przesunąć albo zamknąć bez zmiany aktywnego okna.
                if (_current != null && DateTime.UtcNow - lastCheck > TimeSpan.FromMilliseconds(400))
                {
                    lastCheck = DateTime.UtcNow;
                    var g = d.FrameGeometry(_current.Xid);
                    if (g == null) Publish(null);
                    else if (g.Value != (_current.X, _current.Y, _current.Width, _current.Height))
                        Publish(_current with { X = g.Value.X, Y = g.Value.Y, Width = g.Value.Width, Height = g.Value.Height });
                }
                fds[0].Revents = 0;
                Xlib.poll(fds, 1, 150);
            }
        }
        catch
        {
            // Pasek jest dodatkiem: błąd X wyłącza go po cichu.
        }
        finally
        {
            if (ev != IntPtr.Zero) Marshal.FreeHGlobal(ev);
            d?.Dispose();
            if (_current != null) Publish(null);
        }
    }

    void Evaluate(XDisplay d)
    {
        var w = d.ActiveWindow();
        if (w == IntPtr.Zero) return;
        if (_ownWindows.ContainsKey(w.ToInt64())) return;
        int pid = d.Pid(w);
        if (pid == _ownPid) return; // nasze okno (pasek, eksplorator): pasek zostaje
        var dialog = Describe(d, w, pid);
        if (dialog == null)
        {
            if (_current != null) Publish(null);
            return;
        }
        if (_current?.Xid == dialog.Xid && _current == dialog) return;
        Publish(dialog);
    }

    ForeignDialog? Describe(XDisplay d, IntPtr w, int pid)
    {
        var (resName, resClass) = d.ClassHint(w);
        var role = d.StringProperty(w, "WM_WINDOW_ROLE");
        var title = d.Title(w);
        var info = new X11WindowInfo((ulong)w.ToInt64(), d.WindowTypes(w), role, resName, resClass, title, d.HasTransientFor(w), pid);
        var detected = FileDialogDetector.Detect(info, _ownPid);
        if (detected.Kind == DialogKind.None) return null;
        var g = d.FrameGeometry(w);
        if (g == null) return null;
        return new ForeignDialog(w, detected.Kind, detected.Save, title ?? "", role, g.Value.X, g.Value.Y, g.Value.Width, g.Value.Height);
    }

    void Publish(ForeignDialog? dialog)
    {
        _current = dialog;
        try { DialogChanged?.Invoke(dialog); } catch { }
    }

    // ------------------------------------------------------------------ przełączanie folderu (GTK3)

    SwitchResult Switch(XDisplay d, ForeignDialog dialog, string path)
    {
        if (dialog.Kind != DialogKind.GtkFileChooser || !X11Keys.CanType(path)) return SwitchResult.Failed; // zostaje schowek
        // To samo okno: istnieje, ta sama rola i tytuł.
        if (d.FrameGeometry(dialog.Xid) == null) return SwitchResult.DialogGone;
        if (d.StringProperty(dialog.Xid, "WM_WINDOW_ROLE") != dialog.Role || (d.Title(dialog.Xid) ?? "") != dialog.Title)
            return SwitchResult.DialogGone;
        if (!Xlib.XTestQueryExtension(d.Handle, out _, out _, out _, out _)) return SwitchResult.Failed;

        Xlib.XkbGetState(d.Handle, Xlib.XkbUseCoreKbd, out var state);
        if ((state.LockedMods & Xlib.LockMask) != 0) return SwitchResult.CapsLock;

        if (d.ActiveWindow() != dialog.Xid)
        {
            d.RequestActivate(dialog.Xid);
            var until = DateTime.UtcNow.AddMilliseconds(600);
            while (d.ActiveWindow() != dialog.Xid)
            {
                if (DateTime.UtcNow > until) return SwitchResult.NotActive;
                Thread.Sleep(30);
            }
            Thread.Sleep(80); // GTK potrzebuje chwili na przyjęcie fokusu
        }

        using var kb = new KeyTyper(d, state.Group);
        bool StillActive() => d.ActiveWindow() == dialog.Xid;

        // Ctrl+L (pole ścieżki), Ctrl+A (zaznacz wszystko), ścieżka z "/" na końcu, Enter.
        if (!kb.Chord(X11Keys.ControlL, 'l') || !StillActive()) return SwitchResult.NotActive;
        Thread.Sleep(60);
        if (!kb.Chord(X11Keys.ControlL, 'a') || !StillActive()) return SwitchResult.NotActive;
        var text = path.EndsWith('/') ? path : path + "/";
        int n = 0;
        foreach (var sym in X11Keys.Keysyms(text))
        {
            if (++n % 8 == 0 && !StillActive()) return SwitchResult.NotActive;
            if (!kb.Type(sym)) return SwitchResult.Failed;
        }
        if (!StillActive()) return SwitchResult.NotActive;
        kb.Type(X11Keys.Return);
        return SwitchResult.Done;
    }

    /// <summary>
    /// Pisanie przez XTest w bieżącym układzie klawiatury (grupa XKB). Znaki, których układ nie ma na poziomie 1-2,
    /// idą przez chwilowe przypisanie wolnego klawisza (jak w xdotool); przypisanie jest cofane na końcu.
    /// </summary>
    sealed class KeyTyper : IDisposable
    {
        readonly XDisplay _d;
        readonly int _group;
        readonly int _min, _max;
        int _spare = -1;
        bool _spareUsed;

        public KeyTyper(XDisplay d, int group)
        {
            _d = d;
            _group = group;
            Xlib.XDisplayKeycodes(d.Handle, out _min, out _max);
        }

        (byte Code, bool Shift)? Find(uint keysym, int group)
        {
            for (int kc = _min; kc <= _max; kc++)
                for (int level = 0; level < 2; level++)
                    if ((ulong)Xlib.XkbKeycodeToKeysym(_d.Handle, (byte)kc, group, level).ToInt64() == keysym)
                        return ((byte)kc, level == 1);
            return null;
        }

        void Key(byte code, bool press) => Xlib.XTestFakeKeyEvent(_d.Handle, code, press, IntPtr.Zero);

        /// <summary>Modyfikator + litera (skrót). Litera z bieżącej grupy, a gdy jej nie ma (np. cyrylica) - z pierwszej.</summary>
        public bool Chord(uint modifier, char letter)
        {
            var mod = Find(modifier, _group) ?? Find(modifier, 0);
            var key = Find(letter, _group) ?? Find(letter, 0);
            if (mod == null || key == null) return false;
            Key(mod.Value.Code, true);
            Key(key.Value.Code, true);
            Key(key.Value.Code, false);
            Key(mod.Value.Code, false);
            Xlib.XSync(_d.Handle, false);
            return true;
        }

        public bool Type(uint keysym)
        {
            var found = Find(keysym, _group);
            if (found is { } f)
            {
                byte? shift = f.Shift ? Find(X11Keys.ShiftL, _group)?.Code ?? Find(X11Keys.ShiftL, 0)?.Code : null;
                if (f.Shift && shift == null) return false;
                if (shift is { } s) Key(s, true);
                Key(f.Code, true);
                Key(f.Code, false);
                if (shift is { } s2) Key(s2, false);
                Xlib.XSync(_d.Handle, false);
                Thread.Sleep(4);
                return true;
            }
            return TypeRemapped(keysym);
        }

        bool TypeRemapped(uint keysym)
        {
            if (_spare < 0) _spare = FindSpareKeycode();
            if (_spare < 0) return false;
            Xlib.XChangeKeyboardMapping(_d.Handle, _spare, 1, new[] { (IntPtr)(long)keysym }, 1);
            Xlib.XSync(_d.Handle, false);
            _spareUsed = true;
            Thread.Sleep(20);
            Key((byte)_spare, true);
            Key((byte)_spare, false);
            Xlib.XSync(_d.Handle, false);
            // Program musi odebrać klawisz, zanim to samo miejsce dostanie następny znak.
            Thread.Sleep(30);
            return true;
        }

        int FindSpareKeycode()
        {
            int count = _max - _min + 1;
            var map = Xlib.XGetKeyboardMapping(_d.Handle, (byte)_min, count, out int per);
            if (map == IntPtr.Zero) return -1;
            try
            {
                for (int i = count - 1; i >= 0; i--)
                {
                    bool empty = true;
                    for (int j = 0; j < per && empty; j++)
                        if (Marshal.ReadIntPtr(map, (i * per + j) * IntPtr.Size) != IntPtr.Zero) empty = false;
                    if (empty) return _min + i;
                }
                return -1;
            }
            finally
            {
                Xlib.XFree(map);
            }
        }

        public void Dispose()
        {
            if (!_spareUsed || _spare < 0) return;
            Thread.Sleep(30);
            Xlib.XChangeKeyboardMapping(_d.Handle, _spare, 1, new[] { IntPtr.Zero }, 1);
            Xlib.XSync(_d.Handle, false);
        }
    }
}
