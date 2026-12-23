using System.Net;
using System.Text.RegularExpressions;

namespace Explorer3000.Services.Sharing;

/// <summary>Rodzaj usługi systemowej, przez którą inne komputery mogą sięgać do plików.</summary>
public enum SystemServiceKind { Smb, Ftp, Ssh, Nfs }

/// <summary>
/// Udostępnienie albo serwer plików ustawiony w systemie poza Explorer3000 (udział Samby / Windows, vsftpd,
/// serwer SSH, eksport NFS). Program tylko go pokazuje; udział SMB może przejąć (<see cref="Adoptable"/>),
/// usługę zatrzymać i uruchomić (<see cref="Units"/>).
/// </summary>
public sealed class SystemService
{
    /// <summary>Stały klucz (np. „smb:Muzyka”, „ftp:vsftpd”) - do rozwinięć i porównań między odczytami.</summary>
    public string Key { get; init; } = "";
    public SystemServiceKind Kind { get; init; }
    /// <summary>Nazwa na liście: nazwa udziału albo programu serwera.</summary>
    public string Name { get; init; } = "";
    /// <summary>Folder (null = nie jeden folder, opis w <see cref="PathNote"/>).</summary>
    public string? Path { get; init; }
    /// <summary>Opis zamiast folderu, np. „katalogi domowe użytkowników”.</summary>
    public string? PathNote { get; init; }
    public int Port { get; init; }
    /// <summary>Dodatkowe porty dla zapory (np. tryb pasywny FTP „40000:40100”).</summary>
    public string? ExtraPorts { get; init; }
    /// <summary>Działa teraz (usługa uruchomiona); null = nie wiadomo.</summary>
    public bool? Running { get; set; }
    /// <summary>Skąd program o tym wie, np. „/etc/vsftpd.conf”.</summary>
    public string Source { get; init; } = "";
    /// <summary>Usługi systemu do zatrzymania / uruchomienia (systemd albo usługi Windows); pusto = brak.</summary>
    public IReadOnlyList<string> Units { get; init; } = Array.Empty<string>();
    /// <summary>Udział SMB, który program może przejąć (zarządzać nim jak swoim).</summary>
    public bool Adoptable { get; init; }
    public bool ReadOnly { get; init; } = true;
    public bool Guest { get; init; }
    /// <summary>Uwagi o bezpieczeństwie (np. hasła jawnym tekstem) - wyróżnione.</summary>
    public List<string> Warnings { get; } = new();
    /// <summary>Zwykłe informacje (np. zapis włączony, logowanie hasłem).</summary>
    public List<string> Info { get; } = new();

    public string Where => Path ?? PathNote ?? "";
}

/// <summary>Odczyt usług systemu - implementacja zależy od systemu (<see cref="SystemServices.Scanner"/>).</summary>
public interface ISystemServiceScanner
{
    /// <summary>Pełny odczyt (poza wątkiem UI; może uruchamiać programy, nie pyta o hasło).</summary>
    IReadOnlyList<SystemService> Scan();

    /// <summary>Zatrzymuje (i wyłącza autostart) albo uruchamia usługę - z hasłem administratora. Null = gotowe, inaczej komunikat.</summary>
    Task<string?> SetRunningAsync(SystemService s, bool run);
}

/// <summary>Ostatni odczyt usług systemu i jego odświeżanie (pasek boczny pokazuje grupę „Z systemu”).</summary>
public static class SystemServices
{
    public static ISystemServiceScanner? Scanner { get; set; }

    static IReadOnlyList<SystemService> _list = Array.Empty<SystemService>();
    static Task? _running;
    static readonly object Lock = new();

    public static IReadOnlyList<SystemService> List => _list;

    /// <summary>Po każdym odczycie (dowolny wątek).</summary>
    public static event Action? Changed;

    /// <summary>Odczyt w tle; równoczesne wywołania czekają na ten sam odczyt.</summary>
    public static Task RefreshAsync()
    {
        lock (Lock)
        {
            if (_running is { IsCompleted: false } t) return t;
            if (Scanner is not { } scanner) return Task.CompletedTask;
            return _running = Task.Run(() =>
            {
                try { _list = scanner.Scan(); }
                catch { _list = Array.Empty<SystemService>(); }
                Changed?.Invoke();
            });
        }
    }

