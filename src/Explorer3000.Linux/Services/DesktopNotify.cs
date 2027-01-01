using System.Diagnostics;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Powiadomienie pulpitu. Czeka, aż zostanie wysłane: proces z harmonogramu (timer systemd, cron) kończy się zaraz
/// potem, a systemd zabija wtedy całą grupę procesów usługi - puszczony w tle notify-send nie zdążyłby nic pokazać.
/// Najpierw notify-send, bez niego gdbus (jest razem z GLib w każdym pulpicie). Bez adresu magistrali sesji
/// (cron) - domyślny /run/user/UID/bus.
/// </summary>
public static class DesktopNotify
{
    /// <summary>Ikona programu: zainstalowana z .deb albo plik obok programu.</summary>
    public static string AppIcon => File.Exists("/usr/share/icons/hicolor/512x512/apps/explorer3000.png")
        ? "explorer3000"
        : Path.Combine(AppContext.BaseDirectory, "explorer3000.png");

    /// <summary>Nazwa wpisu .desktop: bez niej Plasma nie zostawia powiadomienia w historii.</summary>
    public const string DesktopEntry = "explorer3000";

    public static string Failed => L.T("Nie udało się pokazać powiadomienia. Jeśli w systemie nie ma programu notify-send, zainstaluj pakiet libnotify (w Debianie i Ubuntu: libnotify-bin).");

    public static bool Send(string title, string body, string? icon = null)
    {
        icon ??= AppIcon;
        if (Desktop.Which("notify-send") is { } notify
            && Run(notify, "-a", "Explorer3000", "-i", icon, "-h", "string:desktop-entry:" + DesktopEntry, "--", title, body)) return true; // „--”: treść od „-” to nie opcja
        if (Desktop.Which("gdbus") is { } gdbus
            && Run(gdbus, "call", "--session", "--dest", "org.freedesktop.Notifications",
                "--object-path", "/org/freedesktop/Notifications", "--method", "org.freedesktop.Notifications.Notify",
                Variant("Explorer3000"), "0", Variant(icon), Variant(title), Variant(body), "[]", "{'desktop-entry': <" + Variant(DesktopEntry) + ">}", "int32 -1")) return true; // samo „-1” gdbus bierze za opcję
        Console.Error.WriteLine(Failed);
        return false;
    }

    /// <summary>Napis w zapisie GVariant (gdbus czyta argumenty w tym zapisie).</summary>
    static string Variant(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    static bool Run(string program, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")))
            {
                var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
                if (string.IsNullOrEmpty(runtime))
                {
                    runtime = "/run/user/" + Gvfs.Uid();
                    psi.Environment["XDG_RUNTIME_DIR"] = runtime;
                }
                psi.Environment["DBUS_SESSION_BUS_ADDRESS"] = "unix:path=" + runtime + "/bus";
            }
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.StandardInput.Close();
            // Wyjście czytane w tle: synchroniczne ReadToEnd czekałoby na koniec procesu i limit czasu nie działałby
            // (bez demona powiadomień notify-send i gdbus wiszą po 25 s na odpowiedź D-Bus).
            var err = p.StandardError.ReadToEndAsync();
            _ = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(10_000))
            {
                try { p.Kill(); } catch { }
                Console.Error.WriteLine($"{Path.GetFileName(program)}: " + L.T("brak odpowiedzi usługi powiadomień w ciągu 10 s."));
                return false;
            }
            if (p.ExitCode != 0) Console.Error.WriteLine($"{Path.GetFileName(program)}: {(err.Wait(1000) ? err.Result.Trim() : "")}");
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"{Path.GetFileName(program)}: {ex.Message}");
            return false;
        }
    }
}
