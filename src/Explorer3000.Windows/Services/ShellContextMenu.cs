using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Explorer3000.Controls;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Na czym wywołano menu: zaznaczone elementy albo puste miejsce w folderze.</summary>
public sealed class MenuTarget
{
    public required FilePane Pane { get; init; }
    public required List<FileItem> Items { get; init; }
    public required string Folder { get; init; }
    public bool IsThisPc { get; init; }

    public bool IsBackground => Items.Count == 0;
    public bool AllFiles => Items.Count > 0 && Items.All(i => !i.IsDirectory);
    public bool AllFolders => Items.Count > 0 && Items.All(i => i.IsDirectory);
    public FileItem? Single => Items.Count == 1 ? Items[0] : null;
    public List<string> Paths => Items.Select(i => i.FullPath).ToList();

    /// <summary>Folder, którego dotyczy akcja "na folderze": zaznaczony folder albo bieżący.</summary>
    public string? FolderTarget =>
        Single is { IsDirectory: true } d ? d.FullPath
        : IsBackground && !IsThisPc ? Folder
        : null;
}

/// <summary>
/// Menu kontekstowe: nasze akcje + wybrane pozycje z natywnego menu Windows + własne akcje
/// + "Wszystkie opcje Windows". Wszystko w jednym natywnym menu Win32.
/// </summary>
public static class ShellContextMenu
{
    const uint NativeFirst = 0x8000;
    const uint NativeLast = 0xEFFF;

    static IContextMenu? _cm;
    static IContextMenu2? _cm2;
    static IContextMenu3? _cm3;
    static bool _tracking;

    /// <summary>Przekazywanie komunikatów do podmenu powłoki ("Wyślij do", "Nowy"...). Wywoływane z WndProc okna.</summary>
    public static bool HandleMenuMessage(int msg, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (!_tracking) return false;
        if (msg is not (ShellNative.WM_INITMENUPOPUP or ShellNative.WM_DRAWITEM or ShellNative.WM_MEASUREITEM or ShellNative.WM_MENUCHAR))
            return false;
        try
        {
            if (_cm3 != null)
                return _cm3.HandleMenuMsg2((uint)msg, wParam, lParam, out result) >= 0;
            if (_cm2 != null)
                return _cm2.HandleMenuMsg((uint)msg, wParam, lParam) >= 0;
        }
        catch { }
        return false;
    }

    public static void Show(Window owner, MenuTarget t)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        var cfg = App.Config.Menu;
        var actions = new Dictionary<int, Action>();
        int nextId = 1;
        var pidls = new List<IntPtr>();

        IntPtr menu = ShellNative.CreatePopupMenu();
        IntPtr analyst = ShellNative.CreatePopupMenu();
        IntPtr native = IntPtr.Zero;
        bool analystAttached = false, nativeAttached = false;

        try
        {
            // --- natywne menu Windows
            try
            {
                var cm = t.Items.Count > 0
                    ? ItemsMenu(t.Paths, hwnd, pidls)
                    : t.IsThisPc ? null : BackgroundMenu(t.Folder, hwnd, pidls);
                if (cm != null)
                {
                    native = ShellNative.CreatePopupMenu();
                    uint flags = ShellNative.CMF_NORMAL | ShellNative.CMF_EXPLORE;
                    if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) flags |= ShellNative.CMF_EXTENDEDVERBS;
                    if (cm.QueryContextMenu(native, 0, NativeFirst, NativeLast, flags) < 0)
                    {
                        ShellNative.DestroyMenu(native);
                        native = IntPtr.Zero;
                        Marshal.ReleaseComObject(cm);
                    }
                    else
                    {
                        _cm = cm;
                        _cm2 = cm as IContextMenu2;
                        _cm3 = cm as IContextMenu3;
                    }
                }
            }
            catch
            {
                native = IntPtr.Zero;
            }

            void AddItem(IntPtr target, string label, Action action, bool enabled = true)
            {
                int id = nextId++;
                actions[id] = action;
                ShellNative.AppendMenu(target, ShellNative.MF_STRING | (enabled ? 0 : ShellNative.MF_GRAYED), (UIntPtr)(uint)id, label);
            }