    public static string KindName(SystemServiceKind k) => k switch
    {
        SystemServiceKind.Smb => "SMB",
        SystemServiceKind.Ftp => "FTP",
        SystemServiceKind.Ssh => L.T("SSH / SFTP"),
        _ => "NFS",
    };

    /// <summary>Adresy dla innych urządzeń w sieci lokalnej.</summary>
    public static IReadOnlyList<string> Addresses(SystemService s, IReadOnlyList<LanAddress>? lan = null)
    {
        lan ??= LanAddresses.Get();
        var ips = lan.Select(a => a.Address.ToString()).ToList();
        return s.Kind switch
        {
            SystemServiceKind.Smb when OperatingSystem.IsWindows() =>
                new[] { $@"\\{Environment.MachineName}\{s.Name}" }.Concat(ips.Select(ip => $@"\\{ip}\{s.Name}")).ToList(),
            SystemServiceKind.Smb => ips.Select(ip => $"smb://{ip}/{Uri.EscapeDataString(s.Name)}").ToList(),
            SystemServiceKind.Ftp => ips.Select(ip => $"ftp://{ip}" + (s.Port == 21 ? "" : $":{s.Port}")).ToList(),
            SystemServiceKind.Ssh => ips.Select(ip => $"sftp://{ip}" + (s.Port == 22 ? "" : $":{s.Port}")).ToList(),
            _ => s.Path != null ? ips.Select(ip => $"{ip}:{s.Path}").ToList() : new List<string>(),
        };
    }

    /// <summary>Porty TCP usługi (dla zapory).</summary>
    public static string Ports(SystemService s) => s.Kind switch
    {
        SystemServiceKind.Smb => "139,445",
        SystemServiceKind.Nfs => "111,2049",
        _ => s.ExtraPorts != null ? $"{s.Port},{s.ExtraPorts}" : s.Port.ToString(),
    };

    /// <summary>Komenda otwierająca porty usługi tylko dla sieci lokalnej: ufw na Linuksie, netsh na Windows.</summary>
    public static string FirewallCommand(SystemService s, IReadOnlyList<LanAddress>? lan = null)
    {
        var ports = Ports(s);
        if (OperatingSystem.IsWindows())
            return $"netsh advfirewall firewall add rule name=\"{KindName(s.Kind)} {s.Name}\" dir=in action=allow protocol=TCP localport={ports.Replace(':', '-')} remoteip=localsubnet profile=private"; // i18n: bez tłumaczenia
        return ShareEdit.UfwCommand(ports, lan);
    }

    /// <summary>Podpowiedź wiersza.</summary>
    public static string Tooltip(SystemService s)
    {
        var lines = new List<string>
        {
            KindName(s.Kind) + (s.Kind is SystemServiceKind.Ftp or SystemServiceKind.Ssh ? L.T($", port {s.Port}") : "") + " - " + s.Where,
            s.Running switch { true => L.T("Działa"), false => L.T("Zatrzymane"), _ => L.T("Stan nieznany") },
            L.T($"Ustawione w systemie: {s.Source}"),
        };
        lines.AddRange(s.Warnings.Select(w => "⚠ " + w));
        lines.AddRange(s.Info.Select(i => "• " + i));
        return string.Join("\n", lines);
    }

    /// <summary>Okno „Szczegóły i adresy”: podpowiedź wiersza i adresy dla innych urządzeń.</summary>
    public static string Details(SystemService s, IReadOnlyList<LanAddress>? lan = null)
    {
        var text = Tooltip(s);
        var addresses = Addresses(s, lan);
        if (addresses.Count > 0) text += "\n\n" + L.T("Adresy:") + "\n" + string.Join("\n", addresses);
        return text;
    }

    /// <summary>Usługę da się zatrzymać / uruchomić z programu (udziały SMB nie: zatrzymanie Samby zabrałoby wszystkie).</summary>
    public static bool CanToggle(SystemService s) => s.Kind != SystemServiceKind.Smb && s.Units.Count > 0 && s.Running != null;

