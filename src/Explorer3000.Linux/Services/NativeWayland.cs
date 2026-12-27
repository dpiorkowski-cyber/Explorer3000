using Avalonia;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Natywny Wayland (próba)”: okno bez XWayland, domyślnie wyłączone. Przed startem zostaje znacznik, który znika,
/// gdy okno działa. Znacznik przy następnym starcie znaczy, że tamten się nie udał: program idzie przez X11
/// i sam wyłącza opcję.
/// </summary>
internal static class NativeWayland
{
    /// <summary>Ten start przez X11, bez zmiany ustawienia: <c>explorer3000 --x11</c>.</summary>
    public const string X11Flag = "--x11";

    static string Marker => Path.Combine(ConfigService.Dir, "wayland-start");

    /// <summary>Start na Waylandzie jeszcze się nie potwierdził: błąd w tym czasie cofa program na X11.</summary>
    public static bool Starting { get; private set; }

    /// <summary>Ten start poprosił o Wayland (kompozytor bez potrzebnych protokołów i tak da X11).</summary>
    public static bool Requested { get; private set; }

    /// <summary>Poprzedni start na Waylandzie się nie udał.</summary>
    public static bool PreviousStartFailed { get; private set; }

    /// <summary>Włącza Wayland, jeśli użytkownik o to prosi i sesja go ma. Bez działającego kompozytora zostaje X11.</summary>
    public static AppBuilder Apply(AppBuilder builder, string[] args)
    {
        if (File.Exists(Marker))
        {
            PreviousStartFailed = true;
            return builder;
        }
        if (args.Contains(X11Flag) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
            ConfigService.Peek()?.NativeWayland != true)
            return builder;
        try
        {
            Directory.CreateDirectory(ConfigService.Dir);
            File.WriteAllText(Marker, "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return builder; // bez znacznika nie byłoby powrotu po nieudanym starcie
        }
        Starting = Requested = true;
        // AppId jak nazwa pliku .desktop: po nim pulpit dobiera ikonę i grupuje okna.
        return builder.With(new WaylandPlatformOptions { AppId = "explorer3000" }).UseWaylandWithFallback();
    }

    /// <summary>Po nieudanym starcie: ten sam program od nowa na X11. Znacznik zostaje, więc nowy proces wyłączy opcję.</summary>
    public static void RestartOnX11(string[] args)
    {
        try { SingleInstance.StartReplacement(null, [.. args, X11Flag]); }
        catch (Exception ex) { ErrorLog.Write(ex, "wayland"); }
    }

    /// <summary>
    /// Po wczytaniu ustawień w oknie programu: po nieudanym starcie wyłącza opcję i mówi o tym, a udany potwierdza
    /// po chwili działania (i przy zwykłym zamknięciu).
    /// </summary>
    public static void AfterStart(AppConfig config, Action<Action> onExit)
    {
        if (PreviousStartFailed)
        {
            PreviousStartFailed = false;
            if (!config.NativeWayland) { Confirm(); return; }
            config.NativeWayland = false;
            if (ConfigService.TrySave(config)) Confirm();
            DesktopNotify.Send("Explorer3000", L.T("Natywny Wayland się nie uruchomił, więc program działa przez X11, a opcja jest wyłączona."));
        }
        else if (Starting)
        {
            onExit(Confirm);
            Avalonia.Threading.DispatcherTimer.RunOnce(Confirm, TimeSpan.FromSeconds(5));
        }
    }

    static void Confirm()
    {
        Starting = false;
        try { File.Delete(Marker); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write(ex, "wayland"); }
    }
}
