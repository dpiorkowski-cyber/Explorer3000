using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>Jedna część kopii aplikacji (baza, wolumen, folder, pliki konfiguracji).</summary>
[JsonConverter(typeof(LenientEnumConverter))]
public enum AppPartKind
{
    Postgres,
    MariaDb,
    Sqlite,
    /// <summary>Pliki z wolumenu Podmana.</summary>
    Volume,
    /// <summary>Folder albo plik serwera podłączony do kontenera (bind mount).</summary>
    Bind,
    /// <summary>Pliki compose, <c>.env</c> i dodatkowe z katalogu projektu.</summary>
    Config,
}

public sealed class AppPart
{
    public AppPartKind Kind { get; set; }

    /// <summary>Usługa compose (bazy).</summary>
    public string Service { get; set; } = "";

    /// <summary>Baza: nazwa bazy; wolumen: nazwa wolumenu Podmana; bind: ścieżka na serwerze; SQLite: wolumen albo bind.</summary>
    public string Name { get; set; } = "";

    /// <summary>SQLite: ścieżka bazy w wolumenie albo folderze; Volume: nazwa wolumenu w compose.</summary>
    public string Path { get; set; } = "";

    /// <summary>PostgreSQL: rola do zrzutu.</summary>
    public string User { get; set; } = "";

    /// <summary>SQLite: <c>true</c>, gdy plik leży w folderze bind, a nie w wolumenie.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool InBind { get; set; }

    /// <summary>Bazy: miejsce, w którym kontener trzyma dane (cel montowania), i wolumen compose - do przywracania.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DataPath { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DataVolume { get; set; }

    /// <summary>PostgreSQL: PGDATA serwera (przywracanie układa dane tak samo).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DataDir { get; set; }

    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
}

/// <summary>Kopia aplikacji działającej w rootless Podmanie (projekt compose).</summary>
public sealed class AppBackupSettings
{
    /// <summary>Puste = ten komputer; inaczej <c>konto@serwer</c>.</summary>
    public string Host { get; set; } = "";

    public int Port { get; set; } = 22;

    /// <summary>Klucz ssh ograniczony do pomocnika kopii (serwer).</summary>
    public string KeyFile { get; set; } = "";

    /// <summary>
    /// Adres dla połączenia kluczem (<c>konto@serwer</c>, port obok): klucz łączy się z <c>-F none</c>, więc alias
    /// z ~/.ssh/config jest rozwinięty raz, przy instalacji klucza. Null = jak <see cref="Host"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? KeyHost { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? KeyPort { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HostKeyAlias { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProxyJump { get; set; }

    /// <summary>Nazwa projektu compose.</summary>
    public string Project { get; set; } = "";

    public List<AppPart> Parts { get; set; } = new();

    /// <summary>Po kopii odtworzenie w jednorazowym kontenerze i porównanie.</summary>
    public bool TrialRestore { get; set; } = true;

    /// <summary>Folder roboczy na czas przebiegu (puste = domyślny w danych programu).</summary>
    public string WorkFolder { get; set; } = "";

    /// <summary>Usługi widziane przy wykrywaniu - nowa usługa albo brak którejś z nich to ostrzeżenie.</summary>
    public List<string> KnownServices { get; set; } = new();

    public List<string> KnownVolumes { get; set; } = new();

    /// <summary>Bazy widziane przy wykrywaniu, „usługa/baza”.</summary>
    public List<string> KnownDatabases { get; set; } = new();

    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
}
