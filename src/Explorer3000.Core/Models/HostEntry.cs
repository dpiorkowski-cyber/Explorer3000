namespace Explorer3000.Models;

/// <summary>Sposób połączenia z hostem (jeden host może mieć kilka: terminal SSH, pliki SFTP, pulpit RDP…).</summary>
public enum HostMethodKind
{
    /// <summary>Terminal SSH (system: Windows Terminal / konsola z ssh.exe, terminal na Linuksie).</summary>
    Ssh,

    /// <summary>Pliki w panelu: SFTP, FTP albo FTPS (szczegóły w <see cref="HostMethod.Connection"/>).</summary>
    Files,

    /// <summary>Pulpit zdalny (Windows: mstsc, Linux: Remmina / xfreerdp).</summary>
    Rdp,

    /// <summary>VNC (Windows: TightVNC, Linux: Remmina).</summary>
    Vnc,

    /// <summary>Strona WWW, np. panel administracyjny (https://host).</summary>
    Web,

    /// <summary>Własny program z argumentami {host} {address} {name} {port} {user} {key}.</summary>
    Custom,

    /// <summary>
    /// Udział sieciowy SMB w panelu (Windows: <c>\\adres\udział</c>, Linux: gvfs <c>smb://adres/udział</c>). Hasło
    /// trzyma system (Menedżer poświadczeń / pęk kluczy gvfs), host - tylko nazwę udziału i użytkownika.
    /// </summary>
    Smb,
}

/// <summary>Jeden sposób połączenia z hostem. Puste pola biorą wartość z hosta (adres, użytkownik, klucz).</summary>
public sealed class HostMethod : IVersionedItem
{
    bool IVersionedItem.FromNewerVersion => !Enum.IsDefined(Kind) || Connection is IVersionedItem { FromNewerVersion: true };

    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public HostMethodKind Kind { get; set; }

    /// <summary>Nazwa w menu; puste = nazwa rodzaju („Terminal SSH”, „Pliki (SFTP)”…).</summary>
    public string? Name { get; set; }

    /// <summary>Port; null = domyślny dla rodzaju (22, 3389, 5900…).</summary>
    public int? Port { get; set; }

    /// <summary>Użytkownik; null = użytkownik hosta.</summary>
    public string? User { get; set; }

    /// <summary>Pliki SFTP: własny plik klucza prywatnego sposobu; null = klucz hosta (<see cref="HostEntry.KeyPath"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? KeyPath { get; set; }

    /// <summary>Pliki (SFTP/FTP/FTPS): pełne połączenie używane przez panele (pula sesji, klucz serwera, hasło w magazynie).</summary>
    public RemoteConnection? Connection { get; set; }

    /// <summary>WWW: adres; puste = https://{address}.</summary>
    public string? Url { get; set; }

    /// <summary>SMB: udział i opcjonalnie podfolder („dane” albo „dane/zdjęcia”, ukośnik zwykły); puste = lista udziałów serwera.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Share { get; set; }

    /// <summary>Własny program (Custom) albo inna przeglądarka niż domyślna z ustawień (RDP/VNC).</summary>
    public string? Program { get; set; }

    /// <summary>Argumenty własnego programu ze zmiennymi {host} {address} {name} {port} {user} {key}.</summary>
    public string? Arguments { get; set; }

    /// <summary>
    /// Zatwierdzone polecenie (własny program albo inny program RDP/VNC): HMAC programu i argumentów kluczem tego komputera.
    /// Inny program, inne argumenty albo baza z innego komputera = pytanie przed uruchomieniem.
    /// </summary>
    public string? ApprovedCommandHash { get; set; }

    /// <summary>
    /// Własny rodzaj połączenia z „Programy połączeń” (ustawienie komputera, nie bazy hostów): przy <see cref="HostMethodKind.Custom"/>
    /// to cały sposób (np. „TightVNC”, „PuTTY”), przy RDP/VNC - program zamiast domyślnego z ustawień. Null = bez rodzaju.
    /// </summary>
    public string? LauncherId { get; set; }

