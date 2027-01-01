using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Miejsce na menu, listy i okna na każdym monitorze. System podaje przez X11 jeden wspólny obszar roboczy dla całego
/// pulpitu, a Avalonia przycina nim każdy monitor. Gdy ten obszar nie pasuje do monitorów (został z chwili ich włączania
/// albo jest przycięty panelem z innego monitora), zostaje wąski pasek: menu otwiera się u góry ekranu i jest ucięte.
/// </summary>
static class ScreenAreas
{
    static bool _watching;

    /// <summary>Wołać z pierwszym oknem programu: Avalonia trzyma jedną listę monitorów dla wszystkich okien.</summary>
    public static void Watch(Window window)
    {
        if (!OperatingSystem.IsLinux()) return;
        var screens = window.Screens;
        Fix();
        if (!_watching) screens.Changed += (_, _) => Fix();
        _watching = true;

        void Fix()
        {
            try
            {
                foreach (var screen in screens.All)
                {
                    var area = Usable(screen.Bounds, screen.WorkingArea);
                    if (area != screen.WorkingArea) SetWorkingArea(screen, area);
                }
            }
            catch (Exception ex) when (ex is MissingMethodException or InvalidOperationException) { ErrorLog.Write(ex, "monitory"); }
        }
    }

    /// <summary>
    /// Obszar roboczy monitora bez brzegów, których nie mógł zająć panel: panel zabiera najwyżej ćwierć szerokości albo
    /// wysokości. Większe cięcie to pomyłka systemu i wtedy liczy się cały monitor do tej krawędzi.
    /// </summary>
    public static PixelRect Usable(PixelRect bounds, PixelRect area)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return area;
        int left = Cut(area.X - bounds.X, bounds.Width), right = Cut(bounds.Right - area.Right, bounds.Width);
        int top = Cut(area.Y - bounds.Y, bounds.Height), bottom = Cut(bounds.Bottom - area.Bottom, bounds.Height);
        return new PixelRect(bounds.X + left, bounds.Y + top, bounds.Width - left - right, bounds.Height - top - bottom);

        static int Cut(int cut, int size) => cut > 0 && cut <= size / 4 ? cut : 0;
    }

    // Avalonia nie daje własnego obszaru roboczego. Gdy nowa wersja zmieni tę właściwość, powie o tym test układu „monitory”.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_WorkingArea")]
    static extern void SetWorkingArea(Screen screen, PixelRect area);
}