    public static string StopQuestion(SystemService s) =>
        (s.Kind == SystemServiceKind.Nfs
            ? L.T("Zatrzymać serwer NFS? Wszystkie eksporty NFS tego komputera przestaną działać.")
            : L.T($"Zatrzymać {s.Name}? Inne urządzenia stracą dostęp przez {KindName(s.Kind)}."))
        + "\n\n" + L.T("Usługa nie uruchomi się też po restarcie systemu - do ponownego „Uruchom usługę”. Potrzebne hasło administratora.");

    /// <summary>Pytanie przed przejęciem udziału SMB (co się zmieni).</summary>
    public static string AdoptQuestion(SystemService s) =>
        L.T($"Przejąć udział „{s.Name}” ({s.Where}) do Explorer3000?")
        + "\n\n" + (OperatingSystem.IsWindows()
            ? L.T("Program utworzy go na nowo jako swój, z ustawieniami z następnego okna. Dostęp przez sieć dostanie tylko Twoje konto - inne konta, które miały dostęp do tego udziału, go stracą.")
            : L.T("Program utworzy go na nowo jako swój, z ustawieniami z następnego okna (logowanie kontem Samby albo gość)."))
        + "\n\n" + L.T("Potem zarządzasz nim w „Udostępnione” jak każdym udostępnieniem programu.");

    // ---- Odczyt plików konfiguracji (czyste funkcje - testowane bez systemu).

    static bool Yes(string? v) => v != null && (v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" || v.Equals("on", StringComparison.OrdinalIgnoreCase));

    /// <summary>„klucz=wartość” (vsftpd); ostatnie wystąpienie wygrywa, # = komentarz.</summary>
    public static Dictionary<string, string> KeyValues(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            d[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return d;
    }

    /// <summary>vsftpd: port, folder, szyfrowanie, dostęp anonimowy (wartości domyślne jak w vsftpd 3).</summary>
    public static SystemService Vsftpd(string text, string source = "/etc/vsftpd.conf")
    {
        var c = KeyValues(text);
        string? Get(string k) => c.TryGetValue(k, out var v) ? v : null;
        int port = int.TryParse(Get("listen_port"), out var p) && p is > 0 and < 65536 ? p : 21;
        bool anon = Get("anonymous_enable") is { } a ? Yes(a) : true;
        bool local = Yes(Get("local_enable"));
        bool ssl = Yes(Get("ssl_enable"));
        bool forceLogin = Get("force_local_logins_ssl") is { } fl ? Yes(fl) : true;
        bool forceData = Get("force_local_data_ssl") is { } fd ? Yes(fd) : true;
        bool write = Yes(Get("write_enable"));
        var root = Get("local_root");
        string? extra = int.TryParse(Get("pasv_min_port"), out var lo) && int.TryParse(Get("pasv_max_port"), out var hi) && lo > 0 && hi >= lo ? $"{lo}:{hi}" : null;
        var s = new SystemService
        {
            Key = "ftp:vsftpd", Kind = SystemServiceKind.Ftp, Name = "vsftpd", Port = port, ExtraPorts = extra,
            Path = local && root != null ? root : !local && anon ? Get("anon_root") ?? "/srv/ftp" : null,
            PathNote = local && root == null ? L.T("katalogi domowe użytkowników") : null,
            Source = source, Units = new[] { "vsftpd" }, ReadOnly = !write,
        };
        if (!ssl) s.Warnings.Add(L.T("Bez szyfrowania: hasła i pliki idą przez sieć jawnym tekstem."));
        else if (local && !(forceLogin && forceData)) s.Warnings.Add(L.T("Szyfrowanie (FTPS) nieobowiązkowe: klient może połączyć się bez niego."));
        if (anon) s.Warnings.Add(L.T("Logowanie anonimowe (bez hasła)."));
        if (local) s.Info.Add(L.T("Logowanie kontami tego komputera."));
        if (write) s.Info.Add(L.T("Zapis włączony."));
        if (ssl) s.Info.Add(L.T("Obsługuje FTPS (AUTH TLS)."));
        return s;
    }

    /// <summary>„Dyrektywa wartość” (sshd, proftpd): pierwsze wystąpienie wygrywa (jak w sshd), # = komentarz.</summary>
    public static Dictionary<string, List<string>> Directives(IEnumerable<string> lines)
    {
        var d = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == '<') continue;
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (!d.TryGetValue(parts[0], out var list)) d[parts[0]] = list = new List<string>();
            list.Add(parts[1].Trim().Trim('"'));
        }
        return d;
    }