    /// <summary>
    /// Nazwa rodzaju z chwili wyboru: podpowiedź, gdy rodzaju o tym Id tu nie ma (baza z innego komputera) - wtedy
    /// pasuje rodzaj o tej samej nazwie na tym komputerze, a bez niego sposób pokazuje „brak programu”.
    /// </summary>
    public string? LauncherName { get; set; }

    /// <summary>Sposób wskazuje własny rodzaj połączenia (dotyczy RDP, VNC i własnego programu).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesLauncher => Kind is HostMethodKind.Custom or HostMethodKind.Rdp or HostMethodKind.Vnc
                                && (!string.IsNullOrEmpty(LauncherId) || !string.IsNullOrWhiteSpace(LauncherName));

    /// <summary>
    /// Sposób otwierany kliknięciem hosta w pasku (najwyżej jeden na host). Żaden = automatycznie:
    /// pliki, bez nich terminal SSH, bez niego pierwszy (<c>HostEdit.DefaultMethod</c>).
    /// Znacznik w sposobie, a nie identyfikator w hoście, bo duplikat i import nadają sposobom nowe Id.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsDefault { get; set; }

    /// <summary>
    /// Terminal SSH: klucz serwera potwierdzony przy jednorazowym połączeniu SFTP na porcie SSH (instalacja klucza
    /// na wielu hostach). Sam terminal używa known_hosts systemowego ssh - te pola służą tylko połączeniom programu.
    /// Zmiana adresu albo portu je kasuje (<c>HostEdit.Prepare</c>).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? HostKeyAlgorithm { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? HostKeySha256 { get; set; }

    /// <summary>
    /// Terminal SSH: logowanie hasłem (ssh zapyta w terminalu) - bez klucza hosta i bez kluczy agenta
    /// (<c>-o PubkeyAuthentication=no</c>). False = klucz hosta, gdy jest, a bez niego ssh wybiera sam.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PasswordLogin { get; set; }

    public HostMethod Clone()
    {
        var m = (HostMethod)MemberwiseClone();
        m.Connection = Connection?.Clone();
        return m;
    }

    public static int DefaultPort(HostMethodKind kind, RemoteProtocol protocol = RemoteProtocol.Sftp) => kind switch
    {
        HostMethodKind.Ssh => 22,
        HostMethodKind.Files => RemoteConnection.DefaultPort(protocol, false),
        HostMethodKind.Rdp => 3389,
        HostMethodKind.Vnc => 5900,
        HostMethodKind.Web => 443,
        _ => 0, // SMB: port wybiera system (445), adres udziału nie ma portu
    };

    /// <summary>
    /// Nazwa na liście „Rodzaj” w oknie sposobu połączenia: protokół plików wybiera się niżej, więc tu bez
    /// konkretnego protokołu (wcześniej „Pliki (SFTP)” stało nad wybranym FTPS).
    /// </summary>
    public static string KindChoiceName(HostMethodKind kind) =>
        kind == HostMethodKind.Files ? L.T("Pliki (SFTP, FTP, FTPS, WebDAV)") : KindName(kind);

    public static string KindName(HostMethodKind kind, RemoteProtocol protocol = RemoteProtocol.Sftp) => kind switch
    {
        HostMethodKind.Ssh => L.T("Terminal SSH"),
        HostMethodKind.Files => protocol switch
        {
            RemoteProtocol.Ftp => L.T("Pliki (FTP)"),
            RemoteProtocol.Ftps => L.T("Pliki (FTPS)"),
            RemoteProtocol.WebDav => L.T("Pliki (WebDAV)"),
            RemoteProtocol.WebDavHttp => L.T("Pliki (WebDAV, HTTP)"),
            _ => L.T("Pliki (SFTP)"),
        },
        HostMethodKind.Rdp => L.T("Pulpit zdalny (RDP)"),
        HostMethodKind.Vnc => "VNC",
        HostMethodKind.Web => L.T("Strona WWW"),
        HostMethodKind.Smb => L.T("Udział sieciowy (SMB)"),
        _ => L.T("Własny program"),
    };

