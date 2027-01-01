using System.Globalization;

namespace Explorer3000.Services;

/// <summary>
/// Polecenie ssh dla terminala systemowego (sekcja „Hosty”, „Terminal SSH tutaj”). Zawsze jako lista argumentów
/// (<c>ProcessStartInfo.ArgumentList</c>), nigdy sklejony napis. Haseł tu nie ma: ssh pyta o nie w terminalu
/// i używa systemowego known_hosts. Adres i użytkownik są sprawdzane, bo mogą pochodzić z importu
/// (np. „-oProxyCommand=…” jako adres byłoby opcją ssh).
/// </summary>
public static class SshCommand
{
    /// <summary>Opis problemu z adresem albo użytkownikiem; null = można uruchomić.</summary>
    public static string? Problem(string? host, string? user)
    {
        host = StripBrackets(host?.Trim() ?? "");
        if (host.Length == 0) return L.T("Brak adresu hosta.");
        if (!SafeToken(host) || !host.All(ch => char.IsLetterOrDigit(ch) || ".-_:%".Contains(ch)))
            return L.T($"Nieprawidłowy adres hosta: „{host}”. Dozwolone są litery, cyfry i znaki . - _ :");
        if (!string.IsNullOrEmpty(user) && !SafeToken(user))
            return L.T($"Nieprawidłowa nazwa użytkownika: „{user}”. Nie może zaczynać się od „-” ani zawierać spacji i znaków sterujących.");
        return null;
    }

