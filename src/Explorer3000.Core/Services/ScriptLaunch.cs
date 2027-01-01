using System.Text;

namespace Explorer3000.Services;

/// <summary>
/// Uruchamianie skryptów i programów z panelu ulubionych (i terminali w ogóle): argumenty zawsze jako lista
/// (<c>ProcessStartInfo.ArgumentList</c>), nigdy sklejone w polecenie powłoki. Tu tylko logika bez systemu
/// (dzielenie argumentów, kolejność terminali, listy argv) - uruchamia warstwa Linux / Windows.
/// </summary>
public static class ScriptLaunch
{
    // ---------------------------------------------------------- argumenty

    /// <summary>
    /// Dzieli tekst argumentów jak powłoka, ale bez jej interpretacji: spacje rozdzielają, '…' to tekst dosłowny,
    /// "…" też (w środku \" \\ \$ \` jak w sh), \ poza cudzysłowem bierze następny znak dosłownie. Nie ma zmiennych,
    /// gwiazdek ani średników - "$HOME" zostaje napisem "$HOME". Pusty cudzysłów daje pusty argument.
    /// <paramref name="backslashEscapes"/> = false (Windows): \ to zwykły znak (ścieżki C:\…).
    /// </summary>
    public static bool TrySplitArgs(string? text, out List<string> args, out string? error, bool backslashEscapes = true)
    {
        args = new List<string>();
        error = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        var cur = new StringBuilder();
        bool inArg = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\'')
            {
                int end = text.IndexOf('\'', i + 1);
                if (end < 0)
                {
                    error = L.T("Brak zamykającego apostrofu (').");
                    return false;
                }
                cur.Append(text, i + 1, end - i - 1);
                inArg = true;
                i = end;
            }
            else if (c == '"')
            {
                inArg = true;
                int j = i + 1;
                for (; j < text.Length && text[j] != '"'; j++)
                {
                    if (backslashEscapes && text[j] == '\\' && j + 1 < text.Length && "\"\\$`".Contains(text[j + 1])) j++;
                    cur.Append(text[j]);
                }
                if (j >= text.Length)
                {
                    error = L.T("Brak zamykającego cudzysłowu (\").");
                    return false;
                }
                i = j;
            }
            else if (c == '\\' && backslashEscapes)
            {
                inArg = true;
                if (i + 1 < text.Length) cur.Append(text[++i]);
                else cur.Append(c);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inArg) args.Add(cur.ToString());
                cur.Clear();
                inArg = false;
            }
            else
            {
                cur.Append(c);
                inArg = true;
            }
        }
        if (inArg) args.Add(cur.ToString());
        return true;
    }

    /// <summary><see cref="TrySplitArgs"/>; błąd składni = <see cref="FormatException"/> z opisem do pokazania.</summary>
    public static List<string> SplitArgs(string? text, bool backslashEscapes = true) =>
        TrySplitArgs(text, out var args, out var error, backslashEscapes) ? args : throw new FormatException(error);

    // ---------------------------------------------------------- terminale Linuksa

    /// <summary>
    /// Kolejność szukania terminala: najpierw wybrany w ustawieniach, w KDE konsole (x-terminal-emulator bywa
    /// tam czymś innym), potem <see cref="SshCommand.LinuxTerminals"/>. Bez powtórzeń.
    /// </summary>
    public static List<string> TerminalOrder(string? currentDesktop, string? preferred)
    {
        var order = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferred)) order.Add(preferred.Trim());
        if (currentDesktop != null && currentDesktop.Split(':').Any(d => d.Equals("KDE", StringComparison.OrdinalIgnoreCase)))
            order.Add("konsole");
        foreach (var t in SshCommand.LinuxTerminals)
            if (!order.Contains(t)) order.Add(t);
        return order;
    }

    /// <summary>
    /// Polecenie w terminalu z pauzą na końcu: pusta linia, „Skończone, kod (0 = bez błędu): N” i czekanie na Enter,
    /// żeby okno nie znikało razem z wynikiem. Teksty i polecenie idą jako parametry pozycyjne sh, nie są
    /// wklejane w skrypt (apostrof w tłumaczeniu ani w ścieżce nic nie zepsuje).
    /// </summary>
    /// <param name="onlyOnError">Udane polecenie zamyka okno od razu.</param>
    public static List<string> WithPauseAtEnd(IReadOnlyList<string> command, bool onlyOnError = false)
    {
        var a = new List<string>
        {
            "sh", "-c",
            "m1=$1; m2=$2; shift 2; \"$@\"; kod=$?; " + (onlyOnError ? "[ $kod = 0 ] && exit; " : "") + "printf '\\n%s %s\\n%s ' \"$m1\" \"$kod\" \"$m2\"; read -r _; exit $kod",
            "sh",
            L.T("Skończone, kod (0 = bez błędu):"),
            L.T("Enter zamyka okno…"),
        };
        a.AddRange(command);
        return a;
    }

    /// <summary>
    /// Argumenty procesu niezależnego od Explorer3000: przez <c>systemd-run --user --scope</c> (własna jednostka,
    /// <paramref name="unit"/>; null = bez systemd), potem <c>setsid</c> (nowa sesja - zamknięcie terminala, z którego
    /// ruszył Explorer3000, nic mu nie zrobi) i sh, które podmienia stdin na /dev/null, a stdout i stderr na
    /// <paramref name="log"/> (null = /dev/null) i robi exec. Wszystkie trzy wykonują exec, więc PID pierwszego procesu
    /// to PID uruchomionego programu, a kod wyjścia jest jego kodem.
    /// </summary>
    /// <param name="systemdVersion">Wersja systemd (<see cref="ParseSystemdVersion"/>; 0 = nieznana).</param>
    public static List<string> Detached(IReadOnlyList<string> command, string? unit, string? log, int systemdVersion)
    {
        var a = new List<string>();
        if (unit != null)
        {
            a.AddRange(["systemd-run", "--user", "--scope", "--quiet", "--collect", "--unit=" + unit]);
            // Od 254 systemd-run rozwija w poleceniu ${X}, $X i $$ - plik „${X}.sh” uruchomiłby się jako „.sh”, a argument
            // „$HOME” zostałby podmieniony. Starsze wersje w trybie --scope niczego nie rozwijają i opcji nie znają.
            if (systemdVersion >= 254) a.Add("--expand-environment=no");
            a.Add("--");
        }
        a.AddRange(["setsid", "--", "sh", "-c", "exec \"$@\" </dev/null >>\"$0\" 2>&1", log ?? "/dev/null"]);
        a.AddRange(command);
        return a;
    }

    /// <summary>
    /// Czy polecenie można oddać systemd-run. Przy nieznanej wersji (0) nie wiadomo, czy trzeba wyłączyć rozwijanie „$”,
    /// więc polecenie z „$” idzie wtedy bez systemd - tam nic go nie zmieni.
    /// </summary>
    public static bool FitsUnit(IEnumerable<string> command, int systemdVersion) =>
        systemdVersion > 0 || !command.Any(a => a.Contains('$'));

    /// <summary>Numer wersji z „systemd-run --version” („systemd 262 (262.2-1-arch)” → 262); 0 = nieznany.</summary>
    public static int ParseSystemdVersion(string? output)
    {
        var m = System.Text.RegularExpressions.Regex.Match(output ?? "", @"^systemd (\d+)", System.Text.RegularExpressions.RegexOptions.Multiline);
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : 0;
    }

    /// <summary>Nazwa jednostki systemd dla uruchomienia: explorer3000-run-nazwa-xxxxxxxx (tylko bezpieczne znaki).</summary>
    public static string UnitName(string name, string unique)
    {
        var sb = new StringBuilder();
        foreach (var ch in name)
        {
            if (sb.Length >= 32) break;
            sb.Append(ch < 128 && (char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.') ? ch : '_');
        }
        return $"explorer3000-run-{sb}-{unique}";
    }

    /// <summary>Ostatnie niepuste linie wyniku (do powiadomienia), najwyżej <paramref name="maxChars"/> znaków.</summary>
    public static string Tail(string output, int lines = 5, int maxChars = 400)
    {
        var all = output.Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList();
        var text = string.Join("\n", all.Skip(Math.Max(0, all.Count - lines)));
        return text.Length > maxChars ? "…" + text[^maxChars..] : text;
    }
}
