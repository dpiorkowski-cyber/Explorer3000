using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Wpf.Ui.Appearance;

namespace Explorer3000.Services;

public static class ThemeService
{
    /// <summary>#007063 - ciemny teal.</summary>
    public static readonly Color Accent = Color.FromRgb(0x00, 0x70, 0x63);

    /// <summary>Jaśniejszy wariant akcentu, czytelny na ciemnym tle.</summary>
    static readonly Color AccentOnDark = Color.FromRgb(0x12, 0x90, 0x7F);

    public static string Mode { get; private set; } = "System";
    public static bool IsDark { get; private set; }

    public static void Apply(string mode)
    {
        Mode = mode;
        bool dark = mode == "Dark" || (mode == "System" && SystemPrefersDark());
        IsDark = dark;
        var theme = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;

        ApplicationThemeManager.Apply(theme, Wpf.Ui.Controls.WindowBackdropType.Mica, false);
        ApplicationAccentColorManager.Apply(Accent, theme);

        var accent = dark ? AccentOnDark : Accent;
        var res = Application.Current.Resources;
        res["E3AccentBrush"] = new SolidColorBrush(accent);
        res["E3SelectionBrush"] = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x80 : (byte)0x5C, accent.R, accent.G, accent.B));
        res["E3SelectionInactiveBrush"] = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x40 : (byte)0x2E, accent.R, accent.G, accent.B));
        res["E3HoverBrush"] = new SolidColorBrush(dark ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
    }

    static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }
}
