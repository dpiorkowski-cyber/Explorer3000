using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Explorer3000.Services;

/// <summary>
/// Jedna instancja aplikacji: kolejne uruchomienia (dwuklik folderu, Win+E) przekazują ścieżkę
/// do działającego okna przez nazwany potok i kończą się.
/// </summary>
public static class SingleInstance
{
    static Mutex? _mutex;

    static string Id
    {
        get
        {
            var user = new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());
            return "Explorer3000-" + (user.Length > 0 ? user : "user");
        }
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int dwProcessId);

    public static bool TryBecomePrimary()
    {
        _mutex = new Mutex(true, @"Local\" + Id, out bool created);
        return created;
    }

    /// <summary>Wysyła ścieżkę (albo pusty tekst = tylko pokaż okno) do działającej instancji.</summary>
    public static bool SendToPrimary(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Id, PipeDirection.Out);
            client.Connect(2000);
            AllowSetForegroundWindow(-1); // pozwól działającemu oknu wyjść na wierzch
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            writer.WriteLine(message);
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void StartServer(Action<string> onMessage)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Id, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = reader.ReadLine() ?? "";
                    onMessage(line.Trim());
                }
                catch
                {
                    Thread.Sleep(300);
                }
            }
        })
        { IsBackground = true, Name = "Explorer3000 potok" };
        thread.Start();
    }

    /// <summary>Ścieżka z linii poleceń. Uwaga: Explorer przekazuje "C:\" jako "C:\"" - naprawiamy.</summary>
    public static string? ExtractPath(IEnumerable<string> args)
    {
        foreach (var raw in args)
        {
            if (raw.StartsWith("--")) continue;
            var a = raw.Trim().Trim('"');
            if (a.Length == 2 && a[1] == ':') a += "\\";
            if (a.Length > 0) return a;
        }
        return null;
    }
}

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
            verb.SetValue(null, "Otwórz w Explorer3000");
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
