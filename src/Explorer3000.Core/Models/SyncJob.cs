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
    /// <summary>
    /// Obie strony kończą z sumą plików: brakujące są kopiowane w obie strony, przy różnicy wygrywa nowszy,
    /// nic nie jest usuwane (plik skasowany po jednej stronie wraca z drugiej).
    /// </summary>
    Merge,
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

    /// <summary>Terminy automatycznego uruchamiania (np. codziennie o 12:00 i co 15 minut); pusta = tylko ręcznie.</summary>
    public List<SyncSchedule> Schedules { get; set; } = new();

    /// <summary>Pojedynczy termin ze starszej konfiguracji - przy wczytaniu trafia do <see cref="Schedules"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyncSchedule? Schedule { get; set; }

    public bool IsScheduled => Schedules.Count > 0;

    public string DescribeSchedules() => string.Join("; ", Schedules.Select(s => s.Describe()));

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
    /// <summary>Co <see cref="SyncSchedule.IntervalMinutes"/> minut (co godzinę = 60).</summary>
    Interval,
}

public sealed class SyncSchedule
{
    public SyncScheduleKind Kind { get; set; } = SyncScheduleKind.Daily;

    /// <summary>Godzina uruchomienia (Daily, Weekly), np. "21:00".</summary>
    public string Time { get; set; } = "21:00";

    /// <summary>Dzień tygodnia dla Weekly.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DayOfWeek Day { get; set; } = DayOfWeek.Sunday;

    /// <summary>Odstęp dla Interval, w minutach - jedna z <see cref="IntervalChoices"/> (dzielą dobę równo, więc da się je zapisać w cronie).</summary>
    public int IntervalMinutes { get; set; } = 60;

    public static readonly int[] IntervalChoices = { 5, 10, 15, 30, 60, 120, 180, 240, 360, 720 };

    public static string IntervalLabel(int minutes) => minutes switch
    {
        < 60 => $"co {minutes} minut",
        60 => "co godzinę",
        _ when minutes / 60 is 2 or 3 or 4 => $"co {minutes / 60} godziny",
        _ => $"co {minutes / 60} godzin",
    };

    /// <summary>Najbliższy dozwolony odstęp (konfiguracja mogła być edytowana ręcznie).</summary>
    public int ValidInterval() => IntervalChoices.OrderBy(c => Math.Abs(c - IntervalMinutes)).First();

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
            SyncScheduleKind.Interval => IntervalLabel(ValidInterval()),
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
