using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Udział SMB na Linuksie przez Sambę: <c>net usershare</c> - bez roota, jak „Udostępnianie” w Nemo. Wymaga pakietu
/// <c>samba</c> i członkostwa w grupie <c>sambashare</c>; brak = komunikat z gotową komendą. Opis udziału
/// „Explorer3000 &lt;id&gt;” odróżnia nasze udziały od cudzych.
/// </summary>
/// <summary>Brak w konfiguracji Samby, który program umie naprawić (<see cref="SambaShares.FixAsync"/>).</summary>
public sealed class SambaSetupException(string message) : ShareException(message);

public sealed class SambaShares : ISystemShares
{
    public string? Validate(SharedFolder share) => null;

    public string LoginHelp(SharedFolder share) => share.Login == ShareLogin.Guest
        ? L.T("Gość bez hasła - tylko odczyt. Uwaga: Windows 10 i 11 blokują dostęp gościa do udziałów - do połączeń z Windows wybierz „Konto tego komputera”.")
        : L.T($"Logowanie kontem Samby tego komputera: użytkownik {SmbNames.LoginName(App.Config.SambaLogin)} i hasło Samby (osobne od hasła systemu - ustawia je „Skonfiguruj logowanie…”).");

    const string Group = "sambashare";
    const string UsershareDir = "/var/lib/samba/usershares";
    const string Smbd = "/usr/sbin/smbd";

    /// <summary>Jest serwer Samby (pakiet samba), a nie tylko polecenie net z samba-common-bin.</summary>
    static bool ServerInstalled => File.Exists(Smbd);

    internal static (int Code, string Out, string Err) Net(params string[] args)
    {
        // Konto dopisane do grupy sambashare w tej sesji (np. naprawą z programu) - bez ponownego logowania:
        // sg uruchamia polecenie z tą grupą, bo konto jest jej członkiem w /etc/group.
        if (InGroupFile() && !InSessionGroup() && File.Exists("/usr/bin/sg"))
            return Run("/usr/bin/sg", Group, "-c", "net " + string.Join(' ', args.Select(Quote)));
        return Run("net", args);
    }

