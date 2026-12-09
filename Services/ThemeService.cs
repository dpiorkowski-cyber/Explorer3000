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

    public static void Apply(string mode)
    {
        Mode = mode;
        bool dark = mode == "Dark" || (mode == "System" && SystemPrefersDark());
        var theme = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;

        ApplicationThemeManager.Apply(theme, Wpf.Ui.Controls.WindowBackdropType.Mica, false);
        ApplicationAccentColorManager.Apply(Accent, theme);

        Application.Current.Resources["E3AccentBrush"] = new SolidColorBrush(dark ? AccentOnDark : Accent);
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
