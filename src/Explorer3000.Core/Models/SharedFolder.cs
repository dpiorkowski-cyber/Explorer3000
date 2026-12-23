using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>Jak folder jest udostępniany w sieci lokalnej.</summary>
[JsonConverter(typeof(LenientEnumConverter))]
public enum ShareProtocol
{
    /// <summary>Wbudowany serwer FTPS (działa, dopóki działa Explorer3000).</summary>
    Ftps,
    /// <summary>Udział systemowy (Windows SMB / Samba `net usershare`), działa do zatrzymania.</summary>
    Smb,
    /// <summary>Wbudowana strona HTTPS dla telefonów i telewizorów.</summary>
    Https,
}

/// <summary>Kto może się zalogować do udostępnionego folderu.</summary>
[JsonConverter(typeof(LenientEnumConverter))]
public enum ShareLogin
{
    /// <summary>Użytkownik i hasło (hasło w magazynie systemu, nigdy w config.json).</summary>
    Password,
    /// <summary>Gość bez hasła - zawsze tylko do odczytu.</summary>
    Guest,
}

/// <summary>
/// Folder udostępniony w sieci lokalnej. W config.json bez haseł: hasło logowania leży w magazynie
/// systemu pod <see cref="SecretTarget"/>.
/// </summary>
public sealed class SharedFolder : IVersionedItem
{
    bool IVersionedItem.FromNewerVersion => !Enum.IsDefined(Protocol) || !Enum.IsDefined(Login);

    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Id { get; set; } = NewId();
    /// <summary>Nazwa na liście i w adresie udziału SMB.</summary>
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public ShareProtocol Protocol { get; set; } = ShareProtocol.Ftps;
    /// <summary>Domyślnie tylko do odczytu; gość zawsze tylko do odczytu (<see cref="Writable"/>).</summary>
    public bool ReadOnly { get; set; } = true;
    public ShareLogin Login { get; set; } = ShareLogin.Password;
    public string User { get; set; } = "";
    /// <summary>0 = domyślny dla protokołu (<see cref="DefaultPort"/>).</summary>
    public int Port { get; set; }
    /// <summary>Uruchamiaj razem z Explorer3000 (domyślnie wyłączone - nic nie startuje samo bez wyraźnego ustawienia).</summary>
    public bool AutoStart { get; set; }

    /// <summary>
    /// Windows, SMB: dostęp dla osobnego lokalnego konta do udziałów (nazwa w <see cref="AppConfig.SambaLogin"/>,
    /// zakłada je kreator) zamiast konta, które uruchomiło program.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SeparateAccount { get; set; }

    /// <summary>
    /// Przejęcie udziału systemowego (nie z Explorer3000): przy najbliższym starcie ten udział zostaje zastąpiony
    /// udziałem programu (ta sama nazwa) albo usunięty po utworzeniu nowego (inna nazwa). Nie trafia do config.json.
    /// </summary>
    [JsonIgnore] public string? ReplaceSystemShare { get; set; }

    /// <summary>
    /// „Skrzynka” (tylko strona HTTPS i WebDAV): inni mogą tylko wysyłać pliki - bez listy i pobierania, wysłany plik
    /// nie nadpisuje istniejącego. Zapisywana razem z <see cref="ReadOnly"/> = true, więc w innych sposobach
    /// (FTPS, SMB) i w starszych wersjach programu udostępnienie zostaje tylko do odczytu.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UploadOnly { get; set; }

    /// <summary>Czy wolno zapisywać: tylko przy logowaniu hasłem i bez „tylko do odczytu”.</summary>
    [JsonIgnore] public bool Writable => !ReadOnly && !UploadOnly && Login == ShareLogin.Password;

    /// <summary>Skrzynka działa tylko na stronie HTTPS z hasłem (gość nigdy nie zapisuje).</summary>
    [JsonIgnore] public bool DropBox => UploadOnly && Protocol == ShareProtocol.Https && Login == ShareLogin.Password;

    [JsonIgnore] public int EffectivePort => Port is > 0 and <= 65535 ? Port : DefaultPort(Protocol);

    /// <summary>Cel hasła logowania w magazynie systemu.</summary>
    [JsonIgnore] public string SecretTarget => SecretPrefix + Id;

    public const string SecretPrefix = "explorer3000/share/";

    public static int DefaultPort(ShareProtocol p) => p switch
    {
        ShareProtocol.Ftps => 2121,
        ShareProtocol.Https => 8443,
        _ => 445,
    };

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public SharedFolder Clone() => (SharedFolder)MemberwiseClone();
}
