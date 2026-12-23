using System.Runtime.InteropServices;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Motyw kursora jak w pulpicie: Avalonia rysuje kursory przez libXcursor (X11 / XWayland), który czyta
/// <c>XCURSOR_THEME</c> i <c>XCURSOR_SIZE</c>. Gdy sesja ich nie ustawia (zdarza się w KDE Plasma na Waylandzie po
/// zmianie motywu), bierzemy wartości z ustawień KDE (<c>kcminputrc</c>) albo GNOME (gsettings) - inaczej w oknie
/// pojawiał się domyślny kursor zamiast własnego motywu użytkownika.
/// </summary>
public static class CursorTheme
{
    [DllImport("libc", SetLastError = true)] static extern int setenv(string name, string value, int overwrite);

    public static void Apply()
    {
        try
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XCURSOR_THEME"))) return;
            var (theme, size) = FromKde() ?? FromGnome() ?? (null, null);
            if (string.IsNullOrEmpty(theme)) return;
            Set("XCURSOR_THEME", theme);
            if (!string.IsNullOrEmpty(size) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XCURSOR_SIZE"))) Set("XCURSOR_SIZE", size);
        }
        catch { }
    }

    static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        try { setenv(name, value, 1); } catch { }
    }

    /// <summary>[Mouse] cursorTheme / cursorSize z ~/.config/kcminputrc.</summary>
    static (string?, string?)? FromKde()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config)) config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        var file = Path.Combine(config, "kcminputrc");
        if (!File.Exists(file)) return null;
        string? theme = null, size = null;
        bool mouse = false;
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { mouse = line == "[Mouse]"; continue; }
            if (!mouse) continue;
            if (line.StartsWith("cursorTheme=")) theme = line["cursorTheme=".Length..];
            else if (line.StartsWith("cursorSize=")) size = line["cursorSize=".Length..];
        }
        return theme == null ? null : (theme, size);
    }

    static (string?, string?)? FromGnome()
    {
        if (Desktop.Which("gsettings") == null) return null;
        var theme = Desktop.Capture("gsettings", "get", "org.gnome.desktop.interface", "cursor-theme")?.Trim().Trim('\'');
        if (string.IsNullOrEmpty(theme)) return null;
        var size = Desktop.Capture("gsettings", "get", "org.gnome.desktop.interface", "cursor-size")?.Trim();
        return (theme, size);
    }
}
