using System.Drawing;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Explorer3000.Services;

/// <summary>Start z Windows (klucz Run bieżącego użytkownika) z parametrem --w-tle.</summary>
public static class Autostart
{
    public const string Flag = AppFlags.Background;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "Explorer3000";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string;
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {Flag}");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

/// <summary>Ikona przy zegarze dla trybu pracy w tle.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly Forms.NotifyIcon _icon;

    public TrayIcon(Action open, Action exit)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(L.T("Otwórz Explorer3000"), null, (_, _) => open());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(L.T("Zakończ"), null, (_, _) => exit());

        _icon = new Forms.NotifyIcon
        {
            Text = "Explorer3000",
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "") ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) open();
        };
    }

    public void ShowBalloon(string text) =>
        _icon.ShowBalloonTip(4000, "Explorer3000", text, Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
    }
}
