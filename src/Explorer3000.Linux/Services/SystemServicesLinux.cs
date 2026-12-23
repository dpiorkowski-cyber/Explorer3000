using System.Diagnostics;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Usługi plików ustawione w Linuksie poza programem: udziały Samby (smb.conf i udziały użytkownika, np. z Nemo),
/// vsftpd, ProFTPD, serwer SSH, eksporty NFS. Tylko odczyt plików konfiguracji i <c>systemctl is-active</c> -
/// bez hasła administratora. Zatrzymanie / uruchomienie usługi przez pkexec (systemowe okno hasła).
/// </summary>
public sealed class SystemServicesLinux : ISystemServiceScanner
{
    public IReadOnlyList<SystemService> Scan()
    {
        var list = new List<SystemService>();
        // Jedno wywołanie systemctl dla wszystkich usług (stan każdej w osobnym wierszu).
        string[] units = { "smbd", "vsftpd", "proftpd", "ssh", "ssh.socket", "sshd", "nfs-server" };
        var state = ActiveStates(units);
        bool? Active(params string[] names) =>
            names.Any(n => state.TryGetValue(n, out var s) && s == "active") ? true
            : names.All(n => !state.ContainsKey(n)) ? null : false;

        bool samba = File.Exists("/usr/sbin/smbd");
        if (samba && Read("/etc/samba/smb.conf") is { } conf)
            list.AddRange(SystemServices.SmbConf(conf, Active("smbd")));
        if (samba)
        {
            var (code, info, _) = SambaShares.Net("usershare", "info");
            if (code == 0) list.AddRange(SystemServices.Usershares(info, Active("smbd")).Where(u => list.All(x => x.Key != u.Key)));
        }
        if (File.Exists("/usr/sbin/vsftpd") && Read("/etc/vsftpd.conf") is { } vs)
        {
            var v = SystemServices.Vsftpd(vs);
            v.Running = Active("vsftpd");
            list.Add(v);
        }
        if (File.Exists("/usr/sbin/proftpd") && Read("/etc/proftpd/proftpd.conf") is { } pro)
        {
            var p = SystemServices.Proftpd(pro, Read("/etc/proftpd/tls.conf"));
            p.Running = Active("proftpd");
            list.Add(p);
        }
        if (File.Exists("/usr/sbin/sshd") && File.Exists("/etc/ssh/sshd_config"))
        {
            // Ubuntu 24.04 / Mint 22: ssh.socket (start przy pierwszym połączeniu), starsze: ssh.service.
            var s = SystemServices.Sshd(SshdLines("/etc/ssh/sshd_config", 0), units: new[] { "ssh.socket", "ssh" });
            s.Running = Active("ssh", "ssh.socket", "sshd");
            list.Add(s);
        }
        if (Read("/etc/exports") is { } exports && File.Exists("/usr/sbin/exportfs"))
            list.AddRange(SystemServices.Exports(exports, Active("nfs-server")));
        return list;
    }

    static string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    /// <summary>sshd_config z plikami „Include” w miejscu dyrektywy (wzorzec * w nazwie pliku, ścieżki względne od /etc/ssh).</summary>
    static IEnumerable<string> SshdLines(string path, int depth)
    {
        if (depth > 4 || Read(path) is not { } text) yield break;
        var scope = "Match all"; // blok, w którym stoi „Include”
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (!t.StartsWith("Include ", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("Include\t", StringComparison.OrdinalIgnoreCase))
            {
                if (t.StartsWith("Match ", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Match\t", StringComparison.OrdinalIgnoreCase)) scope = t;
                yield return line;
                continue;
            }
            foreach (var pattern in t[8..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var full = pattern.StartsWith('/') ? pattern : "/etc/ssh/" + pattern;
                var dir = Path.GetDirectoryName(full)!;
                var name = Path.GetFileName(full);
                IEnumerable<string> files;
                try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, name).OrderBy(f => f, StringComparer.Ordinal) : Enumerable.Empty<string>(); }
                catch { files = Enumerable.Empty<string>(); }
                foreach (var f in files)
                {
                    foreach (var l in SshdLines(f, depth + 1)) yield return l;
                    yield return scope; // jak sshd: „Match” z dołączonego pliku kończy się razem z nim
                }
            }
        }
    }

    /// <summary>Stan usług z <c>systemctl is-active</c>; nieznana usługa = brak wpisu.</summary>
    static Dictionary<string, string> ActiveStates(string[] units)
    {
        var d = new Dictionary<string, string>();
        var (code, output, _) = SambaShares.Run("systemctl", new[] { "is-active" }.Concat(units).ToArray());
        if (code == -2) return d;
        var lines = output.Split('\n');
        for (int i = 0; i < units.Length && i < lines.Length; i++)
        {
            var s = lines[i].Trim();
            if (s is "active" or "inactive" or "activating" or "deactivating" or "failed" or "reloading") d[units[i]] = s;
            // „unknown” (Debian) i inne = usługi nie ma
        }
        // systemctl zwraca „inactive” także dla nieistniejących - sprawdzenie, czy plik usługi jest znany.
        var (c2, list, _) = SambaShares.Run("systemctl", new[] { "list-unit-files", "--no-legend", "--no-pager" }.Concat(units.Select(u => u.Contains('.') ? u : u + ".service")).ToArray());
        if (c2 is 0 or 1)
        {
            var known = list.Split('\n').Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "").ToHashSet();
            foreach (var u in units)
                if (!known.Contains(u.Contains('.') ? u : u + ".service") && !(d.TryGetValue(u, out var s) && s == "active")) d.Remove(u);
        }
        return d;
    }

    public async Task<string?> SetRunningAsync(SystemService s, bool run)
    {
        if (s.Units.Count == 0) return L.T("Tej usługi nie da się zatrzymać z programu.");
        if (!File.Exists("/usr/bin/pkexec")) return L.T($"Brak programu pkexec - w terminalu: sudo systemctl {(run ? "enable --now" : "disable --now")} {string.Join(' ', s.Units)}");
        if (s.Units.Any(u => u.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '@')))) return L.T("Nietypowa nazwa usługi.");
        // Zatrzymanie razem z autostartem (inaczej wraca po restarcie): wszystkie po kolei. Uruchomienie: pierwsza,
        // która się uda (ssh.socket albo ssh.service - obie naraz biłyby się o port). Na końcu: czy któraś działa.
        var all = string.Join(' ', s.Units);
        var script = (run
                ? "(" + string.Join(" || ", s.Units.Select(u => $"systemctl enable --now {u}")) + ") 2>&1"
                : string.Join("; ", s.Units.Select(u => $"systemctl disable --now {u} 2>&1")))
            + $"; systemctl is-active {all} | grep -qx active"; // i18n: bez tłumaczenia
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/pkexec") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "/bin/sh", "-c", script }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return L.T("Nie udało się uruchomić pkexec.");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync().ConfigureAwait(false);
            var output = (await outTask.ConfigureAwait(false)).Trim();
            await errTask.ConfigureAwait(false);
            if (p.ExitCode == 126) return L.T("Anulowano podawanie hasła.");
            if (p.ExitCode == 127) return L.T("Brak uprawnień administratora.");
            // is-active: 0 = działa. Uruchamianie wymaga 0, zatrzymanie - nie-zera.
            bool active = p.ExitCode == 0;
            if (active == run) return null;
            var last = output.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(3);
            return (run ? L.T("Usługa nie wystartowała.") : L.T("Usługa nadal działa.")) + "\n" + string.Join("\n", last);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