    /// <summary>
    /// Nazwa w menu: własna, a bez niej nazwa rodzaju. Własny rodzaj: jego nazwa (z ustawień tego komputera, a gdy go
    /// tu nie ma - zapamiętana); RDP/VNC z programem z rodzaju: „VNC (TightVNC)”.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore] // wyliczana - nie do hosts.json ani eksportu
    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Name)) return Name!;
            if (UsesLauncher)
            {
                var launcher = Services.HostLaunchers.Find(Services.HostLaunchers.Current, this)?.Name
                               ?? (string.IsNullOrWhiteSpace(LauncherName) ? null : LauncherName!.Trim());
                if (Kind == HostMethodKind.Custom) return launcher ?? L.T("Własny rodzaj");
                return launcher != null ? $"{KindName(Kind)} ({launcher})" : KindName(Kind);
            }
            return KindName(Kind, Connection?.Protocol ?? RemoteProtocol.Sftp);
        }
    }
}

/// <summary>Host w sekcji „Hosty”: adres, domyślny użytkownik i klucz, grupa oraz sposoby połączenia.</summary>
public sealed class HostEntry
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    /// <summary>Nazwa DNS albo adres IP (bez portu).</summary>
    public string Address { get; set; } = "";

    /// <summary>Grupa, np. „TrueNAS”, „Klienci/ACME” (ukośnik = podgrupa); puste = bez grupy.</summary>
    public string Group { get; set; } = "";

    public string User { get; set; } = "";

    /// <summary>Klucz prywatny SSH dla terminala i SFTP (hasło do klucza w magazynie systemu).</summary>
    public string? KeyPath { get; set; }

    /// <summary>
    /// Ustawione = ten komputer ma własne ścieżki kluczy tego hosta, a tu są wspólne, dla pozostałych komputerów
    /// („host” i id sposobu → ścieżka). Do wspólnych ustawień to pole nie trafia. Obsługa: <c>HostKeys</c>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? SharedKeys { get; set; }

    public string Notes { get; set; } = "";
    [System.Text.Json.Serialization.JsonConverter(typeof(KeepNewerItems))]
    public List<HostMethod> Methods { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Address : Name;

    public HostEntry Clone()
    {
        var h = (HostEntry)MemberwiseClone();
        h.Methods = KeepingList<HostMethod>.Copy(Methods, Methods.Select(m => m.Clone()));
        h.SharedKeys = SharedKeys == null ? null : new(SharedKeys);
        return h;
    }

    /// <summary>Wartość dla sposobu połączenia: jego własna albo domyślna z hosta.</summary>
    public string UserFor(HostMethod m) => !string.IsNullOrWhiteSpace(m.User) ? m.User! : User;

    /// <summary>Plik klucza sposobu: własny albo klucz hosta; null = brak.</summary>
    public string? KeyFor(HostMethod m) => !string.IsNullOrWhiteSpace(m.KeyPath) ? m.KeyPath : KeyPath;

    /// <summary>Port sposobu: własny, połączenia plikowego, domyślny własnego rodzaju (sposób „Własny rodzaj”) albo rodzaju.</summary>
    public int PortFor(HostMethod m) => m.Port ?? m.Connection?.Port
        ?? (m.Kind == HostMethodKind.Custom && m.UsesLauncher && Services.HostLaunchers.Find(Services.HostLaunchers.Current, m) is { } l ? l.DefaultPort : (int?)null)
        ?? HostMethod.DefaultPort(m.Kind, m.Connection?.Protocol ?? RemoteProtocol.Sftp);

    /// <summary>
    /// Nazwa wpisu w magazynie poświadczeń dla sposobu połączenia (pliki: ta sama co w połączeniu,
    /// inne: „Explorer3000/rdp/user@adres:port”). Hasło do klucza SSH hosta: <see cref="KeySecretTarget"/>.
    /// </summary>
    public string SecretTarget(HostMethod m) => m.Kind == HostMethodKind.Files && m.Connection != null
        ? m.Connection.CredentialTarget
        : $"Explorer3000/{m.Kind.ToString().ToLowerInvariant()}/{UserFor(m)}@{Address}:{PortFor(m)}".ToLowerInvariant();

    /// <summary>Hasło do klucza prywatnego hosta (terminal SSH; SFTP z kluczem trzyma je pod celem połączenia).</summary>
    [System.Text.Json.Serialization.JsonIgnore] // nazwa wpisu w magazynie (nie hasło), wyliczana z KeyPath
    public string? KeySecretTarget => string.IsNullOrEmpty(KeyPath) ? null : "Explorer3000/key/" + KeyPath.Replace('\\', '/').ToLowerInvariant();
}

