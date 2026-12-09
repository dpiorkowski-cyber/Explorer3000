using System.Runtime.InteropServices;

namespace Explorer3000.Services;

// ============================================================================
// Interfejsy COM powłoki Windows (menu kontekstowe Explorera)
// ============================================================================

[ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellFolder
{
    [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName, IntPtr pchEaten, out IntPtr ppidl, IntPtr pdwAttributes);
    [PreserveSig] int EnumObjects(IntPtr hwnd, int grfFlags, out IntPtr ppenumIDList);
    [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
    [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
    [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
    [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);
    [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszName, uint uFlags, out IntPtr ppidlOut);
}

[ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu
{
    [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
    [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
    [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
}

[ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu2
{
    [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
    [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
    [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
}

[ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu3
{
    [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
    [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
    [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
}

[StructLayout(LayoutKind.Sequential)]
internal struct POINT
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct CMINVOKECOMMANDINFOEX
{
    public int cbSize;
    public int fMask;
    public IntPtr hwnd;
    public IntPtr lpVerb;
    [MarshalAs(UnmanagedType.LPStr)] public string? lpParameters;
    [MarshalAs(UnmanagedType.LPStr)] public string? lpDirectory;
    public int nShow;
    public int dwHotKey;
    public IntPtr hIcon;
    [MarshalAs(UnmanagedType.LPStr)] public string? lpTitle;
    public IntPtr lpVerbW;
    [MarshalAs(UnmanagedType.LPWStr)] public string? lpParametersW;
    [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectoryW;
    [MarshalAs(UnmanagedType.LPWStr)] public string? lpTitleW;
    public POINT ptInvoke;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MENUITEMINFO
{
    public uint cbSize;
    public uint fMask;
    public uint fType;
    public uint fState;
    public uint wID;
    public IntPtr hSubMenu;
    public IntPtr hbmpChecked;
    public IntPtr hbmpUnchecked;
    public IntPtr dwItemData;
    public IntPtr dwTypeData;
    public uint cch;
    public IntPtr hbmpItem;
}

internal static class ShellNative
{
    public static Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
    public static Guid IID_IContextMenu = new("000214e4-0000-0000-c000-000000000046");

    public const uint CMF_NORMAL = 0x0;
    public const uint CMF_EXPLORE = 0x4;
    public const uint CMF_EXTENDEDVERBS = 0x100;
    public const uint GCS_VERBW = 0x4;
    public const int CMIC_MASK_UNICODE = 0x4000;
    public const int CMIC_MASK_PTINVOKE = 0x20000000;
    public const int SW_SHOWNORMAL = 1;

    public const uint MIIM_STATE = 0x1;
    public const uint MIIM_ID = 0x2;
    public const uint MIIM_SUBMENU = 0x4;
    public const uint MIIM_CHECKMARKS = 0x8;
    public const uint MIIM_DATA = 0x20;
    public const uint MIIM_STRING = 0x40;
    public const uint MIIM_BITMAP = 0x80;
    public const uint MIIM_FTYPE = 0x100;
    public const uint MFT_SEPARATOR = 0x800;
    public const uint MFT_OWNERDRAW = 0x100;
    public const uint MF_STRING = 0x0;
    public const uint MF_GRAYED = 0x1;
    public const uint MF_POPUP = 0x10;
    public const uint MF_SEPARATOR = 0x800;
    public const uint MF_BYPOSITION = 0x400;
    public const uint TPM_RETURNCMD = 0x100;
    public const uint TPM_RIGHTBUTTON = 0x2;

    public const int WM_INITMENUPOPUP = 0x0117;
    public const int WM_DRAWITEM = 0x002B;
    public const int WM_MEASUREITEM = 0x002C;
    public const int WM_MENUCHAR = 0x0120;
    public const int WM_MENUSELECT = 0x011F;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    public static extern int SHBindToParent(IntPtr pidl, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder ppv, out IntPtr ppidlLast);

    [DllImport("shell32.dll")]
    public static extern int SHGetDesktopFolder([MarshalAs(UnmanagedType.Interface)] out IShellFolder ppshf);

    [DllImport("shell32.dll")]
    public static extern IntPtr ILFindLastID(IntPtr pidl);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern bool SHObjectProperties(IntPtr hwnd, uint shopObjectType, string pszObjectName, string? pszPropertyPage);

    [DllImport("ole32.dll")]
    public static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("user32.dll")]
    public static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    public static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    public static extern int GetMenuItemCount(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetMenuItemInfo(IntPtr hMenu, uint item, bool fByPosition, ref MENUITEMINFO lpmii);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool InsertMenuItem(IntPtr hMenu, uint item, bool fByPosition, ref MENUITEMINFO lpmii);

    [DllImport("user32.dll")]
    public static extern bool RemoveMenu(IntPtr hMenu, uint uPosition, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool DeleteMenu(IntPtr hMenu, uint uPosition, uint uFlags);

    [DllImport("user32.dll")]
    public static extern int TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    // Ciemne menu Win32 (nieudokumentowane, ale powszechnie używane: Notepad++, Explorer++).
    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    static extern int SetPreferredAppMode(int mode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    static extern void FlushMenuThemes();

    public static void SetMenuDarkMode(bool dark)
    {
        try
        {
            SetPreferredAppMode(dark ? 2 : 3); // 2 = ForceDark, 3 = ForceLight
            FlushMenuThemes();
        }
        catch
        {
            // starsza wersja Windows - menu zostaje jasne
        }
    }

    public static uint MenuItemInfoSize => (uint)Marshal.SizeOf<MENUITEMINFO>();

    /// <summary>Czyta pozycję menu razem z tekstem.</summary>
    public static (MENUITEMINFO Info, string Text) ReadItem(IntPtr menu, int pos)
    {
        var mii = new MENUITEMINFO
        {
            cbSize = MenuItemInfoSize,
            fMask = MIIM_FTYPE | MIIM_STRING | MIIM_ID | MIIM_SUBMENU | MIIM_STATE | MIIM_DATA | MIIM_BITMAP | MIIM_CHECKMARKS,
        };
        GetMenuItemInfo(menu, (uint)pos, true, ref mii);
        string text = "";
        if ((mii.fType & MFT_SEPARATOR) == 0 && mii.cch > 0)
        {
            uint cch = mii.cch + 1;
            var buf = Marshal.AllocHGlobal((int)cch * 2);
            try
            {
                mii.dwTypeData = buf;
                mii.cch = cch;
                GetMenuItemInfo(menu, (uint)pos, true, ref mii);
                text = Marshal.PtrToStringUni(buf) ?? "";
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
                mii.dwTypeData = IntPtr.Zero;
            }
        }
        return (mii, text);
    }

    /// <summary>Kopiuje pozycję (z podmenu, ikoną i danymi) na koniec innego menu.</summary>
    public static void AppendCopy(IntPtr dst, MENUITEMINFO src, string text)
    {
        var mii = src;
        mii.cbSize = MenuItemInfoSize;
        IntPtr str = IntPtr.Zero;
        try
        {
            if (text.Length > 0)
            {
                str = Marshal.StringToHGlobalUni(text);
                mii.dwTypeData = str;
                mii.cch = (uint)text.Length;
            }
            else
            {
                mii.fMask &= ~MIIM_STRING;
            }
            InsertMenuItem(dst, (uint)GetMenuItemCount(dst), true, ref mii);
        }
        finally
        {
            if (str != IntPtr.Zero) Marshal.FreeHGlobal(str);
        }
    }

    /// <summary>"&amp;Otwórz za pomocą..." -> "Otwórz za pomocą"</summary>
    public static string NormalizeLabel(string text)
    {
        var t = text.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&");
        int tab = t.IndexOf('\t');
        if (tab >= 0) t = t[..tab];
        t = t.Trim().TrimEnd('.', '…').Trim();
        return t;
    }

    /// <summary>Usuwa separatory na początku, na końcu i podwójne.</summary>
    public static void CleanSeparators(IntPtr menu)
    {
        bool lastWasSep = true; // traktuj początek jak separator
        for (int i = 0; i < GetMenuItemCount(menu);)
        {
            var mii = new MENUITEMINFO { cbSize = MenuItemInfoSize, fMask = MIIM_FTYPE };
            GetMenuItemInfo(menu, (uint)i, true, ref mii);
            bool sep = (mii.fType & MFT_SEPARATOR) != 0;
            if (sep && lastWasSep)
            {
                DeleteMenu(menu, (uint)i, MF_BYPOSITION);
                continue;
            }
            lastWasSep = sep;
            i++;
        }
        int n = GetMenuItemCount(menu);
        if (n > 0)
        {
            var mii = new MENUITEMINFO { cbSize = MenuItemInfoSize, fMask = MIIM_FTYPE };
            GetMenuItemInfo(menu, (uint)(n - 1), true, ref mii);
            if ((mii.fType & MFT_SEPARATOR) != 0) DeleteMenu(menu, (uint)(n - 1), MF_BYPOSITION);
        }
    }
}
