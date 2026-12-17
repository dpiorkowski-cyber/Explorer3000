using System.IO;
using System.Runtime.InteropServices;

namespace Explorer3000.Services;

/// <summary>
/// Okno Explorer3000 jako „okno powłoki” w systemowej liście <c>IShellWindows</c> (jak okna Eksploratora), żeby
/// <c>SHOpenFolderAndSelectItems</c> („Pokaż w folderze” w przeglądarce, „Otwórz lokalizację pliku”) zaznaczał
/// u nas plik wskazany przez system.
/// <para>
/// Sekwencja sprawdzona na Windows 11 (testem bez okna): system szuka okna folderu przez
/// <c>IShellWindows::FindWindowSW</c>; na znalezionym obiekcie woła <c>QueryInterface(IWebBrowserApp)</c>,
/// <c>get_HWND</c> (i pokazuje to okno), <c>get_Document</c>, na dokumencie <c>IServiceProvider::QueryService
/// (SID_SFolderView, IID_IShellView)</c> i w końcu <c>IShellView::SelectItem(PIDL pliku względny wobec folderu,
/// SVSI_SELECT|SVSI_DESELECTOTHERS|SVSI_ENSUREVISIBLE|SVSI_FOCUSED)</c>. Gdy żadne okno nie pokazuje folderu,
/// system uruchamia domyślny czasownik folderu (u nas Explorer3000 z „%1”) i do 20 s czeka na <b>nową</b>
/// rejestrację okna z tym folderem (zdarzenie rejestracji - samo <c>OnNavigate</c> istniejącego wpisu nie wystarcza),
/// dlatego przy każdej zmianie folderu wpis jest rejestrowany od nowa.
/// </para>
/// <para>
/// Klasa nie zależy od WPF: dostaje uchwyt okna i wywołanie zwrotne z pełną ścieżką pliku. Wywołania od systemu
/// przychodzą na wątku RPC (nie na wątku okna) - wywołanie zwrotne trzeba przekazać do dispatchera.
/// Żaden błąd COM nie wychodzi na zewnątrz: trafia do <see cref="Error"/>.
/// </para>
/// </summary>
public sealed class ShellWindowRegistration : IDisposable
{
    const int SWC_BROWSER = 1;
    const int SWFO_NEEDDISPATCH = 1;

    static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");

    readonly IntPtr _hwnd;
    readonly Action<string, bool> _select;
    readonly Browser _browser;
    IShellWindows? _windows;
    int _cookie;
    /// <summary>Dodatkowe wpisy tego samego okna: inne postacie PIDL folderu (np. Pobrane jako znany folder).</summary>
    readonly List<int> _extraCookies = new();
    string? _folder;
    bool _disposed;

    /// <summary>Błędy COM (np. Eksplorator uruchomiony ponownie) - do dziennika; rejestracja próbuje znów przy następnej zmianie.</summary>
    public Action<Exception, string>? Error { get; set; }

    /// <summary>Śledzenie wywołań od systemu (tylko do testów i diagnostyki).</summary>
    public static Action<string>? Trace { get; set; }

    /// <param name="hwnd">Okno najwyższego poziomu (może być ukryte).</param>
    /// <param name="select">Ścieżka pliku do zaznaczenia; drugi argument: <c>true</c> = dodaj do zaznaczenia, <c>false</c> = zaznacz tylko ten.</param>
    public ShellWindowRegistration(IntPtr hwnd, Action<string, bool> select)
    {
        _hwnd = hwnd;
        _select = select;
        _browser = new Browser(this);
    }

    /// <summary>Folder zarejestrowany teraz w systemie (null = brak rejestracji).</summary>
    public string? Folder => _cookie != 0 ? _folder : null;

