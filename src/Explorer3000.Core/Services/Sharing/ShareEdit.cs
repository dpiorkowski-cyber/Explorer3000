using System.Net;
using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Wspólna logika okna udostępnienia i sekcji „Udostępnione” (Windows i Linux): sprawdzenie pól, nazwy, opisy,
/// komenda zapory dla Linuksa.
/// </summary>
public static class ShareEdit
{
    public static string ProtocolName(ShareProtocol p) => p switch
    {
        ShareProtocol.Ftps => "FTPS",
        ShareProtocol.Smb => "SMB",
        _ => "HTTPS",
    };

    /// <summary>Czy sposób działa na tej platformie (SMB wymaga obsługi udziałów systemowych).</summary>
    public static bool Available(ShareProtocol p) => p != ShareProtocol.Smb || ShareManager.System != null;

    /// <summary>Krótki opis protokołu do okna (kto się połączy i czym).</summary>
    public static string ProtocolHelp(ShareProtocol p) => p switch
    {
        ShareProtocol.Ftps => L.T("Dla komputerów: FileZilla, WinSCP, Explorer3000 (Hosty), menedżer plików Linuksa. Szyfrowane, działa, dopóki działa Explorer3000."),
        ShareProtocol.Smb => L.T("Udział systemowy (jak w Eksploratorze Windows i Nemo): dysk sieciowy na innych komputerach. Działa także po zamknięciu programu - do zatrzymania."),
        _ => L.T("Dla telefonów i telewizorów: strona w przeglądarce, logowanie hasłem albo kodem QR. Szyfrowane, działa, dopóki działa Explorer3000."),
    };

    /// <summary>Nazwa domyślna: nazwa folderu (dla dysku sama litera albo „/”).</summary>
    public static string DefaultName(string path)
    {
        var t = path.TrimEnd('\\', '/');
        var name = System.IO.Path.GetFileName(t);
        if (name.Length > 0) return name;
        return t.Length > 0 ? t.TrimEnd(':') : "/";
    }

    /// <summary>Użytkownik domyślny: nazwa konta bez znaków spoza ASCII (klienci FTP różnie je kodują).</summary>
    public static string DefaultUser()
    {
        var sb = new StringBuilder();
        foreach (var c in Environment.UserName.ToLowerInvariant())
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-') sb.Append(c);
        return sb.Length > 0 ? sb.ToString() : "explorer";
    }

