using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Explorer3000.Services;

/// <summary>
/// Explorer3000 jako domyślny eksplorator: foldery, dyski i Win+E przez rejestr bieżącego użytkownika
/// (bez uprawnień administratora). Wyłączenie przywraca Eksplorator Windows.
/// </summary>
public static class DefaultExplorer
{
    const string Verb = "explorer3000";
    const string WinEClsid = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";

    static readonly string[] Classes = { @"Software\Classes\Directory\shell", @"Software\Classes\Drive\shell" };

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Classes[0]);
                return key?.GetValue(null) as string == Verb;
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Enable(string exePath)
    {
        foreach (var cls in Classes)
        {
            using var shell = Registry.CurrentUser.CreateSubKey(cls);
            shell.SetValue(null, Verb);
            using var verb = shell.CreateSubKey(Verb);
            verb.SetValue(null, L.T("Otwórz w Explorer3000"));
            verb.SetValue("Icon", $"\"{exePath}\",0");
            using var command = verb.CreateSubKey("command");
            command.SetValue(null, $"\"{exePath}\" \"%1\"");
        }

        // Win+E otwiera "Ten komputer" przez to polecenie.
        using (var cmd = Registry.CurrentUser.CreateSubKey(WinEClsid + @"\shell\opennewwindow\command"))
        {
            cmd.SetValue(null, $"\"{exePath}\"");
            cmd.SetValue("DelegateExecute", "");
        }
        NotifyShell();
    }

    public static void Disable()
    {
        foreach (var cls in Classes)
        {
            try
            {
                using var shell = Registry.CurrentUser.OpenSubKey(cls, writable: true);
                if (shell == null) continue;
                if (shell.GetValue(null) as string == Verb) shell.DeleteValue("", throwOnMissingValue: false);
                shell.DeleteSubKeyTree(Verb, throwOnMissingSubKey: false);
            }
            catch { }
        }
        try { Registry.CurrentUser.DeleteSubKeyTree(WinEClsid, throwOnMissingSubKey: false); } catch { }
        NotifyShell();
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    static void NotifyShell()
    {
        try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } // SHCNE_ASSOCCHANGED
        catch { }
    }
}
