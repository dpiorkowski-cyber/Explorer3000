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
public sealed class SambaShares : ISystemShares
{
    public string? Validate(SharedFolder share) => null;

    public string LoginHelp(SharedFolder share) => share.Login == ShareLogin.Guest
        ? L.T("Gość bez hasła - tylko odczyt.")
        : L.T($"Logowanie kontem Samby tego komputera: użytkownik {Environment.UserName} i hasło Samby (osobne od hasła systemu - ustaw je raz komendą: sudo smbpasswd -a {Environment.UserName}).");

    static (int Code, string Out, string Err) Net(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("net") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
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
            return (p.ExitCode, outTask.Result.Trim(), errTask.Result.Trim());
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-2, "", "");
        }
    }

    static ShareException Explain(int code, string output)
    {
        if (code == -2)
            return new ShareException(L.T("Brak Samby (polecenie net). Zainstaluj ją: sudo apt install samba - potem uruchom udostępnienie jeszcze raz."));
        var lower = output.ToLowerInvariant();
        if (lower.Contains("permission denied") || lower.Contains("not allowed") || lower.Contains("sambashare"))
            return new ShareException(L.T($"Twoje konto nie może tworzyć udziałów Samby. Dodaj je do grupy sambashare: sudo usermod -aG sambashare {Environment.UserName} - potem wyloguj się i zaloguj ponownie.\n\n{output}"));
        if (lower.Contains("currently disabled") || lower.Contains("max shares"))
            return new ShareException(L.T($"Samba ma wyłączone udziały użytkownika (usershare). Włącz je raz: w /etc/samba/smb.conf, w sekcji [global], usuń # przed „usershare max shares = 100” (albo dopisz tę linię) - np. sudo nano /etc/samba/smb.conf.\n\n{output}"));
        return new ShareException(output.Length > 0 ? output : L.T($"Samba zakończyła się kodem {code}."));
    }

    /// <summary>Nazwa udziału (spacje dozwolone - sprawdzone z net usershare).</summary>
    static string ShareName(SharedFolder s) => s.Name.Trim();

    public void Start(SharedFolder share)
    {
        var name = ShareName(share);
        var (code, info, _) = Net("usershare", "info", name);
        if (code == -2) throw Explain(code, "");
        if (code == 0 && !info.Contains(SmbNames.Comment(share), StringComparison.Ordinal) && info.Contains("comment="))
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
