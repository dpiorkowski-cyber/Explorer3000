using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>Rodzaj synchronizacji (nazwy jak w FreeFileSync).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SyncMode
{
    /// <summary>Zmiany z obu stron trafiają na drugą stronę (z bazą stanu z poprzedniej synchronizacji).</summary>
    TwoWay,
    /// <summary>Cel staje się dokładną kopią źródła, łącznie z usuwaniem nadmiarowych plików (do kosza).</summary>
    Mirror,
    /// <summary>Nowe i nowsze pliki ze źródła trafiają do celu, nic nie jest usuwane.</summary>
    Update,
}

/// <summary>Zadanie synchronizacji: jedna lub więcej par folderów, rodzaj, wykluczenia i harmonogram.</summary>
public sealed class SyncJob
{
    /// <summary>Stały identyfikator: nazwy plików stanu i wpisów w harmonogramie systemu.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    public string Name { get; set; } = "";
    public SyncMode Mode { get; set; } = SyncMode.Mirror;
    public List<SyncPair> Pairs { get; set; } = new();

    /// <summary>Wykluczenia w składni FreeFileSync, np. <c>\System Volume Information\</c>, <c>*\thumbs.db</c>.</summary>
    public List<string> Excludes { get; set; } = new();

    /// <summary>Automatyczne uruchamianie z harmonogramu systemu; null = tylko ręcznie.</summary>
    public SyncSchedule? Schedule { get; set; }

    public static List<string> DefaultExcludes() => new()
    {
        @"\System Volume Information\",
        @"\$Recycle.Bin\",
        @"\RECYCLE?\",
        @"\Recovery\",
        @"*\thumbs.db",
        @"*\desktop.ini",
        @"*\.Trash-*\",
        @"*\.e3000-kosz\",
    };
}

public sealed class SyncPair
{
    /// <summary>Lewa strona (źródło w trybie lustrzanym i „Uaktualnij”).</summary>
    public string Left { get; set; } = "";

    /// <summary>Prawa strona (cel w trybie lustrzanym i „Uaktualnij”).</summary>
    public string Right { get; set; } = "";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SyncScheduleKind
{
    Daily,
    Weekly,
    AtLogon,
}

public sealed class SyncSchedule
{
    public SyncScheduleKind Kind { get; set; } = SyncScheduleKind.Daily;

    /// <summary>Godzina uruchomienia (Daily, Weekly), np. "21:00".</summary>
    public string Time { get; set; } = "21:00";

    /// <summary>Dzień tygodnia dla Weekly.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DayOfWeek Day { get; set; } = DayOfWeek.Sunday;

    public (int Hour, int Minute) ParsedTime()
    {
        var parts = (Time ?? "").Split(':');
        if (parts.Length == 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m) &&
            h is >= 0 and < 24 && m is >= 0 and < 60)
            return (h, m);
        return (21, 0);
    }

    public string Describe()
    {
        var (h, m) = ParsedTime();
        var at = $"{h:00}:{m:00}";
        return Kind switch
        {
            SyncScheduleKind.Daily => $"codziennie o {at}",
            SyncScheduleKind.Weekly => $"co tydzień, {DayName(Day)} o {at}",
            _ => "przy logowaniu",
        };
    }

    public static string DayName(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => "poniedziałek",
        DayOfWeek.Tuesday => "wtorek",
        DayOfWeek.Wednesday => "środa",
        DayOfWeek.Thursday => "czwartek",
        DayOfWeek.Friday => "piątek",
        DayOfWeek.Saturday => "sobota",
        _ => "niedziela",
    };
}