            bool AddEntryAction(IntPtr target, MenuEntry e)
            {
                switch (e.Kind)
                {
                    case MenuEntryKind.Builtin:
                    {
                        var r = MenuActions.Builtin(e.Id, t);
                        if (r == null) return false;
                        AddItem(target, r.Value.Label, r.Value.Run, r.Value.Enabled);
                        return true;
                    }
                    case MenuEntryKind.Extra:
                    {
                        var r = MenuActions.Extra(e.Id, t, owner);
                        if (r == null) return false;
                        AddItem(target, r.Value.Label, r.Value.Run);
                        return true;
                    }
                    case MenuEntryKind.Custom:
                    {
                        var action = cfg.CustomActions.FirstOrDefault(c => c.Id == e.Id);
                        if (action == null || !MenuActions.CustomApplies(action, t)) return false;
                        AddItem(target, action.Name, () => MenuActions.RunCustom(action, t, owner));
                        return true;
                    }
                }
                return false;
            }

            // --- podmenu analityka
            foreach (var e in cfg.Entries.Where(e => e.Enabled && e.InAnalystSubmenu && e.Kind is MenuEntryKind.Extra or MenuEntryKind.Custom))
                AddEntryAction(analyst, e);

            // --- główne menu w kolejności z konfiguracji
            foreach (var e in cfg.Entries.Where(e => e.Enabled))
            {
                switch (e.Kind)
                {
                    case MenuEntryKind.Separator:
                        ShellNative.AppendMenu(menu, ShellNative.MF_SEPARATOR, UIntPtr.Zero, null);
                        break;

                    case MenuEntryKind.Builtin:
                        AddEntryAction(menu, e);
                        break;

                    case MenuEntryKind.Extra:
                    case MenuEntryKind.Custom:
                        if (!e.InAnalystSubmenu) AddEntryAction(menu, e);
                        break;

                    case MenuEntryKind.Windows:
                        if (native != IntPtr.Zero)
                        {
                            int pos = FindByLabel(native, e.Id);
                            if (pos >= 0)
                            {
                                var (info, text) = ShellNative.ReadItem(native, pos);
                                ShellNative.AppendCopy(menu, info, text);
                                ShellNative.RemoveMenu(native, (uint)pos, ShellNative.MF_BYPOSITION);
                            }
                        }
                        break;

                    case MenuEntryKind.AnalystGroup:
                        if (!analystAttached && ShellNative.GetMenuItemCount(analyst) > 0)
                        {
                            ShellNative.AppendMenu(menu, ShellNative.MF_POPUP, unchecked((UIntPtr)(ulong)(long)analyst), L.T("Akcje analityka"));
                            analystAttached = true;
                        }
                        break;

                    case MenuEntryKind.WindowsAll:
                        if (native != IntPtr.Zero && !nativeAttached)
                        {
                            ShellNative.CleanSeparators(native);
                            if (ShellNative.GetMenuItemCount(native) > 0)
                            {
                                ShellNative.AppendMenu(menu, ShellNative.MF_POPUP, unchecked((UIntPtr)(ulong)(long)native), L.T("Wszystkie opcje Windows"));
                                nativeAttached = true;
                            }
                        }
                        break;
                }
            }

            ShellNative.AppendMenu(menu, ShellNative.MF_SEPARATOR, UIntPtr.Zero, null);
            AddItem(menu, L.T("Dostosuj to menu…"), () => MenuActions.OpenMenuEditor(owner));
            ShellNative.CleanSeparators(menu);

            // --- pokaż
            ShellNative.SetMenuDarkMode(ThemeService.IsDark);
            ShellNative.GetCursorPos(out var pt);
            ShellNative.SetForegroundWindow(hwnd);
            _tracking = true;
            int cmd;
            try
            {
                cmd = ShellNative.TrackPopupMenuEx(menu, ShellNative.TPM_RETURNCMD | ShellNative.TPM_RIGHTBUTTON, pt.X, pt.Y, hwnd, IntPtr.Zero);
            }
            finally
            {
                _tracking = false;
            }
            if (cmd <= 0) return;