    static bool SafeToken(string s) => s.Length > 0 && s[0] != '-' && !s.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch));

    /// <summary>IPv6 w nawiasach („[::1]”) - ssh chce adres bez nawiasów.</summary>
    static string StripBrackets(string host) => host.Length > 2 && host[0] == '[' && host[^1] == ']' ? host[1..^1] : host;

    /// <summary>
    /// Argumenty ssh: <c>[-t] -p port [-i klucz] user@host [polecenie]</c>. Wołający najpierw sprawdza <see cref="Problem"/>
    /// (tu jeszcze raz - błędne dane to wyjątek, a nie uruchomienie).
    /// </summary>
    /// <param name="passwordLogin">Logowanie hasłem: bez <c>-i</c> i z <c>-o PubkeyAuthentication=no</c> (klucze agenta też pominięte).</param>
    public static List<string> Args(string host, int port, string? user, string? keyPath, string? remoteCommand = null, bool passwordLogin = false)
    {
        if (Problem(host, user) is { } problem) throw new ArgumentException(problem);
        host = StripBrackets(host.Trim());
        var a = new List<string>();
        if (remoteCommand != null) a.Add("-t");
        a.Add("-p");
        a.Add((port is > 0 and <= 65535 ? port : 22).ToString(CultureInfo.InvariantCulture));
        if (passwordLogin)
        {
            a.Add("-o");
            a.Add("PubkeyAuthentication=no");
        }
        else if (!string.IsNullOrWhiteSpace(keyPath))
        {
            a.Add("-i");
            a.Add(keyPath);
        }
        a.Add(string.IsNullOrEmpty(user) ? host : user + "@" + host);
        if (remoteCommand != null) a.Add(remoteCommand);
        return a;
    }

    /// <summary>
    /// Napis w apostrofach dla powłoki POSIX: <c>it's</c> → <c>'it'\''s'</c>. Tak samo czyta go fish (bywa powłoką
    /// logowania na serwerze): rozwija w apostrofach <c>\'</c> i <c>\\</c>, więc ukośnik wsteczny też idzie poza apostrofy
    /// - inaczej folder o nazwie z „\'” zamykał cudzysłów i reszta nazwy wykonywała się jako polecenie.
    /// </summary>
    public static string ShellQuote(string s)
    {
        var q = new System.Text.StringBuilder("'");
        foreach (var ch in s)
            if (ch == '\'') q.Append("'\\''");
            else if (ch == '\\') q.Append("'\\\\'");
            else q.Append(ch);
        return q.Append('\'').ToString();
    }

    /// <summary>
    /// Polecenie dla serwera: przejdź do folderu i zostań w powłoce logowania.
    /// <paramref name="noDoubleQuotes"/>: wersja bez cudzysłowów dla Windows Terminal (wt.exe gubi cudzysłowy w argumentach).
    /// </summary>
    public static string CdCommand(string serverPath, bool noDoubleQuotes = false) =>
        "cd " + ShellQuote(string.IsNullOrEmpty(serverPath) ? "/" : serverPath) + (noDoubleQuotes ? " && exec $SHELL -l" : " && exec \"$SHELL\" -l");

    // ---------------------------------------------------------- known_hosts (terminal)

    /// <summary>Nazwa hosta w known_hosts: „adres” dla portu 22, „[adres]:port” dla innych.</summary>
    public static string KnownHostsName(string host, int port)
    {
        host = StripBrackets(host.Trim());
        return port is 22 or <= 0 or > 65535 ? host : $"[{host}]:{port.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Argumenty ssh-keygen: odciski kluczy hosta z known_hosts (działa też z zahaszowanymi nazwami).</summary>
    public static List<string> KnownHostsLookupArgs(string host, int port) => ["-l", "-F", KnownHostsName(host, port)];

    /// <summary>Argumenty ssh-keygen: usunięcie wszystkich kluczy hosta z known_hosts (kopia w known_hosts.old).</summary>
    public static List<string> KnownHostsRemoveArgs(string host, int port) => ["-R", KnownHostsName(host, port)];

    /// <summary>
    /// Klucze hosta zapamiętane przez systemowe ssh (known_hosts użytkownika): typ i odcisk. Null = brak ssh-keygen
    /// albo nieprawidłowy adres. Nie w wątku UI.
    /// </summary>
    public static List<(string Type, string Fingerprint)>? KnownHostKeys(string? keygen, string host, int port)
    {
        if (keygen == null || Problem(host, null) != null) return null;
        var (code, output) = RunKeygen(keygen, KnownHostsLookupArgs(host, port));
        return code == 0 ? ParseKnownHosts(output) : new List<(string, string)>(); // 1 = brak wpisu albo brak pliku
    }

    /// <summary>Usuwa klucze hosta z known_hosts (ssh-keygen -R, kopia w known_hosts.old). Zwraca opis błędu albo null.</summary>
    public static string? ForgetKnownHost(string keygen, string host, int port)
    {
        if (Problem(host, null) is { } problem) return problem;
        try
        {
            var (code, output) = RunKeygen(keygen, KnownHostsRemoveArgs(host, port));
            return code == 0 ? null : output.Trim() is { Length: > 0 } o ? o : L.T($"Program ssh-keygen zgłosił błąd i nie podał przyczyny (kod {code}). Spróbuj jeszcze raz.");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    static (int Code, string Output) RunKeygen(string exe, IEnumerable<string> args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException(L.T("Nie udało się uruchomić ssh-keygen."));
        p.StandardInput.Close();
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(10000))
        {
            try { p.Kill(); } catch { }
            throw new TimeoutException(L.T("ssh-keygen nie odpowiada."));
        }
        return (p.ExitCode, output + err.Result);
    }

    /// <summary>Wynik <c>ssh-keygen -l -F</c>: linie „nazwa TYP SHA256:…” (komentarze „#” pominięte) → (typ, odcisk).</summary>
    public static List<(string Type, string Fingerprint)> ParseKnownHosts(string output)
    {
        var list = new List<(string, string)>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 && parts[2].Contains(':')) list.Add((parts[1], parts[2]));
        }
        return list;
    }

    // ---------------------------------------------------------- Windows Terminal

    /// <summary>
    /// Argumenty wt.exe: nowa karta z tytułem hosta i ssh w środku. Średnik rozdziela polecenia wt, więc jest
    /// poprzedzany „\”. Null, gdy któryś argument ma cudzysłów (wt by go zgubił) - wtedy zwykła konsola z ssh.exe.
    /// </summary>
    public static List<string>? WindowsTerminalArgs(string title, string sshExe, IReadOnlyList<string> sshArgs)
    {
        if (sshArgs.Any(a => a.Contains('"')) || sshExe.Contains('"')) return null;
        static string Esc(string s) => s.Replace(";", "\\;");
        var a = new List<string> { "-w", "0", "new-tab", "--title", Esc(title.Replace('"', '\'')), "--suppressApplicationTitle", Esc(sshExe) };
        a.AddRange(sshArgs.Select(Esc));
        return a;
    }

    // ---------------------------------------------------------- terminale Linuksa

    /// <summary>Terminale w kolejności szukania (pierwszy znaleziony w PATH).</summary>
    public static readonly string[] LinuxTerminals =
    [
        "x-terminal-emulator", "gnome-terminal", "mate-terminal", "xfce4-terminal", "konsole", "tilix", "kitty", "alacritty", "xterm",
    ];

    /// <summary>
    /// Nazwa terminala z pliku, na który wskazuje x-terminal-emulator (np. <c>gnome-terminal.wrapper</c> → <c>gnome-terminal</c>).
    /// Null, gdy nieznany - wtedy zostaje składnia Debiana „x-terminal-emulator -e program argumenty”.
    /// </summary>
    public static string? KnownTerminal(string fileName)
    {
        var n = fileName.EndsWith(".wrapper", StringComparison.Ordinal) ? fileName[..^".wrapper".Length] : fileName;
        return LinuxTerminals.Skip(1).FirstOrDefault(t => t == n);
    }

    /// <summary>
    /// Argumenty terminala, który ma uruchomić <paramref name="command"/> (program i jego argumenty) w nowym oknie.
    /// Każdy terminal ma inną składnię; tilix bierze polecenie jako jeden napis (dzielony jak w powłoce).
    /// </summary>
    public static List<string> TerminalArgs(string terminal, string title, IReadOnlyList<string> command)
    {
        var a = new List<string>();
        switch (terminal)
        {
            case "gnome-terminal":
                a.AddRange(["--title", title, "--"]);
                a.AddRange(command);
                break;
            case "mate-terminal":
            case "xfce4-terminal":
                a.AddRange(["--title", title, "-x"]);
                a.AddRange(command);
                break;
            case "konsole":
                a.Add("-e");
                a.AddRange(command);
                break;
            case "tilix":
                a.AddRange(["--title", title, "-e", string.Join(" ", command.Select(ShellQuote))]);
                break;
            case "kitty":
                a.AddRange(["--title", title]);
                a.AddRange(command);
                break;
            case "alacritty":
                a.AddRange(["--title", title, "-e"]);
                a.AddRange(command);
                break;
            case "xterm":
                a.AddRange(["-T", title, "-e"]);
                a.AddRange(command);
                break;
            default: // x-terminal-emulator nieznanego rodzaju: składnia z zasad Debiana
                a.Add("-e");
                a.AddRange(command);
                break;
        }
        return a;
    }

    /// <summary>
    /// ssh w powłoce sh: gdy połączenie się nie uda (kod 255), okno czeka na Enter, żeby było widać błąd.
    /// Argumenty ssh idą jako parametry pozycyjne ("$@"), nie są wklejane w skrypt.
    /// </summary>
    public static List<string> WithPauseOnError(string sshProgram, IReadOnlyList<string> sshArgs)
    {
        var a = new List<string>
        {
            "sh", "-c",
            // Komunikat jest tłumaczony, więc idzie przez ShellQuote (apostrof w tłumaczeniu nie złamie skryptu).
            "\"$0\" \"$@\"; s=$?; if [ $s -eq 255 ]; then printf '\\n%s ' " + ShellQuote(L.T("Połączenie nieudane. Enter zamyka okno.")) +
            "; read _; fi; exit $s",
            sshProgram,
        };
        a.AddRange(sshArgs);
        return a;
    }
}