    /// <summary>
    /// Ustawia folder okna: rejestracja od nowa przy zmianie folderu albo wyrejestrowanie (null). Wołać z wątku,
    /// który utworzył okno. Zwraca true, gdy folder jest zarejestrowany.
    /// </summary>
    public bool Update(string? folder, bool force = false)
    {
        if (_disposed) return false;
        if (string.IsNullOrEmpty(folder))
        {
            Revoke();
            return false;
        }
        if (!force && _cookie != 0 && string.Equals(_folder, folder, StringComparison.OrdinalIgnoreCase)) return true;

        var pidl = ParsePidl(folder);
        if (pidl == null)
        {
            Revoke();
            return false;
        }
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                Register(folder, pidl);
                return true;
            }
            catch (Exception ex)
            {
                // Najczęściej Eksplorator (serwer listy okien) uruchomił się ponownie: zacznij od nowa.
                ReleaseWindows();
                if (attempt == 1) Error?.Invoke(ex, "IShellWindows.Register");
            }
        }
        return false;
    }

    void Register(string folder, byte[] pidl)
    {
        _windows ??= (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellWindows, throwOnError: true)!)!;
        Revoke();
        // Jak Eksplorator: najpierw „okno w drodze” (wątek + folder), potem rejestracja tego okna (ten sam numer).
        object loc = pidl, root = null!;
        Check(_windows.RegisterPending(GetCurrentThreadId(), ref loc, ref root, SWC_BROWSER, out var pending), "RegisterPending");
        int cookie;
        try
        {
            Check(_windows.Register(_browser, (int)_hwnd.ToInt64(), SWC_BROWSER, out cookie), "Register");
        }
        catch
        {
            try { _windows.Revoke(pending); } catch { }
            throw;
        }
        if (cookie != pending)
        {
            // Register nie powiązał się z RegisterPending: folder podajemy jeszcze raz, a wpis „w drodze” usuwamy.
            try { _windows.Revoke(pending); } catch { }
            _cookie = cookie;
            Check(_windows.OnNavigate(cookie, ref loc), "OnNavigate");
        }
        _cookie = cookie;
        _folder = folder;
        _browser.FolderPidl = pidl;
        Trace?.Invoke($"registered {folder} (cookie {_cookie})");

        // Ten sam folder może mieć inną postać PIDL, której system nie uznaje za równą (ILIsEqual): Pobrane ze ścieżki
        // to „Ten komputer\Pobrane” ({088E3905…}), a jako znany folder - FOLDERID_Downloads. Przeglądarki (Vivaldi,
        // Chrome) podają tę drugą; bez osobnego wpisu system nie znajduje okna i po 20 s się poddaje.
        foreach (var alt in AlternatePidls(folder, pidl))
        {
            object altLoc = alt, altRoot = null!;
            try
            {
                // Jak wpis główny: folder znany od razu przy rejestracji (na to czeka system po uruchomieniu programu).
                Check(_windows.RegisterPending(GetCurrentThreadId(), ref altLoc, ref altRoot, SWC_BROWSER, out var altPending), "RegisterPending");
                int extra;
                try
                {
                    Check(_windows.Register(_browser, (int)_hwnd.ToInt64(), SWC_BROWSER, out extra), "Register");
                }
                catch
                {
                    try { _windows.Revoke(altPending); } catch { }
                    throw;
                }
                _extraCookies.Add(extra);
                if (extra != altPending)
                {
                    try { _windows.Revoke(altPending); } catch { }
                    Check(_windows.OnNavigate(extra, ref altLoc), "OnNavigate");
                }
                Trace?.Invoke($"registered alt (cookie {extra}, pending {altPending})");
            }
            catch (Exception ex)
            {
                Trace?.Invoke("alt: " + ex.Message);
            }
        }
    }

    /// <summary>Znane foldery (FOLDERID_*), które mają drugą postać PIDL obok tej ze ścieżki.</summary>
    static readonly Guid[] KnownFolders =
    {
        new("374DE290-123F-4565-9164-39C4925E467B"), // Downloads
        new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), // Documents
        new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), // Desktop
        new("33E28130-4E1E-4676-835A-98395C3BC3BB"), // Pictures
        new("4BD8D571-6D19-48D3-BE97-422220080E43"), // Music
        new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), // Videos
        new("5E6C858F-0E22-4760-9AFE-EA3317B67173"), // Profile
        new("A52BBA46-E9E1-435F-B3D9-28DAA648C0F6"), // OneDrive
        new("DFDF76A2-C82A-4D63-906A-5644AC457385"), // Public
    };

    /// <summary>Inne postacie PIDL tego folderu (znany folder), różne od <paramref name="main"/>.</summary>
    static List<byte[]> AlternatePidls(string folder, byte[] main)
    {
        var list = new List<byte[]>();
        // Ścieżka przez „Ten komputer\C:\…” (IShellFolder::ParseDisplayName pulpitu, ILCreateFromPath) - tak buduje
        // folder Chromium (Chrome, Vivaldi, Edge); dla folderów profilu różni się od SHParseDisplayName.
        var il = ILCreateFromPathW(folder);
        if (il != IntPtr.Zero)
        {
            try
            {
                var bytes = new byte[ILGetSize(il)];
                Marshal.Copy(il, bytes, 0, bytes.Length);
                if (!bytes.AsSpan().SequenceEqual(main)) list.Add(bytes);
            }
            finally { ILFree(il); }
        }
        foreach (var id in KnownFolders)
        {
            var g = id;
            if (SHGetKnownFolderPath(ref g, 0, IntPtr.Zero, out var pathPtr) != 0) continue;
            string? path;
            try { path = Marshal.PtrToStringUni(pathPtr); }
            finally { Marshal.FreeCoTaskMem(pathPtr); }
            if (path == null || !string.Equals(path.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
            if (SHGetKnownFolderIDList(ref g, 0, IntPtr.Zero, out var p) != 0 || p == IntPtr.Zero) continue;
            try
            {
                var bytes = new byte[ILGetSize(p)];
                Marshal.Copy(p, bytes, 0, bytes.Length);
                if (!bytes.AsSpan().SequenceEqual(main) && !list.Any(b => b.AsSpan().SequenceEqual(bytes))) list.Add(bytes);
            }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        return list;
    }

    void Revoke()
    {
        if (_windows != null)
        {
            foreach (var c in _extraCookies.Prepend(_cookie).Where(c => c != 0))
            {
                try { _windows.Revoke(c); }
                catch (Exception ex) { Trace?.Invoke("Revoke: " + ex.Message); }
            }
        }
        _extraCookies.Clear();
        _cookie = 0;
        _folder = null;
        _browser.FolderPidl = null;
    }

    void ReleaseWindows()
    {
        _cookie = 0;
        _extraCookies.Clear();
        _folder = null;
        if (_windows != null)
        {
            try { Marshal.ReleaseComObject(_windows); } catch { }
            _windows = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Revoke();
        ReleaseWindows();
        _disposed = true;
    }

    static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException(what, hr);
    }

    /// <summary>Wywołanie od systemu: element (PIDL względny wobec folderu okna) do zaznaczenia.</summary>
    void OnSelectItem(IntPtr pidlItem, uint flags)
    {
        const uint SVSI_SELECT = 0x1, SVSI_DESELECTOTHERS = 0x4;
        var folderPidl = _browser.FolderPidl;
        Trace?.Invoke($"SelectItem flags=0x{flags:X}");
        if (pidlItem == IntPtr.Zero || folderPidl == null || (flags & SVSI_SELECT) == 0) return;
        var path = ChildPath(folderPidl, pidlItem);
        Trace?.Invoke("SelectItem -> " + (path ?? "?"));
        if (path == null) return;
        try { _select(path, (flags & SVSI_DESELECTOTHERS) == 0); }
        catch (Exception ex) { Error?.Invoke(ex, "IShellView.SelectItem"); }
    }

    // =====================================================================
    // PIDL
    // =====================================================================

    static byte[]? ParsePidl(string path)
    {
        if (SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) < 0 || pidl == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[ILGetSize(pidl)];
            Marshal.Copy(pidl, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    /// <summary>Ścieżka elementu: folder + PIDL względny (jeden poziom); gdy to nie plik w folderze - PIDL jako pełny.</summary>
    static string? ChildPath(byte[] folderPidl, IntPtr child)
    {
        var folder = Marshal.AllocCoTaskMem(folderPidl.Length);
        try
        {
            Marshal.Copy(folderPidl, 0, folder, folderPidl.Length);
            var full = ILCombine(folder, child);
            if (full != IntPtr.Zero)
            {
                try
                {
                    if (PathOf(full) is { } p && (File.Exists(p) || Directory.Exists(p))) return p;
                }
                finally { Marshal.FreeCoTaskMem(full); }
            }
            return PathOf(child) is { } abs && Path.IsPathFullyQualified(abs) && (File.Exists(abs) || Directory.Exists(abs)) ? abs : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(folder);
        }
    }

    static string? PathOf(IntPtr pidl)
    {
        const int SIGDN_FILESYSPATH = unchecked((int)0x80058000);
        if (SHGetNameFromIDList(pidl, SIGDN_FILESYSPATH, out var psz) < 0 || psz == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(psz); }
        finally { Marshal.FreeCoTaskMem(psz); }
    }

    // =====================================================================
    // Obiekty COM widziane przez system: przeglądarka (IDispatch + IServiceProvider + IShellBrowser) i widok
    // =====================================================================

    static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    static readonly Guid IID_IShellView = new("000214E3-0000-0000-C000-000000000046");
    static readonly Guid IID_IDispatch = new("00020400-0000-0000-C000-000000000046");

    static string Name(Guid g) =>
        g == SID_STopLevelBrowser ? "SID_STopLevelBrowser" :
        g == IID_IShellBrowser ? "IShellBrowser" :
        g == IID_IShellView ? "IShellView" : g.ToString("B");

    /// <summary>Pytania COM o interfejsy do marshalingu i .NET (IMarshal, IAgileObject itd.) - pomijane w śledzeniu.</summary>
    static bool IsPlumbing(Guid iid)
    {
        var s = iid.ToString();
        return s.EndsWith("-0000-0000-c000-000000000046", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("000214e", StringComparison.OrdinalIgnoreCase)
               || s is "94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90" or "334d391f-0e79-3b15-c9ff-eac65dd07c42" or "2132b005-c604-4354-85bd-8f2e24181b0c"
                   or "ecc8691b-c1db-4dc0-855e-65f6c551af49" or "77dd1250-139c-2bc3-bd95-900aced61be5" or "bfd60505-5a1f-4e41-88ba-a6fb07202da9"
                   or "03fb5c57-d534-45f5-a1f4-d39556983875" or "2c258ae7-50dc-49ff-9d1d-2ecb9a52cdd7" or "4c1e39e1-e3e3-4296-aa86-ec938d896e92";
    }

    /// <summary>Zwraca wskaźnik interfejsu <paramref name="iid"/> obiektu zarządzanego (QueryInterface przez CCW).</summary>
    static int QueryFor(object target, Guid iid, out IntPtr ppv)
    {
        ppv = IntPtr.Zero;
        var unk = Marshal.GetIUnknownForObject(target);
        try { return Marshal.QueryInterface(unk, ref iid, out ppv); }
        finally { Marshal.Release(unk); }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class Browser : IOleServiceProvider, IShellBrowser, IWebBrowserApp, ICustomQueryInterface
    {
        static int NotImpl(string what) { Trace?.Invoke("IWebBrowserApp." + what); return E_NOTIMPL; }
        static int NotImpl<T>(string what, out T value) { value = default!; return NotImpl(what); }

        int IWebBrowserApp.GoBack() => NotImpl("GoBack");
        int IWebBrowserApp.GoForward() => NotImpl("GoForward");
        int IWebBrowserApp.GoHome() => NotImpl("GoHome");
        int IWebBrowserApp.GoSearch() => NotImpl("GoSearch");
        int IWebBrowserApp.Navigate(IntPtr url, IntPtr flags, IntPtr target, IntPtr post, IntPtr headers) => NotImpl("Navigate");
        int IWebBrowserApp.Refresh() => NotImpl("Refresh");
        int IWebBrowserApp.Refresh2(IntPtr level) => NotImpl("Refresh2");
        int IWebBrowserApp.Stop() => NotImpl("Stop");
        int IWebBrowserApp.get_Application(out IntPtr v) => NotImpl("get_Application", out v);
        int IWebBrowserApp.get_Parent(out IntPtr v) => NotImpl("get_Parent", out v);
        int IWebBrowserApp.get_Container(out IntPtr v) => NotImpl("get_Container", out v);
        int IWebBrowserApp.get_Document(out IntPtr v) { Trace?.Invoke("IWebBrowserApp.get_Document"); return QueryFor(_view, IID_IDispatch, out v); }
        int IWebBrowserApp.get_TopLevelContainer(out short v) => NotImpl("get_TopLevelContainer", out v);
        int IWebBrowserApp.get_Type(out IntPtr v) => NotImpl("get_Type", out v);
        int IWebBrowserApp.get_Left(out int v) => NotImpl("get_Left", out v);
        int IWebBrowserApp.put_Left(int v) => NotImpl("put_Left");
        int IWebBrowserApp.get_Top(out int v) => NotImpl("get_Top", out v);
        int IWebBrowserApp.put_Top(int v) => NotImpl("put_Top");
        int IWebBrowserApp.get_Width(out int v) => NotImpl("get_Width", out v);
        int IWebBrowserApp.put_Width(int v) => NotImpl("put_Width");
        int IWebBrowserApp.get_Height(out int v) => NotImpl("get_Height", out v);
        int IWebBrowserApp.put_Height(int v) => NotImpl("put_Height");
        int IWebBrowserApp.get_LocationName(out IntPtr v) => Bstr(LocationName, out v);
        int IWebBrowserApp.get_LocationURL(out IntPtr v) => Bstr(LocationURL, out v);
        int IWebBrowserApp.get_Busy(out short v) { v = 0; return 0; }
        int IWebBrowserApp.Quit() => NotImpl("Quit");
        int IWebBrowserApp.ClientToWindow(IntPtr cx, IntPtr cy) => NotImpl("ClientToWindow");
        int IWebBrowserApp.PutProperty(IntPtr name, object value) => NotImpl("PutProperty");
        int IWebBrowserApp.GetProperty(IntPtr name, IntPtr value) => NotImpl("GetProperty");
        int IWebBrowserApp.get_Name(out IntPtr v) => Bstr(Name, out v);
        int IWebBrowserApp.get_HWND(out IntPtr v) { Trace?.Invoke("IWebBrowserApp.get_HWND"); v = _owner._hwnd; return 0; }
        int IWebBrowserApp.get_FullName(out IntPtr v) => Bstr(FullName, out v);
        int IWebBrowserApp.get_Path(out IntPtr v) => Bstr(AppContext.BaseDirectory, out v);
        int IWebBrowserApp.get_Visible(out short v) { v = Visible ? (short)-1 : (short)0; return 0; }
        int IWebBrowserApp.put_Visible(short v) => NotImpl("put_Visible");
        int IWebBrowserApp.get_StatusBar(out short v) => NotImpl("get_StatusBar", out v);
        int IWebBrowserApp.put_StatusBar(short v) => NotImpl("put_StatusBar");
        int IWebBrowserApp.get_StatusText(out IntPtr v) => NotImpl("get_StatusText", out v);
        int IWebBrowserApp.put_StatusText(IntPtr v) => NotImpl("put_StatusText");
        int IWebBrowserApp.get_ToolBar(out int v) => NotImpl("get_ToolBar", out v);
        int IWebBrowserApp.put_ToolBar(int v) => NotImpl("put_ToolBar");
        int IWebBrowserApp.get_MenuBar(out short v) => NotImpl("get_MenuBar", out v);
        int IWebBrowserApp.put_MenuBar(short v) => NotImpl("put_MenuBar");
        int IWebBrowserApp.get_FullScreen(out short v) => NotImpl("get_FullScreen", out v);
        int IWebBrowserApp.put_FullScreen(short v) => NotImpl("put_FullScreen");

        // Właściwości widoczne też przez IDispatch po nazwie (skrypty: Shell.Application.Windows()).
        public string LocationName => _owner._folder is { } f ? (Path.GetFileName(f.TrimEnd('\\')) is { Length: > 0 } n ? n : f) : "";
        public string LocationURL => _owner._folder is { } f ? new Uri(f).AbsoluteUri : "";
        public long HWND => _owner._hwnd.ToInt64();
        public bool Visible => IsWindowVisible(_owner._hwnd);
        public string Name => "Explorer3000";
        public string FullName => Environment.ProcessPath ?? "";

        static int Bstr(string s, out IntPtr v)
        {
            v = Marshal.StringToBSTR(s);
            return 0;
        }

        readonly ShellWindowRegistration _owner;
        readonly View _view;
        internal volatile byte[]? FolderPidl;

        internal Browser(ShellWindowRegistration owner)
        {
            _owner = owner;
            _view = new View(owner);
        }

        CustomQueryInterfaceResult ICustomQueryInterface.GetInterface(ref Guid iid, out IntPtr ppv)
        {
            if (Trace != null && !IsPlumbing(iid)) Trace("Browser.QI " + Name(iid));
            ppv = IntPtr.Zero;
            return CustomQueryInterfaceResult.NotHandled;
        }

        int IOleServiceProvider.QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject)
        {
            Trace?.Invoke($"QueryService {Name(guidService)} / {Name(riid)}");
            ppvObject = IntPtr.Zero;
            if (guidService == SID_STopLevelBrowser || guidService == IID_IShellBrowser)
                return QueryFor(this, riid, out ppvObject);
            if (guidService == IID_IShellView)
                return QueryFor(_view, riid, out ppvObject);
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        int IShellBrowser.GetWindow(out IntPtr phwnd) { phwnd = _owner._hwnd; return 0; }
        int IShellBrowser.ContextSensitiveHelp(int fEnterMode) => E_NOTIMPL;
        int IShellBrowser.InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths) => E_NOTIMPL;
        int IShellBrowser.SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject) => E_NOTIMPL;
        int IShellBrowser.RemoveMenusSB(IntPtr hmenuShared) => E_NOTIMPL;
        int IShellBrowser.SetStatusTextSB(IntPtr pszStatusText) => E_NOTIMPL;
        int IShellBrowser.EnableModelessSB(int fEnable) => E_NOTIMPL;
        int IShellBrowser.TranslateAcceleratorSB(IntPtr pmsg, ushort wID) => E_NOTIMPL;
        int IShellBrowser.BrowseObject(IntPtr pidl, uint wFlags) { Trace?.Invoke("BrowseObject"); return E_NOTIMPL; }
        int IShellBrowser.GetViewStateStream(uint grfMode, out IntPtr ppStrm) { ppStrm = IntPtr.Zero; return E_NOTIMPL; }
        int IShellBrowser.GetControlWindow(uint id, out IntPtr phwnd) { phwnd = IntPtr.Zero; return E_NOTIMPL; }
        int IShellBrowser.SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret) { pret = IntPtr.Zero; return E_NOTIMPL; }

        int IShellBrowser.QueryActiveShellView(out IntPtr ppshv)
        {
            Trace?.Invoke("QueryActiveShellView");
            return QueryFor(_view, IID_IShellView, out ppshv);
        }

        int IShellBrowser.OnViewWindowActive(IntPtr pshv) => E_NOTIMPL;
        int IShellBrowser.SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags) => E_NOTIMPL;
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class View : IShellView, IOleServiceProvider, ICustomQueryInterface
    {
        readonly ShellWindowRegistration _owner;
        internal View(ShellWindowRegistration owner) => _owner = owner;

        int IOleServiceProvider.QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject)
        {
            Trace?.Invoke($"View.QueryService {Name(guidService)} / {Name(riid)}");
            ppvObject = IntPtr.Zero;
            if (guidService == SID_STopLevelBrowser || guidService == IID_IShellBrowser)
                return QueryFor(_owner._browser, riid, out ppvObject);
            return QueryFor(this, riid, out ppvObject);
        }

        CustomQueryInterfaceResult ICustomQueryInterface.GetInterface(ref Guid iid, out IntPtr ppv)
        {
            if (Trace != null && !IsPlumbing(iid)) Trace("View.QI " + Name(iid));
            ppv = IntPtr.Zero;
            return CustomQueryInterfaceResult.NotHandled;
        }

        int IShellView.GetWindow(out IntPtr phwnd) { phwnd = _owner._hwnd; return 0; }
        int IShellView.ContextSensitiveHelp(int fEnterMode) => E_NOTIMPL;
        int IShellView.TranslateAccelerator(IntPtr pmsg) => 1; // S_FALSE
        int IShellView.EnableModeless(int fEnable) => E_NOTIMPL;
        int IShellView.UIActivate(uint uState) { Trace?.Invoke($"UIActivate {uState}"); return 0; }
        int IShellView.Refresh() => 0;
        int IShellView.CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psbOwner, IntPtr prcView, out IntPtr phWnd) { phWnd = IntPtr.Zero; return E_NOTIMPL; }
        int IShellView.DestroyViewWindow() => E_NOTIMPL;

        int IShellView.GetCurrentInfo(IntPtr pfs)
        {
            Trace?.Invoke("GetCurrentInfo");
            if (pfs == IntPtr.Zero) return E_POINTER;
            Marshal.WriteInt32(pfs, 0, 4); // FOLDERSETTINGS.ViewMode = FVM_DETAILS
            Marshal.WriteInt32(pfs, 4, 0); // fFlags
            return 0;
        }

        int IShellView.AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam) => E_NOTIMPL;
        int IShellView.SaveViewState() => 0;

        int IShellView.SelectItem(IntPtr pidlItem, uint uFlags)
        {
            _owner.OnSelectItem(pidlItem, uFlags);
            return 0;
        }

        int IShellView.GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv) { ppv = IntPtr.Zero; return E_NOTIMPL; }
    }

    const int E_NOTIMPL = unchecked((int)0x80004001);
    const int E_POINTER = unchecked((int)0x80004003);

    // =====================================================================
    // Interfejsy i funkcje systemowe
    // =====================================================================

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IShellWindows
    {
        [PreserveSig] int get_Count(out int count);
        [PreserveSig] int Item(object index, [MarshalAs(UnmanagedType.IDispatch)] out object? folder);
        [PreserveSig] int _NewEnum([MarshalAs(UnmanagedType.IUnknown)] out object ppunk);
        [PreserveSig] int Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int plCookie);
        [PreserveSig] int RegisterPending(int lThreadId, ref object pvarloc, ref object pvarlocRoot, int swClass, out int plCookie);
        [PreserveSig] int Revoke(int lCookie);
        [PreserveSig] int OnNavigate(int lCookie, ref object pvarLoc);
        [PreserveSig] int OnActivated(int lCookie, [MarshalAs(UnmanagedType.VariantBool)] bool fActive);
        [PreserveSig] int FindWindowSW(ref object pvarLoc, ref object pvarLocRoot, int swClass, out int phwnd, int swfwOptions, [MarshalAs(UnmanagedType.IDispatch)] out object? ppdispOut);
        [PreserveSig] int OnCreated(int lCookie, [MarshalAs(UnmanagedType.IUnknown)] object punk);
        [PreserveSig] int ProcessAttachDetach([MarshalAs(UnmanagedType.VariantBool)] bool fAttach);
    }

    /// <summary>Do testów: czy system znajduje okno dla folderu (<c>FindWindowSW</c>) - zwraca uchwyt albo 0.</summary>
    public static IntPtr FindWindowFor(string folder)
    {
        var pidl = ParsePidl(folder);
        if (pidl == null) return IntPtr.Zero;
        var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_ShellWindows, throwOnError: true)!)!;
        try
        {
            object loc = pidl, root = null!;
            int hr = windows.FindWindowSW(ref loc, ref root, SWC_BROWSER, out var hwnd, SWFO_NEEDDISPATCH, out var disp);
            if (disp != null && Marshal.IsComObject(disp)) Marshal.ReleaseComObject(disp);
            return hr == 0 ? new IntPtr(hwnd) : IntPtr.Zero;
        }
        finally
        {
            Marshal.ReleaseComObject(windows);
        }
    }

    /// <summary>IWebBrowserApp (exdisp.idl): IWebBrowser + metody okna. Kolejność metod = kolejność w tablicy wirtualnej.</summary>
    [ComImport, Guid("0002DF05-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IWebBrowserApp
    {
        [PreserveSig] int GoBack();
        [PreserveSig] int GoForward();
        [PreserveSig] int GoHome();
        [PreserveSig] int GoSearch();
        [PreserveSig] int Navigate(IntPtr url, IntPtr flags, IntPtr target, IntPtr post, IntPtr headers);
        [PreserveSig] int Refresh();
        [PreserveSig] int Refresh2(IntPtr level);
        [PreserveSig] int Stop();
        [PreserveSig] int get_Application(out IntPtr v);
        [PreserveSig] int get_Parent(out IntPtr v);
        [PreserveSig] int get_Container(out IntPtr v);
        [PreserveSig] int get_Document(out IntPtr v);
        [PreserveSig] int get_TopLevelContainer(out short v);
        [PreserveSig] int get_Type(out IntPtr v);
        [PreserveSig] int get_Left(out int v);
        [PreserveSig] int put_Left(int v);
        [PreserveSig] int get_Top(out int v);
        [PreserveSig] int put_Top(int v);
        [PreserveSig] int get_Width(out int v);
        [PreserveSig] int put_Width(int v);
        [PreserveSig] int get_Height(out int v);
        [PreserveSig] int put_Height(int v);
        [PreserveSig] int get_LocationName(out IntPtr v);
        [PreserveSig] int get_LocationURL(out IntPtr v);
        [PreserveSig] int get_Busy(out short v);
        [PreserveSig] int Quit();
        [PreserveSig] int ClientToWindow(IntPtr cx, IntPtr cy);
        [PreserveSig] int PutProperty(IntPtr name, object value);
        [PreserveSig] int GetProperty(IntPtr name, IntPtr value);
        [PreserveSig] int get_Name(out IntPtr v);
        [PreserveSig] int get_HWND(out IntPtr v);
        [PreserveSig] int get_FullName(out IntPtr v);
        [PreserveSig] int get_Path(out IntPtr v);
        [PreserveSig] int get_Visible(out short v);
        [PreserveSig] int put_Visible(short v);
        [PreserveSig] int get_StatusBar(out short v);
        [PreserveSig] int put_StatusBar(short v);
        [PreserveSig] int get_StatusText(out IntPtr v);
        [PreserveSig] int put_StatusText(IntPtr v);
        [PreserveSig] int get_ToolBar(out int v);
        [PreserveSig] int put_ToolBar(int v);
        [PreserveSig] int get_MenuBar(out short v);
        [PreserveSig] int put_MenuBar(short v);
        [PreserveSig] int get_FullScreen(out short v);
        [PreserveSig] int put_FullScreen(short v);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IOleServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        [PreserveSig] int GetWindow(out IntPtr phwnd);
        [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
        [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
        [PreserveSig] int SetStatusTextSB(IntPtr pszStatusText);
        [PreserveSig] int EnableModelessSB(int fEnable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
        [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
        [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
        [PreserveSig] int QueryActiveShellView(out IntPtr ppshv);
        [PreserveSig] int OnViewWindowActive(IntPtr pshv);
        [PreserveSig] int SetToolbarItems(IntPtr lpButtons, uint nButtons, uint uFlags);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        [PreserveSig] int GetWindow(out IntPtr phwnd);
        [PreserveSig] int ContextSensitiveHelp(int fEnterMode);
        [PreserveSig] int TranslateAccelerator(IntPtr pmsg);
        [PreserveSig] int EnableModeless(int fEnable);
        [PreserveSig] int UIActivate(uint uState);
        [PreserveSig] int Refresh();
        [PreserveSig] int CreateViewWindow(IntPtr psvPrevious, IntPtr pfs, IntPtr psbOwner, IntPtr prcView, out IntPtr phWnd);
        [PreserveSig] int DestroyViewWindow();
        [PreserveSig] int GetCurrentInfo(IntPtr pfs);
        [PreserveSig] int AddPropertySheetPages(uint dwReserved, IntPtr pfn, IntPtr lparam);
        [PreserveSig] int SaveViewState();
        [PreserveSig] int SelectItem(IntPtr pidlItem, uint uFlags);
        [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, out IntPtr ppv);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    static extern uint ILGetSize(IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr ILCreateFromPathW(string path);

    [DllImport("shell32.dll")]
    static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderIDList(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppidl);

    [DllImport("shell32.dll")]
    static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    static extern int SHGetNameFromIDList(IntPtr pidl, int sigdnName, out IntPtr ppszName);

    [DllImport("kernel32.dll")]
    static extern int GetCurrentThreadId();

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);
}