            if (cmd >= NativeFirst && _cm != null)
            {
                string? restLabel = nativeAttached ? TopLabelContaining(native, (uint)cmd) : null;
                uint offset = (uint)cmd - NativeFirst;
                string verb = GetVerb(_cm, offset);
                // „Nowy → …” (dokument tekstowy, folder): po utworzeniu od razu wpisywanie nazwy, jak w Eksploratorze.
                var top = TopLabelContaining(menu, (uint)cmd) ?? (native != IntPtr.Zero ? TopLabelContaining(native, (uint)cmd) : null);
                bool fromNew = !t.IsThisPc && top is not null &&
                               (top.Equals("Nowy", StringComparison.CurrentCultureIgnoreCase) || top.Equals("New", StringComparison.OrdinalIgnoreCase)); // i18n: bez tłumaczenia (etykieta z natywnego menu Windows)
                var before = fromNew ? FilePane.Snapshot(t.Pane.State.CurrentPath) : null;
                if (!MenuActions.HandleNativeVerb(verb, t))
                    InvokeNative(_cm, offset, hwnd, t, pt);
                if (before != null) t.Pane.RenameNewItem(before);
                if (restLabel != null) MenuActions.RecordWindowsUsage(restLabel);
            }
            else if (actions.TryGetValue(cmd, out var run))
            {
                owner.Dispatcher.InvokeAsync(run);
            }
        }
        finally
        {
            ShellNative.DestroyMenu(menu); // niszczy też dołączone podmenu
            if (!analystAttached) ShellNative.DestroyMenu(analyst);
            if (native != IntPtr.Zero && !nativeAttached) ShellNative.DestroyMenu(native);
            if (_cm != null)
            {
                try { Marshal.ReleaseComObject(_cm); } catch { }
            }
            _cm = null;
            _cm2 = null;
            _cm3 = null;
            foreach (var p in pidls) ShellNative.CoTaskMemFree(p);
        }
    }

    /// <summary>Nazwy pozycji najwyższego poziomu z natywnego menu - dla edytora menu.</summary>
    public static List<string> ReadNativeLabels(Window owner, List<string> paths, bool background)
    {
        var result = new List<string>();
        var hwnd = new WindowInteropHelper(owner).Handle;
        var pidls = new List<IntPtr>();
        IContextMenu? cm = null;
        IntPtr native = IntPtr.Zero;
        try
        {
            cm = background ? BackgroundMenu(paths[0], hwnd, pidls) : ItemsMenu(paths, hwnd, pidls);
            if (cm == null) return result;
            native = ShellNative.CreatePopupMenu();
            if (cm.QueryContextMenu(native, 0, NativeFirst, NativeLast, ShellNative.CMF_NORMAL | ShellNative.CMF_EXPLORE) < 0) return result;
            for (int i = 0; i < ShellNative.GetMenuItemCount(native); i++)
            {
                var (info, text) = ShellNative.ReadItem(native, i);
                if ((info.fType & ShellNative.MFT_SEPARATOR) != 0) continue;
                var label = ShellNative.NormalizeLabel(text);
                if (label.Length > 0 && !result.Contains(label, StringComparer.CurrentCultureIgnoreCase))
                    result.Add(label);
            }
        }
        catch { }
        finally
        {
            if (native != IntPtr.Zero) ShellNative.DestroyMenu(native);
            if (cm != null) try { Marshal.ReleaseComObject(cm); } catch { }
            foreach (var p in pidls) ShellNative.CoTaskMemFree(p);
        }
        return result;
    }

    // ------------------------------------------------------------------

    static IContextMenu? ItemsMenu(List<string> paths, IntPtr hwnd, List<IntPtr> pidls)
    {
        // Menu powłoki obsługuje tylko elementy z jednego folderu (np. wyniki wyszukiwania bywają z wielu).
        var parents = paths.Select(p => Path.GetDirectoryName(p.TrimEnd('\\')) ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (parents > 1) return null;

        foreach (var p in paths)
        {
            if (ShellNative.SHParseDisplayName(p, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
                return null;
            pidls.Add(pidl);
        }

        var iidFolder = ShellNative.IID_IShellFolder;
        if (ShellNative.SHBindToParent(pidls[0], ref iidFolder, out var parent, out _) != 0) return null;
        try
        {
            var children = pidls.Select(ShellNative.ILFindLastID).ToArray();
            var iid = ShellNative.IID_IContextMenu;
            if (parent.GetUIObjectOf(hwnd, (uint)children.Length, children, ref iid, IntPtr.Zero, out var ppv) != 0 || ppv == IntPtr.Zero)
                return null;
            try { return (IContextMenu)Marshal.GetObjectForIUnknown(ppv); }
            finally { Marshal.Release(ppv); }
        }
        finally
        {
            Marshal.ReleaseComObject(parent);
        }
    }

    static IContextMenu? BackgroundMenu(string folder, IntPtr hwnd, List<IntPtr> pidls)
    {
        if (ShellNative.SHParseDisplayName(folder, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
            return null;
        pidls.Add(pidl);
        if (ShellNative.SHGetDesktopFolder(out var desktop) != 0) return null;
        try
        {
            var iidFolder = ShellNative.IID_IShellFolder;
            if (desktop.BindToObject(pidl, IntPtr.Zero, ref iidFolder, out var pf) != 0 || pf == IntPtr.Zero) return null;
            var target = (IShellFolder)Marshal.GetObjectForIUnknown(pf);
            Marshal.Release(pf);
            try
            {
                var iid = ShellNative.IID_IContextMenu;
                if (target.CreateViewObject(hwnd, ref iid, out var ppv) != 0 || ppv == IntPtr.Zero) return null;
                try { return (IContextMenu)Marshal.GetObjectForIUnknown(ppv); }
                finally { Marshal.Release(ppv); }
            }
            finally
            {
                Marshal.ReleaseComObject(target);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(desktop);
        }
    }

    static int FindByLabel(IntPtr menu, string label)
    {
        var wanted = ShellNative.NormalizeLabel(label);
        for (int i = 0; i < ShellNative.GetMenuItemCount(menu); i++)
        {
            var (info, text) = ShellNative.ReadItem(menu, i);
            if ((info.fType & ShellNative.MFT_SEPARATOR) != 0) continue;
            if (string.Equals(ShellNative.NormalizeLabel(text), wanted, StringComparison.CurrentCultureIgnoreCase))
                return i;
        }
        return -1;
    }

    static string? TopLabelContaining(IntPtr menu, uint cmd)
    {
        for (int i = 0; i < ShellNative.GetMenuItemCount(menu); i++)
        {
            var (info, text) = ShellNative.ReadItem(menu, i);
            if ((info.fType & ShellNative.MFT_SEPARATOR) != 0) continue;
            bool hit = info.hSubMenu != IntPtr.Zero ? ContainsId(info.hSubMenu, cmd, 0) : info.wID == cmd;
            if (hit)
            {
                var label = ShellNative.NormalizeLabel(text);
                return label.Length > 0 ? label : null;
            }
        }
        return null;
    }

    static bool ContainsId(IntPtr menu, uint cmd, int depth)
    {
        if (depth > 6) return false;
        for (int i = 0; i < ShellNative.GetMenuItemCount(menu); i++)
        {
            var mii = new MENUITEMINFO { cbSize = ShellNative.MenuItemInfoSize, fMask = ShellNative.MIIM_ID | ShellNative.MIIM_SUBMENU };
            ShellNative.GetMenuItemInfo(menu, (uint)i, true, ref mii);
            if (mii.hSubMenu != IntPtr.Zero ? ContainsId(mii.hSubMenu, cmd, depth + 1) : mii.wID == cmd) return true;
        }
        return false;
    }

    static string GetVerb(IContextMenu cm, uint offset)
    {
        var buf = Marshal.AllocHGlobal(1024);
        try
        {
            Marshal.WriteInt16(buf, 0);
            if (cm.GetCommandString((UIntPtr)offset, ShellNative.GCS_VERBW, IntPtr.Zero, buf, 512) >= 0)
                return Marshal.PtrToStringUni(buf) ?? "";
        }
        catch { }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
        return "";
    }

    static void InvokeNative(IContextMenu cm, uint offset, IntPtr hwnd, MenuTarget t, POINT pt)
    {
        var ici = new CMINVOKECOMMANDINFOEX
        {
            cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
            fMask = ShellNative.CMIC_MASK_UNICODE | ShellNative.CMIC_MASK_PTINVOKE,
            hwnd = hwnd,
            lpVerb = (IntPtr)offset,
            lpVerbW = (IntPtr)offset,
            nShow = ShellNative.SW_SHOWNORMAL,
            lpDirectoryW = t.IsThisPc ? null : t.Folder,
            ptInvoke = pt,
        };
        try
        {
            cm.InvokeCommand(ref ici);
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Polecenie Windows nie powiodło się:\n{ex.Message}"));
        }
    }
}