    internal static (int Code, string Out, string Err) Run(string program, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000))
            {
                try { p.Kill(); } catch { }
                return (-1, "", L.T("Samba nie odpowiedziała w ciągu 15 s."));
            }
            var err = errTask.Result.Trim();
            // sg bez programu net zwraca 127 z „net: not found”
            if (program != "net" && p.ExitCode == 127 && err.Contains("not found", StringComparison.OrdinalIgnoreCase)) return (-2, "", "");
            return (p.ExitCode, outTask.Result.Trim(), err);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-2, "", "");
        }
    }

    /// <summary>Argument dla powłoki w apostrofach (nazwa, ścieżka i opis udziału mogą mieć spacje i znaki specjalne).</summary>
    internal static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>Konto dopisane do grupy, ale ta sesja jej nie ma, a systemu bez sg nie da się obejść - trzeba się zalogować od nowa.</summary>
    public static bool NeedsRelogin => InGroupFile() && !InSessionGroup() && !File.Exists("/usr/bin/sg");

    /// <summary>Konto jest w grupie sambashare według /etc/group (może jeszcze nie w tej sesji).</summary>
    static bool InGroupFile()
    {
        try
        {
            var line = File.ReadLines("/etc/group").FirstOrDefault(l => l.StartsWith(Group + ":", StringComparison.Ordinal));
            return line != null && line.Split(':').Last().Split(',').Contains(Environment.UserName);
        }
        catch { return false; }
    }

    /// <summary>Grupa sambashare jest w uprawnieniach tego procesu (sesja po zalogowaniu albo po newgrp).</summary>
    static bool InSessionGroup()
    {
        var (code, output, _) = Run("id", "-nG");
        return code == 0 && output.Split(' ').Contains(Group);
    }

    static ShareException Explain(int code, string output)
    {
        if (code == -2)
            return new SambaSetupException(L.T("Brak Samby (polecenie net) - pakiet samba nie jest zainstalowany."));
        var lower = output.ToLowerInvariant();
        // Sam samba-common-bin (net) bez serwera albo smbd zatrzymany: net nie zamieni „Everyone” na SID
        // i zgłasza odmowę połączenia.
        // i18n: bez tłumaczenia
        if (!ServerInstalled || lower.Contains("smbd is not running") || lower.Contains("to a sid"))
            return new SambaSetupException(ServerInstalled
                ? L.T($"Serwer Samby (smbd) nie działa.\n\n{output}")
                : L.T($"Brak serwera Samby (smbd) - jest tylko polecenie net, pakiet samba nie jest zainstalowany.\n\n{output}"));
        // i18n: bez tłumaczenia
        if (lower.Contains("permission denied") || lower.Contains("not allowed") || lower.Contains("do not have permission") || lower.Contains(Group))
            return NeedsRelogin
                ? new ShareException(L.T($"Twoje konto jest już w grupie {Group}, ale ta zmiana działa dopiero w nowej sesji. Wyloguj się i zaloguj ponownie (albo uruchom komputer od nowa), potem uruchom udostępnienie."))
                : new SambaSetupException(L.T($"Twoje konto nie może tworzyć udziałów Samby - nie jest w grupie {Group}.\n\n{output}"));
        if (lower.Contains("cannot open usershare directory") || lower.Contains("enable user sharing"))
            return new SambaSetupException(L.T($"Samba nie ma katalogu udziałów użytkowników ({UsershareDir}) - udostępnianie przez użytkowników nie jest jeszcze włączone w tym systemie.\n\n{output}"));
        if (lower.Contains("currently disabled") || lower.Contains("max shares"))
            return new SambaSetupException(L.T($"Samba ma wyłączone udziały użytkowników (usershare max shares = 0).\n\n{output}"));
        return new ShareException(output.Length > 0 ? output : L.T($"Samba zakończyła się kodem {code}."));
    }

    /// <summary>
    /// Komendy, które włączają udziały użytkowników (to samo robi <see cref="FixAsync"/> z oknem hasła): Samba,
    /// grupa i katalog udziałów, konto w grupie, <c>usershare max shares</c> w smb.conf.
    /// </summary>
    public static string FixCommands() =>
        string.Join("\n",
            "sudo apt install samba",
            $"sudo groupadd -f {Group}",
            $"sudo mkdir -p {UsershareDir}",
            $"sudo chown root:{Group} {UsershareDir}",
            $"sudo chmod 1770 {UsershareDir}",
            $"sudo usermod -aG {Group} {Environment.UserName}",
            "sudo sed -i '/^\\[global\\]/a \\   usershare max shares = 100' /etc/samba/smb.conf", // i18n: bez tłumaczenia
            "sudo systemctl enable smbd",
            "sudo systemctl restart smbd");

    // Skrypt dla roota: stałe ścieżki programów, użytkownik jako argument ($1), nic z wejścia użytkownika w treści.
    // smbd restartowany tylko po zmianie (instalacja, smb.conf) albo gdy nie działa - restart zrywa połączenia innych.
    internal const string FixScript = """
        set -e
        U="$1"
        R=0
        if [ ! -x /usr/sbin/smbd ] || ! command -v net >/dev/null 2>&1; then DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get install -y samba </dev/null; R=1; fi
        getent group sambashare >/dev/null || /usr/sbin/groupadd --system sambashare
        mkdir -p /var/lib/samba/usershares
        chown root:sambashare /var/lib/samba/usershares
        chmod 1770 /var/lib/samba/usershares
        id -nG "$U" | tr ' ' '\n' | grep -qx sambashare || /usr/sbin/usermod -aG sambashare "$U"
        C=/etc/samba/smb.conf
        if [ -f "$C" ]; then
          if grep -Eq '^[[:space:]]*usershare max shares[[:space:]]*=[[:space:]]*0[[:space:]]*$' "$C"; then
            sed -i -E 's/^([[:space:]]*usershare max shares[[:space:]]*=[[:space:]]*)0[[:space:]]*$/\1100/' "$C"; R=1
          elif ! grep -Eq '^[[:space:]]*usershare max shares' "$C"; then
            sed -i '/^\[global\]/a \   usershare max shares = 100' "$C"; R=1
          fi
        fi
        systemctl enable smbd 2>/dev/null || true
        if [ "$R" = 1 ] || ! systemctl is-active --quiet smbd; then systemctl restart smbd; fi
        """; // i18n: bez tłumaczenia

    // Kreator logowania: hasło z pierwszej linii stdin (przed instalacją, która nie dostaje stdin), potem naprawa
    // i konto Samby z tym hasłem (-a dodaje albo zmienia, -e włącza wyłączone).
    // $2 = nazwa logowania (inna niż konto = wiersz „konto = nazwa” w pliku username map; ta sama = wiersz usunięty).
    // Plik: ten z „username map” w smb.conf, a bez takiego wpisu własny programu (dopisany do [global], restart).
    // Nazwa innego konta tego komputera odrzucona (kod 3) - mapowanie zabrałoby mu logowanie do Samby.
    // $3 = 1: rozłączenie zalogowanych tym kontem (Samba nie zrywa sesji po zmianie hasła - Windows dalej by wchodził
    // starym), po zmianie hasła albo nazwy.
    internal const string SetupScript = "IFS= read -r P\n" + FixScript + """

        L="${2:-$U}"
        if [ "$L" != "$U" ] && getent passwd "$L" >/dev/null; then exit 3; fi
        M=$(sed -n -E 's/^[[:space:]]*username map[[:space:]]*=[[:space:]]*//p' "$C" | head -n 1)
        if [ -z "$M" ] && [ "$L" != "$U" ]; then
          M=/etc/samba/explorer3000-users.map
          sed -i "/^\[global\]/a \   username map = $M" "$C"
          systemctl restart smbd
        fi
        if [ -n "$M" ]; then
          touch "$M"
          awk -v p="$U = " 'index($0, p) != 1' "$M" > "$M.tmp"
          if [ "$L" != "$U" ]; then echo "$U = $L" >> "$M.tmp"; fi
          cat "$M.tmp" > "$M"
          rm -f "$M.tmp"
        fi
        printf '%s\n%s\n' "$P" "$P" | /usr/bin/smbpasswd -a -s "$U" >/dev/null
        /usr/bin/smbpasswd -e "$U" >/dev/null
        if [ "${3:-0}" = 1 ]; then
          smbstatus -p 2>/dev/null | awk -v u="$U" '$2 == u && $1 ~ /^[0-9]+$/ { print $1 }' | while read -r S; do kill "$S" 2>/dev/null || true; done
        fi
        exit 0
        """; // i18n: bez tłumaczenia

    /// <summary>
    /// Włącza udziały użytkowników jako root (pkexec - systemowe okno hasła). Null = gotowe, inaczej komunikat.
    /// Po naprawie udział zwykle działa od razu (<see cref="Net"/> użyje sg); system bez sg wymaga ponownego logowania.
    /// </summary>
    public static Task<string?> FixAsync() => RunRootAsync(FixScript, null);

    /// <summary>
    /// Kreator logowania: jedno okno hasła administratora - Samba gotowa na udziały (jak <see cref="FixAsync"/>) i konto
    /// Samby bieżącego użytkownika z podanym hasłem. Hasło przez stdin, nigdy w argumentach. Null = gotowe.
    /// </summary>
    public static Task<string?> SetupLoginAsync(string password, string login, bool disconnect)
    {
        if (password.Length == 0 || password.Any(c => c is '\n' or '\r' or '\0')) return Task.FromResult<string?>(L.T("Hasło nie może być puste ani zawierać znaku nowej linii."));
        if (login != Environment.UserName && SmbNames.LoginNameError(login) is { } bad) return Task.FromResult<string?>(bad);
        return RunRootAsync(SetupScript, password + "\n", login, disconnect ? "1" : "0");
    }

    static async Task<string?> RunRootAsync(string script, string? input, params string[] extra)
    {
        var user = Environment.UserName;
        if (user.Length == 0 || user.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            return L.T($"Nietypowa nazwa konta ({user}) - użyj komend z instrukcji.");
        if (!File.Exists("/usr/bin/pkexec")) return L.T("Brak programu pkexec - użyj komend z instrukcji w terminalu.");
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/pkexec") { UseShellExecute = false, RedirectStandardInput = input != null, RedirectStandardOutput = true, RedirectStandardError = true };
            // Źródło zbudowane z końcami linii CRLF (checkout na Windows) dałoby skrypt z \r - powłoka by go nie przyjęła.
            foreach (var a in new[] { "/bin/sh", "-c", script.Replace("\r", ""), "sh", user }.Concat(extra)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return L.T("Nie udało się uruchomić pkexec.");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (input != null)
            {
                try
                {
                    await p.StandardInput.WriteAsync(input).ConfigureAwait(false);
                    p.StandardInput.Close();
                }
                catch (IOException) { } // pkexec zakończony przed odczytem (anulowane okno hasła)
            }
            await p.WaitForExitAsync().ConfigureAwait(false);
            await outTask.ConfigureAwait(false);
            var err = (await errTask.ConfigureAwait(false)).Trim();
            return p.ExitCode switch
            {
                0 => null,
                126 => L.T("Anulowano podawanie hasła."),
                127 => L.T("Brak uprawnień administratora."),
                3 when extra.Length > 0 => L.T($"Nazwa logowania {extra[0]} to nazwa innego konta na tym komputerze - wybierz inną."),
                _ => L.T($"Naprawa nie powiodła się (kod {p.ExitCode}): {err.Split('\n').LastOrDefault()}"),
            };
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
    /// <summary>Nazwa udziału (spacje dozwolone - sprawdzone z net usershare).</summary>
    static string ShareName(SharedFolder s) => s.Name.Trim();

    public void Start(SharedFolder share)
    {
        var name = ShareName(share);
        var (code, info, _) = Net("usershare", "info", name);
        if (code == -2) throw Explain(code, "");
        if (code == 0 && share.ReplaceSystemShare != name && !info.Contains(SmbNames.Comment(share), StringComparison.Ordinal) && info.Contains("comment="))
        {
            var comment = info.Split('\n').FirstOrDefault(l => l.StartsWith("comment=", StringComparison.Ordinal))?[8..];
            if (!SmbNames.IsOurs(comment))
                throw new ShareException(L.T($"Udział o nazwie „{name}” już jest w systemie (nie z Explorer3000) - zmień nazwę udostępnienia."));
        }
        var acl = "Everyone:" + (share.ReadOnly ? "R" : "F");
        var guest = share.Login == ShareLogin.Guest ? "guest_ok=y" : "guest_ok=n";
        var r = Net("usershare", "add", name, share.Path, SmbNames.Comment(share), acl, guest);
        if (r.Code != 0) throw Explain(r.Code, (r.Err + "\n" + r.Out).Trim());
        if (!IsActive(share)) throw new ShareException(L.T("Udział SMB nie powstał (Samba nie zgłosiła błędu)."));
        // Przejęty udział pod inną nazwą: stary usunięty dopiero teraz, gdy nowy działa.
        if (share.ReplaceSystemShare is { } old && old != name) Net("usershare", "delete", old);
    }

    public void Stop(SharedFolder share)
    {
        if (!IsActive(share)) return;
        var r = Net("usershare", "delete", ShareName(share));
        if (r.Code != 0) throw Explain(r.Code, (r.Err + "\n" + r.Out).Trim());
    }

    public bool IsActive(SharedFolder share)
    {
        var (code, info, _) = Net("usershare", "info", ShareName(share));
        return code == 0 && info.Contains(SmbNames.Comment(share), StringComparison.Ordinal);
    }

    public IReadOnlyList<string> Addresses(SharedFolder share, IReadOnlyList<LanAddress> lan)
    {
        var name = ShareName(share);
        var escaped = Uri.EscapeDataString(name);
        var list = new List<string> { $"smb://{Environment.MachineName.ToLowerInvariant()}.local/{escaped}" };
        list.AddRange(lan.Select(a => $"smb://{a.Address}/{escaped}"));
        list.AddRange(lan.Select(a => $@"\\{a.Address}\{name}"));
        return list;
    }
}
