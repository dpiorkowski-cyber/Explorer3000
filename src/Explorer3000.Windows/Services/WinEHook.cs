using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Explorer3000.Services;

/// <summary>
/// Wyciąga okno na wierzch, także gdy Windows blokuje to aplikacji w tle (po Win+E fokus ma inny program):
/// na chwilę dołącza wejście do wątku okna, które ma fokus.
/// </summary>
public static class WindowFocus
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    /// <returns>true, gdy okno ma już fokus.</returns>
    public static bool Force(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (GetForegroundWindow() == hwnd) return true;

        // Wysłanie (nieprzypisanego) klawisza czyni nas "ostatnim źródłem wejścia",
        // a to Windows wymaga, by pozwolić zmienić okno na pierwszym planie.
        keybd_event(0xE8, 0, 0, UIntPtr.Zero);
        keybd_event(0xE8, 0, 2, UIntPtr.Zero);

        uint fg = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
        uint me = GetCurrentThreadId();
        bool attached = fg != 0 && fg != me && AttachThreadInput(me, fg, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(me, fg, false);
        }
        return GetForegroundWindow() == hwnd;
    }
}

/// <summary>
/// Przechwytuje Win+E (niskopoziomowy hak klawiatury), bo nowsze Windows 11 ignorują
/// przekierowanie Win+E w rejestrze. Hak działa na osobnym wątku z własną pętlą komunikatów,
/// żeby zajęty wątek UI nie spowalniał klawiatury w całym systemie.
/// </summary>
public sealed class WinEHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_QUIT = 0x0012;
    const int VK_E = 0x45, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12;
    const byte VK_MASK = 0xE8; // nieprzypisany klawisz - "przerywa" samo Win, żeby nie otworzyło się menu Start
    const uint KEYEVENTF_KEYUP = 0x2;

    delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string? name);

    readonly Action _onPressed;
    readonly HookProc _proc; // referencja trzymana, żeby GC nie zebrał delegata
    readonly Thread _thread;
    uint _threadId;
    IntPtr _hook;
    bool _swallowing;

    /// <param name="onPressed">Wywoływane na wątku haka - przekaż dalej (np. Dispatcher.BeginInvoke).</param>
    public WinEHook(Action onPressed)
    {
        _onPressed = onPressed;
        _proc = Callback;
        Exception? error = null;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) error = new Win32Exception(Marshal.GetLastWin32Error());
            ready.Set();
            if (_hook == IntPtr.Zero) return;
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            UnhookWindowsHookEx(_hook);
        })
        { IsBackground = true, Name = "Explorer3000 Win+E" };
        _thread.Start();
        ready.Wait();
        if (error != null) throw error;
    }

    static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (k.vkCode == VK_E)
            {
                int msg = wParam.ToInt32();
                bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool up = msg is WM_KEYUP or WM_SYSKEYUP;

                if (down && (Down(VK_LWIN) || Down(VK_RWIN)) && !Down(VK_SHIFT) && !Down(VK_CONTROL) && !Down(VK_MENU))
                {
                    if (!_swallowing) // autorepeat przy przytrzymaniu - tylko raz
                    {
                        _swallowing = true;
                        keybd_event(VK_MASK, 0, 0, UIntPtr.Zero);
                        keybd_event(VK_MASK, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                        try { _onPressed(); } catch { }
                    }
                    return new IntPtr(1);
                }
                if (up && _swallowing)
                {
                    _swallowing = false;
                    return new IntPtr(1);
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
    }
}
