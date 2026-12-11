using Avalonia.Controls;
using Explorer3000.Models;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Uruchamianie metod hosta innych niż SSH i pliki: RDP, VNC, WWW, własny program.
/// Punkt styku dla sekcji „Hosty” (pasek boczny woła tylko te metody). Do zrobienia: agent „launchery”.
/// </summary>
public static class HostLaunch
{
    /// <summary>Czy ta metoda jest obsługiwana (np. jest program do RDP/VNC).</summary>
    public static bool CanLaunch(HostMethodKind kind) => false;

    /// <summary>Uruchamia metodę (Rdp, Vnc, Web, Custom). Błędy pokazuje sama.</summary>
    public static Task LaunchAsync(Window? owner, HostEntry host, HostMethod method)
    {
        App.Ops.Warn($"Uruchamianie „{HostMethod.KindName(method.Kind)}” jeszcze nie jest gotowe.");
        return Task.CompletedTask;
    }

    /// <summary>Ustawienia programów do RDP / VNC (ścieżki, wybór przeglądarki VNC).</summary>
    public static Task ShowSettingsAsync(Window? owner) => Task.CompletedTask;
}