    /// <summary>Folder lokalny, który da się udostępnić (nie serwer, nie udział sieciowy).</summary>
    public static bool CanShare(string? path) =>
        !string.IsNullOrEmpty(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.Contains("://")
        && System.IO.Path.IsPathRooted(path) && Directory.Exists(path);

    /// <summary>
    /// Hasło w polu okna. Nowe udostępnienie (albo dotąd bez hasła) dostaje losowe. Przy edycji udostępnienia, którego
    /// hasła nie udało się odczytać (zablokowany magazyn), pole zostaje puste - inaczej zapisanie okna po cichu
    /// zmieniłoby hasło, a inne urządzenia przestałyby się łączyć.
    /// </summary>
    public static string InitialPassword(SharedFolder s, bool isNew, string? current) =>
        current ?? (!isNew && s.Login == ShareLogin.Password && s.Protocol != ShareProtocol.Smb ? "" : SharePasswords.Generate());

    /// <summary>Puste pole przy nieodczytanym haśle: zostaje dotychczasowe (<paramref name="original"/> sprzed zmian w oknie).</summary>
    public static bool KeepsPassword(SharedFolder original, bool isNew, string? current, string typed) =>
        typed.Length == 0 && current == null && InitialPassword(original, isNew, current).Length == 0;

    /// <summary>Błąd pól okna albo null. <paramref name="others"/> = pozostałe udostępnienia (bez edytowanego).</summary>
    public static string? Validate(SharedFolder s, IEnumerable<SharedFolder> others)
    {
        if (s.Name.Trim().Length == 0) return L.T("Podaj nazwę udostępnienia.");
        if (!CanShare(s.Path)) return L.T("Wybierz istniejący folder na tym komputerze (nie na serwerze ani w sieci).");
        if (s.Login == ShareLogin.Password)
        {
            if (s.User.Length == 0) return L.T("Podaj nazwę użytkownika.");
            if (s.User.Length > 32 || s.User.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
                return L.T("Nazwa użytkownika: litery a-z, cyfry, kropka, podkreślenie albo myślnik (do 32 znaków).");
        }
        if (s.Protocol == ShareProtocol.Smb)
        {
            if (SmbNames.NameError(s.Name.Trim()) is { } nameError) return nameError;
            if (ShareManager.System?.Validate(s) is { } systemError) return systemError;
            var same = others.FirstOrDefault(o => o.Protocol == ShareProtocol.Smb && string.Equals(o.Name.Trim(), s.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (same != null) return L.T($"Udział SMB o nazwie „{same.Name}” już jest na liście.");
        }
        else
        {
            if (s.Port != 0 && s.Port is < 1024 or > 65535)
                return L.T("Port od 1024 do 65535 (niższe wymagają administratora).");
            // Porty danych FTPS - zajęte także wtedy, gdy obok działa udostępnienie FTPS.
            if (s.EffectivePort is >= FtpsShareServer.PassiveFirst and <= FtpsShareServer.PassiveLast)
                return L.T($"Porty {FtpsShareServer.PassiveFirst}-{FtpsShareServer.PassiveLast} są zajęte na przesyłanie danych FTPS - wybierz inny.");
            var clash = others.FirstOrDefault(o => o.Protocol != ShareProtocol.Smb && o.EffectivePort == s.EffectivePort);
            if (clash != null) return L.T($"Port {s.EffectivePort} ma już udostępnienie „{clash.Name}”.");
            if (s.EffectivePort == ShareLinks.Port)
                return L.T($"Port {s.EffectivePort} jest zajęty przez jednorazowe linki - wybierz inny.");
        }
        if (s.UploadOnly && !(s.Protocol == ShareProtocol.Https && s.Login == ShareLogin.Password))
            return L.T("Skrzynka (tylko wysyłanie) działa tylko na stronie HTTPS z logowaniem hasłem.");
        return null;
    }

    /// <summary>
    /// Jak podłączyć folder jako dysk sieciowy (WebDAV) - opis do okna szczegółów strony HTTPS. Windows (sprawdzone
    /// 2026-12-17, klient WebClient): bez zaufanego certyfikatu odmawia od razu („Wzajemne uwierzytelnienie nie powiodło
    /// się”, błąd 1244), adres musi zawierać nazwę komputera z certyfikatu (D22: certyfikat ma w SAN tylko nazwę
    /// i nazwa.local, więc z IP się nie połączy), pobieranie plików ponad 50 MB zablokowane (FileSizeLimitInBytes - D23:
    /// opis i podpowiedź host WebDAV w Explorer3000 / FTPS / SMB), wysyłanie bez limitu, Basic tylko po HTTPS
    /// (BasicAuthLevel 1). Linux (gio / Nemo) i macOS łączą się także po IP - po zaakceptowaniu ostrzeżenia o certyfikacie.
    /// </summary>
    public static string DavHelp(SharedFolder s) =>
        (s.DropBox
            ? L.T("Skrzynka jako dysk: inni mogą wrzucać pliki, ale nie zobaczą, co już jest w folderze (tylko to, co sami wysłali).") + "\n"
            : s.Writable ? "" : L.T("Dysk jest tylko do odczytu.") + "\n")
        + L.T($"Windows („Mapuj dysk sieciowy”): adres zawsze z nazwą komputera, czyli {ShareManager.DavWindowsAddress(s)} - z adresem IP się nie połączy, bo certyfikat zna tylko nazwę komputera. Windows łączy się też tylko z zaufanym certyfikatem: na tamtym komputerze otwórz w przeglądarce adres certyfikatu (wyżej), otwórz pobrany plik → „Zainstaluj certyfikat” → „Bieżący użytkownik” → „Umieść wszystkie certyfikaty w następującym magazynie” → „Zaufane główne urzędy certyfikacji” i potwierdź. Potem Eksplorator → Ten komputer → „Mapuj dysk sieciowy” → ten adres i zaznacz „Połącz przy użyciu innych poświadczeń”.")
        + "\n" + L.T("Limit 50 MB w Windows: wbudowany w Windows klient WebDAV nie pobierze z dysku pliku większego niż 50 MB (wysyłanie działa bez limitu). Limit zmienia tylko administrator tamtego komputera (wartość FileSizeLimitInBytes w rejestrze). Na Windows lepiej dodać to udostępnienie w Explorer3000 jako host: Hosty → Nowy host → „Pliki (WebDAV)” z adresem jak wyżej - bez limitu i bez instalowania certyfikatu (program raz zapyta o jego odcisk). Można też udostępnić folder przez FTPS albo SMB.")
        + "\n" + L.T("Linux: w menedżerze plików (Nemo, Nautilus, Dolphin) „Połącz z serwerem” → adres davs://… i zaakceptuj certyfikat (ostrzeżenie o certyfikacie z tego komputera, przy adresie IP także o niezgodnej nazwie, jest normalne). macOS: Finder → „Połącz z serwerem” → adres https://…/dav i „Kontynuuj” przy pytaniu o certyfikat. iPhone / iPad: aplikacja z WebDAV (np. Documents, FE File Explorer).")
        + "\n" + (s.Login == ShareLogin.Guest
            ? L.T("Logowanie: bez hasła (gość, tylko odczyt).")
            : L.T("Logowanie: użytkownik i hasło udostępnienia (te same co na stronie)."));
    public static string StateText(ShareStatus st) => st.State switch
    {
        ShareState.Running => st.Connections > 0
            ? L.T($"Działa - połączeni: {st.Connections}")
            : L.T("Działa - nikt nie jest połączony"),
        ShareState.Starting => L.T("Uruchamianie…"),
        ShareState.Failed => L.T($"Nie działa: {st.Error}"),
        _ => L.T("Zatrzymane"),
    };

    public static string AccessText(SharedFolder s)
    {
        if (s.Login == ShareLogin.Guest) return L.T("gość bez hasła, tylko odczyt");
        // SMB loguje kontem systemu, nie użytkownikiem udostępnienia (to pole dotyczy FTPS i HTTPS).
        if (s.Protocol == ShareProtocol.Smb)
        {
            var who = s.SeparateAccount ? L.T("osobne konto do udziałów") : L.T("konto tego komputera");
            return s.ReadOnly ? L.T($"{who}, tylko odczyt") : L.T($"{who}, odczyt i zapis");
        }
        if (s.DropBox) return L.T($"użytkownik {s.User}, tylko wysyłanie (skrzynka)");
        return s.ReadOnly ? L.T($"użytkownik {s.User}, tylko odczyt") : L.T($"użytkownik {s.User}, odczyt i zapis");
    }

    /// <summary>Podpowiedź wiersza w pasku bocznym.</summary>
    public static string Tooltip(SharedFolder s, ShareStatus st)
    {
        var lines = new List<string>
        {
            s.Path,
            $"{ProtocolName(s.Protocol)}" + (s.Protocol == ShareProtocol.Smb ? "" : L.T($", port {s.EffectivePort}")) + " - " + AccessText(s),
            StateText(st),
        };
        if (st.State == ShareState.Running)
            foreach (var a in ShareManager.Addresses(s).Take(3)) lines.Add(a);
        if (s.AutoStart) lines.Add(L.T("Uruchamiane razem z programem"));
        lines.Add(st.State == ShareState.Running ? L.T("Kliknięcie: adresy i dziennik") : L.T("Kliknięcie: uruchom"));
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Linux z włączonym ufw: komenda otwierająca port udostępnienia (i porty danych FTPS) tylko dla sieci lokalnej,
    /// w której jest ten komputer.
    /// </summary>
    public static string UfwCommand(SharedFolder s, IReadOnlyList<LanAddress>? lan = null) => UfwCommand(Ports(s), lan);

    /// <summary>Porty TCP udostępnienia (FTPS z zakresem portów danych „od:do”).</summary>
    public static string Ports(SharedFolder s) => s.Protocol switch
    {
        ShareProtocol.Ftps => $"{s.EffectivePort},{FtpsShareServer.PassiveFirst}:{FtpsShareServer.PassiveLast}",
        ShareProtocol.Smb => "139,445",
        _ => s.EffectivePort.ToString(),
    };

    /// <summary>Komenda ufw dla podanych portów TCP (np. „21,40000:40100”), tylko z sieci lokalnej tego komputera.</summary>
    public static string UfwCommand(string ports, IReadOnlyList<LanAddress>? lan = null) =>
        string.Join("\n", LanRanges(lan).Select(n => $"sudo ufw allow proto tcp from {n} to any port {ports}")); // i18n: bez tłumaczenia

    /// <summary>
    /// firewalld (Fedora, openSUSE): te same porty tylko z sieci lokalnej, w strefie domyślnej - jeden wiersz na wpis
    /// bieżący, drugi na stały (bez <c>--reload</c>, który skasowałby cudze tymczasowe reguły).
    /// </summary>
    public static string FirewalldCommand(string ports, IReadOnlyList<LanAddress>? lan = null)
    {
        var rules = string.Join(' ', LanRanges(lan).SelectMany(net => ports.Split(',').Select(port =>
            $"--add-rich-rule='rule family=\"ipv4\" source address=\"{net}\" port port=\"{port.Replace(':', '-')}\" protocol=\"tcp\" accept'"))); // i18n: bez tłumaczenia
        return $"sudo firewall-cmd {rules}\nsudo firewall-cmd --permanent {rules}"; // i18n: bez tłumaczenia
    }

    /// <summary>Czy firewalld działa: stan usługi, odczyt bez roota (kod 0 = działa).</summary>
    public static readonly (string Program, string[] Args) FirewalldCheck = ("/usr/bin/systemctl", ["is-active", "--quiet", "firewalld"]);

    /// <summary>Sieci prywatne, w których jest ten komputer (bez żadnej - typowa domowa).</summary>
    static List<string> LanRanges(IReadOnlyList<LanAddress>? lan)
    {
        lan ??= LanAddresses.Get();
        var nets = lan.Select(a => PrivateRange(a.Address)).OfType<string>().Distinct().ToList();
        if (nets.Count == 0) nets.Add("192.168.0.0/16");
        return nets;
    }

    static string? PrivateRange(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return null;
        if (b[0] == 10) return "10.0.0.0/8";
        if (b[0] == 172 && b[1] is >= 16 and <= 31) return "172.16.0.0/12";
        if (b[0] == 192 && b[1] == 168) return "192.168.0.0/16";
        return null;
    }
}
