using System.Runtime.InteropServices;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Wyszukiwanie przez Everything (voidtools) bez dodatkowych bibliotek: zapytanie IPC przez WM_COPYDATA,
/// tak samo jak robi to oficjalne SDK. Działa, gdy Everything jest uruchomione.
/// </summary>
public static class EverythingClient
{
    const string WindowClass = "EVERYTHING_TASKBAR_NOTIFICATION";
    const int WM_COPYDATA = 0x004A;
    const int EVERYTHING_IPC_COPYDATAQUERYW = 2;
    const uint EVERYTHING_IPC_FOLDER = 0x1;
    const uint ReplyId = 0x45333030; // "E300"

    [StructLayout(LayoutKind.Sequential)]
    struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, ref COPYDATASTRUCT lParam, uint flags, uint ms, out IntPtr result);

    static TaskCompletionSource<List<(string Path, bool IsFolder)>>? _pending;

    public static bool IsAvailable => FindWindow(WindowClass, null) != IntPtr.Zero;

    /// <summary>Wysyła zapytanie; odpowiedź przychodzi do okna replyHwnd (patrz HandleCopyData).</summary>
    public static Task<List<(string Path, bool IsFolder)>> QueryAsync(string search, IntPtr replyHwnd, int maxResults)
    {
        var everything = FindWindow(WindowClass, null);
        if (everything == IntPtr.Zero) throw new InvalidOperationException(L.T("Everything nie jest uruchomione."));

        _pending?.TrySetCanceled();
        var tcs = new TaskCompletionSource<List<(string, bool)>>();
        _pending = tcs;

        // EVERYTHING_IPC_QUERYW: reply_hwnd, reply_copydata_message, search_flags, offset, max_results, search_string[]
        var text = Encoding.Unicode.GetBytes(search + "\0");
        int size = 5 * 4 + text.Length;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(buf, 0, unchecked((int)(long)replyHwnd));
            Marshal.WriteInt32(buf, 4, unchecked((int)ReplyId));
            Marshal.WriteInt32(buf, 8, 0);
            Marshal.WriteInt32(buf, 12, 0);
            Marshal.WriteInt32(buf, 16, maxResults);
            Marshal.Copy(text, 0, buf + 20, text.Length);

            var cds = new COPYDATASTRUCT { dwData = (IntPtr)EVERYTHING_IPC_COPYDATAQUERYW, cbData = size, lpData = buf };
            // Z limitem czasu: zawieszone Everything nie może zatrzymać okna programu (2 = SMTO_ABORTIFHUNG).
            if (SendMessageTimeout(everything, WM_COPYDATA, replyHwnd, ref cds, 2, 5000, out var accepted) == IntPtr.Zero || accepted == IntPtr.Zero)
            {
                _pending = null;
                throw new InvalidOperationException(L.T("Everything odrzuciło zapytanie."));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        _ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => tcs.TrySetException(new TimeoutException(L.T("Everything nie odpowiedziało."))));
        return tcs.Task;
    }

    /// <summary>Wywoływane z WndProc okna dla WM_COPYDATA. Zwraca true, jeśli to odpowiedź Everything.</summary>
    public static bool HandleCopyData(IntPtr lParam)
    {
        try
        {
            var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
            if ((uint)(long)cds.dwData != ReplyId || _pending == null) return false;

            // EVERYTHING_IPC_LISTW: totfolders, totfiles, totitems, numfolders, numfiles, numitems, offset, items[]
            var list = cds.lpData;
            int numItems = Marshal.ReadInt32(list, 20);
            var result = new List<(string, bool)>(numItems);
            for (int i = 0; i < numItems; i++)
            {
                var item = list + 28 + i * 12; // EVERYTHING_IPC_ITEMW: flags, filename_offset, path_offset
                uint flags = (uint)Marshal.ReadInt32(item, 0);
                int nameOff = Marshal.ReadInt32(item, 4);
                int pathOff = Marshal.ReadInt32(item, 8);
                var name = Marshal.PtrToStringUni(list + nameOff) ?? "";
                var path = Marshal.PtrToStringUni(list + pathOff) ?? "";
                var full = path.Length == 0 ? name : System.IO.Path.Combine(path, name);
                result.Add((full, (flags & EVERYTHING_IPC_FOLDER) != 0));
            }
            var tcs = _pending;
            _pending = null;
            tcs.TrySetResult(result);
            return true;
        }
        catch (Exception ex)
        {
            _pending?.TrySetException(ex);
            _pending = null;
            return true;
        }
    }
}