    /// <summary>
    /// sshd: wiersze z dołączonymi plikami (Include) już na swoim miejscu. Pierwsza wartość wygrywa, tylko „Port”
    /// może być kilka razy (pierwszy na liście).
    /// </summary>
    public static SystemService Sshd(IEnumerable<string> lines, string source = "/etc/ssh/sshd_config", IReadOnlyList<string>? units = null)
    {
        var all = lines.ToList();
        var d = Directives(all);
        string? First(string k) => d.TryGetValue(k, out var l) ? l[0] : null;
        int port = int.TryParse(First("Port"), out var p) && p is > 0 and < 65536 ? p : 22; // i18n: bez tłumaczenia
        var s = new SystemService
        {
            Key = "ssh", Kind = SystemServiceKind.Ssh, Name = OperatingSystem.IsWindows() ? "OpenSSH Server" : "OpenSSH (sshd)", Port = port,
            PathNote = L.T("cały system (konta tego komputera)"), Source = source, Units = units ?? new[] { "ssh" }, ReadOnly = false,
        };
        // „Tylko kluczem” wolno napisać wyłącznie na podstawie części globalnej: wiersz w bloku Match dotyczy wybranych.
        var everyone = Directives(OutsideMatch(all));
        bool passwords = !everyone.TryGetValue("PasswordAuthentication", out var pa) || Yes(pa[0]);
        var root = First("PermitRootLogin") ?? "prohibit-password";
        if (passwords && Yes(root)) s.Warnings.Add(L.T("Logowanie jako root hasłem."));
        s.Info.Add(passwords ? L.T("Logowanie hasłem i kluczem.") : L.T("Logowanie tylko kluczem."));
        s.Info.Add(L.T("Pliki przez SFTP (szyfrowane)."));
        return s;
    }