/// <summary>Hasło w zaszyfrowanej bazie: użytkownik i sekret zaszyfrowany kluczem z hasła głównego (base64 SecureBox).</summary>
public sealed class StoredSecret
{
    public string User { get; set; } = "";
    public string Data { get; set; } = "";
}

/// <summary>Baza hostów (plik hosts.json albo zaszyfrowany hosts.e3k obok config.json).</summary>
public sealed class HostsDatabase
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public int Version { get; set; } = 1;
    public List<HostEntry> Hosts { get; set; } = new();

    /// <summary>Kolejność grup w pasku bocznym (grupy bez hostów znikają przy zapisie).</summary>
    public List<string> GroupOrder { get; set; } = new();

    /// <summary>Zwinięte grupy w pasku bocznym.</summary>
    public List<string> CollapsedGroups { get; set; } = new();

    /// <summary>
    /// Hosty w grupie w kolejności listy <see cref="Hosts"/> (ustawionej przeciąganiem); false = alfabetycznie.
    /// Pierwsze przeciągnięcie hosta zapisuje dotychczasową kolejność alfabetyczną i włącza ręczną.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ManualHostOrder { get; set; }

    /// <summary>Id hostów rozwiniętych w pasku bocznym (pod hostem lista sposobów połączenia).</summary>
    public List<string> ExpandedHosts { get; set; } = new();

    /// <summary>
    /// Tylko w zaszyfrowanym hosts.e3k: hasła serwerów i kluczy (cel → wpis), każde dodatkowo zaszyfrowane kluczem
    /// z hasła głównego. W pamięci trzyma je <c>HostsStore</c> - <c>HostsStore.Database</c> ma tu zawsze null.
    /// </summary>
    public Dictionary<string, StoredSecret>? Secrets { get; set; }

    /// <summary>
    /// Po wczytaniu pliku (ręczna edycja, inna wersja programu): braki i null w listach nie wywracają sekcji Hosty,
    /// powtórzone identyfikatory dostają nowe (inaczej edycja jednego hosta zastępowałaby drugi).
    /// </summary>
    public void Normalize()
    {
        Hosts ??= new();
        Hosts.RemoveAll(h => h == null);
        GroupOrder ??= new();
        GroupOrder.RemoveAll(g => g == null);
        CollapsedGroups ??= new();
        CollapsedGroups.RemoveAll(g => g == null);
        ExpandedHosts ??= new();
        var hostIds = new HashSet<string>(StringComparer.Ordinal);
        var methodIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in Hosts)
        {
            if (string.IsNullOrWhiteSpace(h.Id) || !hostIds.Add(h.Id)) hostIds.Add(h.Id = Guid.NewGuid().ToString("N"));
            h.Name ??= "";
            h.Address ??= "";
            h.Group ??= "";
            h.User ??= "";
            h.Notes ??= "";
            h.Methods ??= new();
            h.Methods.RemoveAll(m => m == null);
            foreach (var m in h.Methods)
            {
                if (string.IsNullOrWhiteSpace(m.Id) || !methodIds.Add(m.Id)) methodIds.Add(m.Id = Guid.NewGuid().ToString("N"));
                if (m.Connection is not { } c) continue;
                if (string.IsNullOrWhiteSpace(c.Id)) c.Id = Guid.NewGuid().ToString("N");
                c.Name ??= "";
                c.Host ??= "";
                c.User ??= "";
                c.StartPath ??= "";
            }
        }
    }

    /// <summary>Wszystkie połączenia plikowe (SFTP/FTP/FTPS) z hostów - dla paneli i puli sesji.</summary>
    public IEnumerable<RemoteConnection> Connections =>
        Hosts.SelectMany(h => h.Methods).Where(m => m.Kind == HostMethodKind.Files && m.Connection != null).Select(m => m.Connection!);

    public HostEntry? HostOf(RemoteConnection c) =>
        Hosts.FirstOrDefault(h => h.Methods.Any(m => ReferenceEquals(m.Connection, c) || m.Connection?.Id == c.Id));
}
