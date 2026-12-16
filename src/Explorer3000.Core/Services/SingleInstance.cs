using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Jedna instancja aplikacji: kolejne uruchomienia (otwarcie folderu z pulpitu, Win+E, xdg-open)
/// przekazują ścieżkę do działającego okna przez nazwany potok i kończą się.
/// Na Linuxie potok to gniazdo uniksowe, a nazwany mutex działa w obrębie użytkownika.
/// </summary>
public static class SingleInstance
{
    static Mutex? _mutex;
    static FileStream? _lock;

    static string Id
    {
        get
        {
            var user = new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());
            // Instancja testowa (osobna konfiguracja) ma własny mutex i potok: nie przejmuje okna użytkownika.
            return "Explorer3000-" + (user.Length > 0 ? user : "user") + (ConfigService.IsIsolated ? "-test" : "");
        }
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int dwProcessId);

    public static bool TryBecomePrimary()
    {
        if (!OperatingSystem.IsWindows()) return TryLockFile();
        try
        {
            _mutex = new Mutex(true, @"Local\" + Id, out bool created);
            return created;
        }
        catch
        {
            return true; // gdy mutex nie działa, po prostu uruchom normalnie
        }
    }

    /// <summary>
    /// Linux: blokada pliku w katalogu runtime użytkownika. Nazwany mutex .NET działa tam tylko w obrębie
    /// jednej sesji uniksowej, a każda karta terminala to osobna sesja - druga instancja by go nie zauważyła.
    /// Blokadę zwalnia system, gdy proces się zakończy (także po awarii).
    /// </summary>
    static bool TryLockFile()
    {
        try
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var dir = !string.IsNullOrEmpty(runtime) && Directory.Exists(runtime) ? runtime : Path.GetTempPath();
            _lock = new FileStream(Path.Combine(dir, Id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false; // plik zablokowany przez działającą instancję
        }
        catch
        {
            return true; // brak dostępu do katalogu itp. - uruchom normalnie
        }
    }

    /// <summary>Wysyła ścieżkę (albo pusty tekst = tylko pokaż okno) do działającej instancji.</summary>
    public static bool SendToPrimary(string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Id, PipeDirection.Out);
            client.Connect(2000);
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1); // pozwól działającemu oknu wyjść na wierzch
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

    /// <summary>Ścieżka z linii poleceń. Explorer przekazuje "C:\" jako "C:\"" - naprawiamy. Obsługuje też file:// z menedżerów plików Linuxa.</summary>
    /// <summary>Ponowne uruchomienie (zmiana języka): <c>--po-restarcie &lt;pid&gt;</c> - nowy proces czeka na koniec starego.</summary>
    public const string RestartFlag = "--po-restarcie";

    /// <summary>Gdy w argumentach jest <see cref="RestartFlag"/>: czeka (do 20 s) na koniec poprzedniego procesu i zwraca argumenty bez tej flagi.</summary>
    public static string[] WaitForPreviousInstance(string[] args)
    {
        int i = Array.IndexOf(args, RestartFlag);
        if (i < 0) return args;
        if (i + 1 < args.Length && int.TryParse(args[i + 1], out var pid))
        {
            try { System.Diagnostics.Process.GetProcessById(pid).WaitForExit(20000); }
            catch { } // już się zakończył
        }
        return args.Where((_, k) => k != i && k != i + 1).ToArray();
    }

    /// <summary>Uruchamia ten program od nowa (nowy proces poczeka na koniec bieżącego); bieżący ma się potem zakończyć.</summary>
    public static void StartReplacement()
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Nie znam ścieżki programu.")))
        { UseShellExecute = false };
        psi.ArgumentList.Add(RestartFlag);
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        System.Diagnostics.Process.Start(psi);
    }

    public static string? ExtractPath(IEnumerable<string> args)
    {
        foreach (var raw in args)
        {
            if (raw.StartsWith("--")) continue;
            var a = raw.Trim().Trim('"');
            if (a.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(a, UriKind.Absolute, out var uri))
                a = uri.LocalPath;
            if (OperatingSystem.IsWindows() && a.Length == 2 && a[1] == ':') a += "\\";
            if (a.Length > 0) return a;
        }
        return null;
    }
}
