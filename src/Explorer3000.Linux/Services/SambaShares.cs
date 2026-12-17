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
        : L.T($"Logowanie kontem Samby tego komputera: użytkownik {Environment.UserName} i hasło Samby (osobne od hasła systemu - ustaw je raz przyciskiem „Ustaw hasło Samby…” albo komendą: sudo smbpasswd -a {Environment.UserName}).");

    /// <summary>
    /// Ustawia hasło Samby bieżącego konta (dodaje konto Samby, gdy go nie ma) jako root przez pkexec -
    /// systemowe okno hasła administratora. Hasło idzie przez stdin (<c>smbpasswd -s</c>), nigdy w argumentach.
    /// Null = gotowe, inaczej komunikat.
    /// </summary>
    public static async Task<string?> SetPasswordAsync(string password)
    {
        var user = Environment.UserName;
        if (user.Length == 0 || user.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            return L.T($"Nietypowa nazwa konta ({user}) - ustaw hasło w terminalu: sudo smbpasswd -a {user}");
        if (password.Length == 0 || password.Any(c => c is '\n' or '\r' or '\0')) return L.T("Hasło nie może być puste ani zawierać znaku nowej linii.");
        if (!File.Exists("/usr/bin/smbpasswd")) return L.T("Brak programu smbpasswd - zainstaluj Sambę (sudo apt install samba) albo uruchom udostępnienie, żeby program ją ustawił.");
        if (!File.Exists("/usr/bin/pkexec")) return L.T($"Brak programu pkexec - ustaw hasło w terminalu: sudo smbpasswd -a {user}");
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/pkexec") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            // -a dodaje konto albo zmienia hasło istniejącego, -e włącza konto wyłączone wcześniej.
            foreach (var a in new[] { "/bin/sh", "-c", "/usr/bin/smbpasswd -a -s \"$1\" && /usr/bin/smbpasswd -e \"$1\" >/dev/null", "sh", user }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return L.T("Nie udało się uruchomić pkexec.");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            try
            {
                await p.StandardInput.WriteAsync(password + "\n" + password + "\n").ConfigureAwait(false);
                p.StandardInput.Close();
            }
            catch (IOException) { } // pkexec zakończony przed odczytem (anulowane okno hasła)
            await p.WaitForExitAsync().ConfigureAwait(false);
            await outTask.ConfigureAwait(false);
            var err = (await errTask.ConfigureAwait(false)).Trim();
            return p.ExitCode switch
            {
                0 => null,
                126 => L.T("Anulowano podawanie hasła."),
                127 => L.T("Brak uprawnień administratora."),
                _ => L.T($"Nie udało się ustawić hasła Samby (kod {p.ExitCode}): {err.Split('\n').LastOrDefault()}"),
            };
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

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
    const string FixScript = """
        set -e
        U="$1"
        if [ ! -x /usr/sbin/smbd ] || ! command -v net >/dev/null 2>&1; then DEBIAN_FRONTEND=noninteractive /usr/bin/apt-get install -y samba; fi
        getent group sambashare >/dev/null || /usr/sbin/groupadd --system sambashare
        mkdir -p /var/lib/samba/usershares
        chown root:sambashare /var/lib/samba/usershares
        chmod 1770 /var/lib/samba/usershares
        id -nG "$U" | tr ' ' '\n' | grep -qx sambashare || /usr/sbin/usermod -aG sambashare "$U"
        C=/etc/samba/smb.conf
        if [ -f "$C" ]; then
          if grep -Eq '^[[:space:]]*usershare max shares[[:space:]]*=[[:space:]]*0[[:space:]]*$' "$C"; then
            sed -i -E 's/^([[:space:]]*usershare max shares[[:space:]]*=[[:space:]]*)0[[:space:]]*$/\1100/' "$C"
          elif ! grep -Eq '^[[:space:]]*usershare max shares' "$C"; then
            sed -i '/^\[global\]/a \   usershare max shares = 100' "$C"
          fi
        fi
        systemctl enable smbd 2>/dev/null || true
        systemctl restart smbd
        """; // i18n: bez tłumaczenia

    /// <summary>
    /// Włącza udziały użytkowników jako root (pkexec - systemowe okno hasła). Null = gotowe, inaczej komunikat.
    /// Po naprawie udział zwykle działa od razu (<see cref="Net"/> użyje sg); system bez sg wymaga ponownego logowania.
    /// </summary>
    public static async Task<string?> FixAsync()
    {
        var user = Environment.UserName;
        if (user.Length == 0 || user.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            return L.T($"Nietypowa nazwa konta ({user}) - użyj komend z instrukcji.");
        if (!File.Exists("/usr/bin/pkexec")) return L.T("Brak programu pkexec - użyj komend z instrukcji w terminalu.");
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/pkexec") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "/bin/sh", "-c", FixScript, "sh", user }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return L.T("Nie udało się uruchomić pkexec.");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync().ConfigureAwait(false);
            await outTask.ConfigureAwait(false);
            var err = (await errTask.ConfigureAwait(false)).Trim();
            return p.ExitCode switch
            {
                0 => null,
                126 => L.T("Anulowano podawanie hasła."),
                127 => L.T("Brak uprawnień administratora."),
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
