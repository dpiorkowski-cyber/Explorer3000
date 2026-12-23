using Avalonia.Controls;
using Avalonia.Threading;
using Explorer3000.Linux.Services.X11;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Podpowiedź otwiera się pod kursorem i zasłania następny wiersz listy, a jest osobnym oknem X: szybki ruch w dół
/// trafiał w nią, zostawała otwarta i połykała kliknięcie. Dlatego dla myszy jest przezroczysta: ruch i kliknięcia
/// dostaje okno pod nią (jak podpowiedzi w Windows).
/// </summary>
static class TipsUnderPointer
{
    static XDisplay? _display;
    static bool _off;

    // Po pokazaniu okna, nie w trakcie: serwer X musi je już znać.
    public static void Register() =>
        Control.LoadedEvent.AddClassHandler<ToolTip>((tip, _) => Dispatcher.UIThread.Post(() => LetPointerThrough(tip), DispatcherPriority.Background));

    static void LetPointerThrough(ToolTip tip)
    {
        if (_off || TopLevel.GetTopLevel(tip)?.TryGetPlatformHandle() is not { HandleDescriptor: "XID", Handle: var window } || window == IntPtr.Zero) return;
        try
        {
            if ((_display ??= XDisplay.Open()) is not { } d) { _off = true; return; }
            Xlib.XShapeCombineRectangles(d.Handle, window, Xlib.ShapeInput, 0, 0, IntPtr.Zero, 0, Xlib.ShapeSet, 0);
            Xlib.XFlush(d.Handle);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _off = true; // brak libXext: podpowiedzi działają jak dotąd
        }
    }
}
