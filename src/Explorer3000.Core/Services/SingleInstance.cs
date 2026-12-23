using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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

    static string Id => IdFor(Environment.UserName, ConfigService.IsIsolated ? ConfigService.Dir : null);

    /// <summary>
    /// Nazwa blokady i potoku. Instancja z osobną konfiguracją (<paramref name="isolatedDir"/>) ma własną, zależną od
    /// folderu konfiguracji: nie przejmuje okna użytkownika ani okna innej takiej instancji (wspólne „-test” oddawało
    /// jej ścieżkę i drugi program od razu się kończył). Skrót zamiast ścieżki, bo nazwa gniazda ma limit ok. 100 znaków.
    /// </summary>
    internal static string IdFor(string userName, string? isolatedDir)
    {
        var user = new string(userName.Where(char.IsLetterOrDigit).ToArray());
        var id = "Explorer3000-" + (user.Length > 0 ? user : "user");
        if (isolatedDir == null) return id;
        var dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(isolatedDir));
        if (OperatingSystem.IsWindows()) dir = dir.ToUpperInvariant(); // ten sam folder niezależnie od wielkości liter
        return id + "-test-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dir)))[..8];
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int dwProcessId);

    public static bool TryBecomePrimary()
    {
        if (!OperatingSystem.IsWindows()) return TryLockFile();
        try
        {
            var mutex = new Mutex(true, @"Local\" + Id, out bool created);
            if (created) _mutex = mutex;
            else mutex.Dispose(); // zostawiony trzymałby nazwę także po zakończeniu tamtego programu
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
    /// Blokadę zwalnia system, gdy proces się zakończy (także po awarii). Program zwalnia ją też sam na końcu: wątek
    /// czekający na martwy serwer (sshfs) trzyma proces w jądrze, a następne uruchomienie czekałoby na niego 20 s.
    /// </summary>
    static bool TryLockFile()
    {
        try
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            var dir = !string.IsNullOrEmpty(runtime) && Directory.Exists(runtime) ? runtime : Path.GetTempPath();
            _lock = new FileStream(Path.Combine(dir, Id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => _lock?.Dispose();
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
    /// <remarks>False: nikt nie odebrał albo tamten program właśnie się zakończył - ten działa sam.</remarks>
    public static bool SendToPrimary(string message) => HandOver(() => SendTo(Id, message), TryBecomePrimary, PrimaryTimeout);

    /// <summary>
    /// Drugi start czeka na potok działającego programu: blokadę bierze on na samym początku, a potok otwiera dopiero
    /// z gotowym oknem (przy zimnym starcie kilka sekund). Krótsze czekanie kończyło się drugim programem obok
    /// i nadpisywaniem sobie nawzajem config.json. Gdy tamten się zamyka, przejmujemy blokadę zamiast czekać do końca.
    /// </summary>
    internal static bool HandOver(Func<bool> send, Func<bool> becomePrimary, TimeSpan limit)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (send()) return true;
            if (becomePrimary() || waiting.Elapsed > limit) return false;
            Thread.Sleep(100);
        }
    }

    static readonly TimeSpan PrimaryTimeout = TimeSpan.FromSeconds(20);

    // Linux: gniazdo leży w /tmp, gdzie nazwę może zająć inny użytkownik - bez tej opcji dostałby nasze ścieżki.
    // Windows: bez niej, bo wymagałaby też tego samego podniesienia uprawnień co działające okno.
    static PipeOptions Options => OperatingSystem.IsWindows() ? PipeOptions.None : PipeOptions.CurrentUserOnly;

    internal static bool SendTo(string id, string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", id, PipeDirection.Out, Options);
            client.Connect(500);
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1); // pozwól działającemu oknu wyjść na wierzch
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { NewLine = "\n" };
            writer.WriteLine(message);
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void StartServer(Action<string> onMessage) => StartServer(Id, onMessage);

    internal static void StartServer(string id, Action<string> onMessage)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(id, PipeDirection.In, 1, PipeTransmissionMode.Byte, Options);
                    server.WaitForConnection();
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    // Cała wiadomość, nie pierwsza linia: nazwa folderu może mieć nową linię albo spację na końcu.
                    var message = reader.ReadToEnd();
                    if (message.EndsWith('\n')) message = message[..^(message.EndsWith("\r\n", StringComparison.Ordinal) ? 2 : 1)];
                    onMessage(message);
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
    /// <param name="program">Inny plik programu (po aktualizacji); null: ten sam.</param>
    /// <param name="flags">Dodatkowe opcje dla nowego procesu.</param>
    public static void StartReplacement(string? program = null, params IEnumerable<string> flags)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(program ?? Environment.ProcessPath ?? throw new InvalidOperationException(L.T("Nie znam ścieżki programu.")))
        { UseShellExecute = false };
        psi.ArgumentList.Add(RestartFlag);
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        foreach (var flag in flags) psi.ArgumentList.Add(flag);
        System.Diagnostics.Process.Start(psi);
    }

    /// <summary>
    /// Na samym początku programu: przejście z folderu, w którym go uruchomiono, do folderu użytkownika. .NET szuka
    /// programu podanego samą nazwą najpierw w bieżącym folderze (jak Windows), dopiero potem w PATH - „explorer3000 .”
    /// w rozpakowanej paczce z plikiem „git” albo „pkexec” uruchomiłoby go. Zwraca argumenty ze ścieżkami względnymi
    /// istniejących plików i folderów zamienionymi na pełne.
    /// </summary>
    public static string[] LeaveStartDirectory(string[] args)
    {
        if (Environment.GetEnvironmentVariable(ConfigService.OverrideVariable) is { Length: > 0 } config && !Path.IsPathFullyQualified(config))
            Environment.SetEnvironmentVariable(ConfigService.OverrideVariable, Path.GetFullPath(config));
        var absolute = AbsoluteArguments(args, Environment.CurrentDirectory);
        try { Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        catch { } // brak folderu użytkownika - zostajemy, gdzie jesteśmy
        return absolute;
    }

    internal static string[] AbsoluteArguments(string[] args, string current) => args.Select((a, i) =>
    {
        if (i > 0 && args[i - 1] is RestartFlag or Sync.SyncRunner.Flag) return a; // wartość opcji (numer procesu, id zadania)
        if (a.Length == 0 || a.StartsWith('-') || Path.IsPathFullyQualified(a) || a.Contains("://")) return a;
        var full = Path.Combine(current, a);
        return File.Exists(full) || Directory.Exists(full) ? Path.GetFullPath(full) : a;
    }).ToArray();

    public static string? ExtractPath(IEnumerable<string> args)
    {
        foreach (var raw in args)
        {
            if (raw.StartsWith("--")) continue;
            // Cudzysłów i spacje na brzegach to śmieci tylko na Windows; na Linuksie są częścią nazwy.
            var a = OperatingSystem.IsWindows() ? raw.Trim().Trim('"') : raw;
            if (a.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(a, UriKind.Absolute, out var uri))
                a = uri.LocalPath;
            if (OperatingSystem.IsWindows() && a.Length == 2 && a[1] == ':') a += "\\";
            if (a.Length == 0) continue;
            // Względna wobec naszego folderu roboczego - działające okno ma swój.
            if (!a.Contains("://") && !a.StartsWith("::", StringComparison.Ordinal) && !a.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                try { a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)); }
                catch { } // dziwny napis zostaje, jak był
            }
            return a;
        }
        return null;
    }
}