    /// <summary>Wiersze sshd_config obowiązujące wszystkich: bez bloków „Match” (do końca pliku albo „Match all”).</summary>
    static IEnumerable<string> OutsideMatch(IEnumerable<string> lines)
    {
        bool match = false;
        foreach (var line in lines)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0 && parts[0].Equals("Match", StringComparison.OrdinalIgnoreCase))
                match = parts.Length < 2 || !parts[1].Equals("all", StringComparison.OrdinalIgnoreCase);
            else if (!match) yield return line;
        }
    }

    /// <summary>proftpd: port, folder startowy, TLS (z tls.conf, jeśli podany).</summary>
    public static SystemService Proftpd(string text, string? tlsText = null, string source = "/etc/proftpd/proftpd.conf")
    {
        var d = Directives(text.Split('\n').Concat((tlsText ?? "").Split('\n')));
        string? First(string k) => d.TryGetValue(k, out var l) ? l[0] : null;
        int port = int.TryParse(First("Port"), out var p) && p is > 0 and < 65536 ? p : 21; // i18n: bez tłumaczenia
        // „DefaultRoot ~ !ftpadmin”: po folderze (w cudzysłowie, gdy ma spacje) może stać lista grup - z surowego wiersza.
        var root = text.Split('\n').Select(l => Regex.Match(l.Trim(), @"^DefaultRoot\s+(?:""([^""]*)""|(\S+))", RegexOptions.IgnoreCase))
            .FirstOrDefault(m => m.Success) is { } dr ? dr.Groups[1].Success ? dr.Groups[1].Value : dr.Groups[2].Value : null;
        bool tls = Yes(First("TLSEngine"));
        var required = First("TLSRequired");
        string? extra = First("PassivePorts")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 2 } pp ? $"{pp[0]}:{pp[1]}" : null;
        var s = new SystemService
        {
            Key = "ftp:proftpd", Kind = SystemServiceKind.Ftp, Name = "ProFTPD", Port = port, ExtraPorts = extra,
            Path = root is { } r && r != "~" ? r : null,
            PathNote = root is null or "~" ? L.T("katalogi domowe użytkowników") : null,
            Source = source, Units = new[] { "proftpd" }, ReadOnly = false,
        };
        if (!tls) s.Warnings.Add(L.T("Bez szyfrowania: hasła i pliki idą przez sieć jawnym tekstem."));
        else if (!(Yes(required) || string.Equals(required, "auth+data", StringComparison.OrdinalIgnoreCase)))
            s.Warnings.Add(L.T("Szyfrowanie (FTPS) nieobowiązkowe: klient może połączyć się bez niego."));
        s.Info.Add(L.T("Logowanie kontami tego komputera."));
        return s;
    }

    /// <summary>Plik INI Samby (smb.conf albo wynik „net usershare info”): sekcja → klucz → wartość.</summary>
    public static List<(string Section, Dictionary<string, string> Values)> Ini(string text)
    {
        var list = new List<(string, Dictionary<string, string>)>();
        Dictionary<string, string>? cur = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[' && line.EndsWith(']'))
            {
                cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                list.Add((line[1..^1].Trim(), cur));
                continue;
            }
            int eq = line.IndexOf('=');
            if (cur == null || eq <= 0) continue;
            cur[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return list;
    }

    /// <summary>Udziały z smb.conf (bez [global], drukarek i wyłączonych); <paramref name="running"/> = stan smbd.</summary>
    public static List<SystemService> SmbConf(string text, bool? running, string source = "/etc/samba/smb.conf")
    {
        var list = new List<SystemService>();
        var sections = Ini(text);
        // Jak Samba: parametr wpisany w [global] obowiązuje każdy udział, który nie ma własnego (np. „guest ok”).
        var global = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, v) in sections)
            if (name.Equals("global", StringComparison.OrdinalIgnoreCase))
                foreach (var (k, value) in v) global[k] = value;
        foreach (var (name, v) in sections)
        {
            if (name.Equals("global", StringComparison.OrdinalIgnoreCase) || name.Equals("printers", StringComparison.OrdinalIgnoreCase)
                || name.Equals("print$", StringComparison.OrdinalIgnoreCase)) continue;
            string? Get(params string[] keys) => keys.Select(k => v.TryGetValue(k, out var x) ? x : null).FirstOrDefault(x => x != null);
            if (Yes(Get("printable", "print ok")) || Get("available") is { } av && !Yes(av)) continue;
            bool homes = name.Equals("homes", StringComparison.OrdinalIgnoreCase);
            static bool? ReadOnlyOf(Dictionary<string, string> d) =>
                d.TryGetValue("read only", out var r) ? Yes(r)
                : d.TryGetValue("writable", out var w) || d.TryGetValue("writeable", out w) || d.TryGetValue("write ok", out w) ? !Yes(w) : null;
            bool ro = ReadOnlyOf(v) ?? ReadOnlyOf(global) ?? true;
            bool guest = Yes(Get("guest ok", "public") ?? (global.TryGetValue("guest ok", out var g) || global.TryGetValue("public", out g) ? g : null));
            var s = new SystemService
            {
                Key = "smb:" + name, Kind = SystemServiceKind.Smb, Name = name, Running = running,
                Path = homes ? null : Get("path"), PathNote = homes ? L.T("katalogi domowe użytkowników") : null,
                Source = source, Units = new[] { "smbd" }, ReadOnly = ro, Guest = guest,
            };
            AddSmbNotes(s);
            list.Add(s);
        }
        return list;
    }

    /// <summary>Wynik „net usershare info” (udziały bieżącego konta, np. z Nemo) - bez udziałów Explorer3000.</summary>
    public static List<SystemService> Usershares(string text, bool? running)
    {
        var list = new List<SystemService>();
        foreach (var (name, v) in Ini(text))
        {
            if (SmbNames.IsOurs(v.GetValueOrDefault("comment"))) continue;
            var acl = v.GetValueOrDefault("usershare_acl") ?? "";
            bool ro = !acl.Split(',').Any(e => e.EndsWith(":F", StringComparison.OrdinalIgnoreCase));
            var s = new SystemService
            {
                Key = "smb:" + name, Kind = SystemServiceKind.Smb, Name = name, Running = running, Path = v.GetValueOrDefault("path"),
                Source = L.T("udział użytkownika Samby (np. z Nemo)"), Units = new[] { "smbd" }, Adoptable = true,
                ReadOnly = ro, Guest = Yes(v.GetValueOrDefault("guest_ok")) || v.GetValueOrDefault("guest_ok") == "y",
            };
            AddSmbNotes(s);
            list.Add(s);
        }
        return list;
    }

    public static void AddSmbNotes(SystemService s)
    {
        if (s.Guest) s.Warnings.Add(L.T("Gość bez hasła."));
        s.Info.Add(s.ReadOnly ? L.T("Tylko odczyt.") : L.T("Odczyt i zapis."));
    }

    /// <summary>/etc/exports: folder i klienci; ostrzeżenia przy „*” i no_root_squash.</summary>
    public static List<SystemService> Exports(string text, bool? running, string source = "/etc/exports")
    {
        var list = new List<SystemService>();
        foreach (var raw in text.Replace("\\\n", " ").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            string path;
            string rest;
            if (line[0] == '"')
            {
                int end = line.IndexOf('"', 1);
                if (end < 0) continue;
                path = line[1..end];
                rest = line[(end + 1)..].Trim();
            }
            else
            {
                var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                path = parts[0];
                rest = parts.Length > 1 ? parts[1] : "";
            }
            // „#” zaczyna komentarz do końca wiersza - także po liście klientów.
            if (rest.IndexOf('#') is var hash and >= 0) rest = rest[..hash];
            var clients = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            // Także opcje domyślne przed klientami: „/srv -rw,sync klient”.
            bool rw = clients.Any(c => c.Contains("(rw", StringComparison.Ordinal) || c.Contains(",rw", StringComparison.Ordinal)
                                       || c.StartsWith('-') && c[1..].Split(',').Contains("rw"));
            var s = new SystemService
            {
                Key = "nfs:" + path, Kind = SystemServiceKind.Nfs, Name = System.IO.Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } n ? n : path,
                Path = path, Running = running, Source = source, Units = new[] { "nfs-server" }, ReadOnly = !rw,
            };
            var hosts = clients.Where(c => !c.StartsWith('-')).ToList();
            if (hosts.Count == 0 || hosts.Any(c => c.StartsWith('*') || c.StartsWith('(')))
                s.Warnings.Add(L.T("Dostępny z każdego adresu (*)."));
            if (clients.Any(c => c.Contains("no_root_squash", StringComparison.Ordinal)))
                s.Warnings.Add(L.T("no_root_squash: root z innego komputera jest rootem także tutaj."));
            s.Info.Add(L.T($"Klienci: {(clients.Length > 0 ? string.Join(" ", clients) : "*")}"));
            s.Info.Add(rw ? L.T("Odczyt i zapis.") : L.T("Tylko odczyt."));
            s.Info.Add(L.T("Bez haseł: dostęp według adresu komputera."));
            list.Add(s);
        }
        return list;
    }

    /// <summary>Udział Windows z odczytu PowerShella (uprawnienia „konto|prawo|Allow/Deny”).</summary>
    public static SystemService WindowsShare(string name, string path, IEnumerable<string> access)
    {
        var grants = access.Select(a => a.Split('|')).Where(a => a.Length >= 3 && a[2].Equals("Allow", StringComparison.OrdinalIgnoreCase)).ToList();
        bool ro = !grants.Any(a => a[1] is "Full" or "Change");
        var s = new SystemService
        {
            Key = "smb:" + name, Kind = SystemServiceKind.Smb, Name = name, Path = path, Running = true,
            Source = L.T("udział Windows"), Units = new[] { "LanmanServer" }, Adoptable = true, ReadOnly = ro,
        };
        if (grants.Any(a => a[0].EndsWith("\\Everyone", StringComparison.OrdinalIgnoreCase) || a[0] is "Everyone" or "Wszyscy" || a[0].EndsWith("\\Wszyscy", StringComparison.OrdinalIgnoreCase)))
            s.Info.Add(L.T("Dostęp: Wszyscy (każde konto z hasłem)."));
        else if (grants.Count > 0)
            s.Info.Add(L.T($"Dostęp: {string.Join(", ", grants.Select(a => a[0]))}"));
        s.Info.Add(ro ? L.T("Tylko odczyt.") : L.T("Odczyt i zapis."));
        return s;
    }

    /// <summary>Port nasłuchuje na tym komputerze (bez uprawnień administratora).</summary>
    public static bool Listening(int port)
    {
        try
        {
            return System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);
        }
        catch { return false; }
    }
}
