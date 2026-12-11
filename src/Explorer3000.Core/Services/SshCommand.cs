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
        if (host.Length == 0) return "Brak adresu hosta.";
        if (!SafeToken(host) || !host.All(ch => char.IsLetterOrDigit(ch) || ".-_:%".Contains(ch)))
            return $"Nieprawidłowy adres hosta: „{host}”. Dozwolone są litery, cyfry i znaki . - _ :";
        if (!string.IsNullOrEmpty(user) && !SafeToken(user))
            return $"Nieprawidłowa nazwa użytkownika: „{user}”. Nie może zaczynać się od „-” ani zawierać spacji i znaków sterujących.";
        return null;
    }

    static bool SafeToken(string s) => s.Length > 0 && s[0] != '-' && !s.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch));

    /// <summary>IPv6 w nawiasach („[::1]”) - ssh chce adres bez nawiasów.</summary>
    static string StripBrackets(string host) => host.Length > 2 && host[0] == '[' && host[^1] == ']' ? host[1..^1] : host;

    /// <summary>
    /// Argumenty ssh: <c>[-t] -p port [-i klucz] user@host [polecenie]</c>. Wołający najpierw sprawdza <see cref="Problem"/>
    /// (tu jeszcze raz - błędne dane to wyjątek, a nie uruchomienie).
    /// </summary>
    public static List<string> Args(string host, int port, string? user, string? keyPath, string? remoteCommand = null)
    {
        if (Problem(host, user) is { } problem) throw new ArgumentException(problem);
        host = StripBrackets(host.Trim());
        var a = new List<string>();
        if (remoteCommand != null) a.Add("-t");
        a.Add("-p");
        a.Add((port is > 0 and <= 65535 ? port : 22).ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(keyPath))
        {
            a.Add("-i");
            a.Add(keyPath);
        }
        a.Add(string.IsNullOrEmpty(user) ? host : user + "@" + host);
        if (remoteCommand != null) a.Add(remoteCommand);
        return a;
    }

    /// <summary>Napis w apostrofach dla powłoki POSIX: <c>it's</c> → <c>'it'\''s'</c>.</summary>
    public static string ShellQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>
    /// Polecenie dla serwera: przejdź do folderu i zostań w powłoce logowania.
    /// <paramref name="noDoubleQuotes"/>: wersja bez cudzysłowów dla Windows Terminal (wt.exe gubi cudzysłowy w argumentach).
    /// </summary>
    public static string CdCommand(string serverPath, bool noDoubleQuotes = false) =>
        "cd " + ShellQuote(string.IsNullOrEmpty(serverPath) ? "/" : serverPath) + (noDoubleQuotes ? " && exec $SHELL -l" : " && exec \"$SHELL\" -l");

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
            "\"$0\" \"$@\"; s=$?; if [ $s -eq 255 ]; then printf '\\n%s ' 'Połączenie nieudane. Enter zamyka okno.'; read _; fi; exit $s",
            sshProgram,
        };
        a.AddRange(sshArgs);
        return a;
    }
}
