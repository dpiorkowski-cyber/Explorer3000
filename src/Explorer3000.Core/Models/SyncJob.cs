using System.Text.Json.Serialization;

namespace Explorer3000.Models;

/// <summary>Rodzaj synchronizacji (nazwy jak w FreeFileSync).</summary>
[JsonConverter(typeof(LenientEnumConverter))]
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

/// <summary>
/// Czym jest zadanie (E5-E7): synchronizacja folderów albo kopia innego rodzaju. Kopie korzystają z tego samego
/// harmonogramu, historii, raportu i poleceń przed / po; ich ustawienia są w <see cref="SyncJob.Backup"/>.
/// </summary>
[JsonConverter(typeof(LenientEnumConverter))]
public enum SyncJobKind
{
    Folders,
    /// <summary>Migawki snappera wysyłane przez btrfs send / receive na dysk kopii (Linux, pomocnik roota).</summary>
    BtrfsSend,
    /// <summary>Kopia wyłączonej maszyny wirtualnej libvirt: definicja XML i dyski (Linux).</summary>
    Libvirt,
    /// <summary>Repozytorium restic: kopie przyrostowe z deduplikacją i szyfrowaniem.</summary>
    Restic,
    /// <summary>Aplikacja w Podmanie: zrzuty baz, pliki i konfiguracja do repozytorium restic (Linux).</summary>
    AppBackup,
}

/// <summary>Ustawienia kopii innego rodzaju niż foldery (pola zależne od <see cref="SyncJob.Kind"/>).</summary>
public sealed class SyncBackupSettings
{
    /// <summary>btrfs: podwolumen ze snapperem (np. <c>/</c>); libvirt: nazwa maszyny; restic: nieużywane (foldery w Sources).</summary>
    public string Source { get; set; } = "";
    /// <summary>restic: foldery do kopii.</summary>
    public List<string> Sources { get; set; } = new();
    /// <summary>btrfs i libvirt: folder kopii; restic: repozytorium (folder, <c>sftp:</c>, <c>rclone:</c>, <c>s3:</c>…).</summary>
    public string Target { get; set; } = "";
    /// <summary>libvirt: połączenie (<c>qemu:///system</c> albo <c>qemu:///session</c>).</summary>
    public string Connection { get; set; } = DefaultLibvirtConnection;
    public const string DefaultLibvirtConnection = "qemu:///system";
    /// <summary>restic: sprawdzanie repozytorium (<c>restic check</c>) po kopii.</summary>
    public bool Check { get; set; }
    /// <summary>Retencja: dzienne / tygodniowe / miesięczne (jak wersje plików, D24).</summary>
    public int KeepDaily { get; set; } = 7;
    public int KeepWeekly { get; set; } = 4;
    public int KeepMonthly { get; set; } = 6;

    /// <summary>Kopia aplikacji w Podmanie; repozytorium i retencja jak przy restic.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AppBackupSettings? App { get; set; }
}

/// <summary>Zadanie synchronizacji: jedna lub więcej par folderów, rodzaj, wykluczenia i harmonogram.</summary>
public sealed class SyncJob : IVersionedItem
{
    bool IVersionedItem.FromNewerVersion => !Enum.IsDefined(Kind) || !Enum.IsDefined(Mode) || !Enum.IsDefined(Verify)
        || (Schedules?.Any(s => s?.FromNewerVersion == true) ?? false) || Schedule?.FromNewerVersion == true;

    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    /// <summary>Stały identyfikator: nazwy plików stanu i wpisów w harmonogramie systemu.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    public string Name { get; set; } = "";

    /// <summary>
    /// Kiedy zadanie powstało (wpis bez daty, ze starszej wersji: chwila wczytania). Od tej chwili liczy się
    /// „nieaktualna” dla zadania, które nie wykonało się ani razu.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Foldery albo kopia innego rodzaju (E5-E7); stare konfiguracje: foldery.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SyncJobKind Kind { get; set; }

    /// <summary>Ustawienia kopii (rodzaj inny niż foldery); null przy folderach.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyncBackupSettings? Backup { get; set; }

    public bool IsFolders => Kind == SyncJobKind.Folders;

    /// <summary>
    /// Folderowe, jednokierunkowe (E5, Linux): źródło czytane z migawki btrfs zrobionej tuż przed analizą (spójny stan
    /// plików, także otwartych baz), migawka usuwana po przebiegu. Wymaga pomocnika roota.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SnapshotSource { get; set; }

    public SyncMode Mode { get; set; } = SyncMode.Mirror;
    public List<SyncPair> Pairs { get; set; } = new();

    /// <summary>Wykluczenia w składni FreeFileSync, np. <c>\System Volume Information\</c>, <c>*\thumbs.db</c>.</summary>
    public List<string> Excludes { get; set; } = new();

    /// <summary>Terminy automatycznego uruchamiania (np. codziennie o 12:00 i co 15 minut); pusta = tylko ręcznie.</summary>
    public List<SyncSchedule> Schedules { get; set; } = new();

    /// <summary>Pojedynczy termin ze starszej konfiguracji - przy wczytaniu trafia do <see cref="Schedules"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyncSchedule? Schedule { get; set; }

    /// <summary>Grupa w panelu synchronizacji (zwijana lista); puste = zadanie bez grupy, na górze listy.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Group { get; set; }

    /// <summary>
    /// Różnica czasu o pełną godzinę to nie zmiana (pendrive FAT/exFAT używany w różnych strefach albo po zmianie
    /// czasu). Dla par na FAT/exFAT działa zawsze, ta opcja włącza to także dla innych dysków.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IgnoreHourShift { get; set; }

    /// <summary>
    /// Filtr „uwzględnij” (FFS „Include”), ta sama składnia co wykluczenia: synchronizowane są tylko pasujące pliki
    /// i zawartość pasujących folderów. Pusta lista = wszystko. Wykluczenia działają dalej.
    /// </summary>
    public List<string> Includes { get; set; } = new();

    /// <summary>
    /// Wersjonowanie (FFS „Versioning”): usuwane i zastępowane pliki na dysku trafiają do folderu wersji z datą
    /// w nazwie zamiast do kosza systemu. Na serwerze bez zmian - kosz synchronizacji w folderze pary.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Versioning { get; set; }

    /// <summary>Folder wersji (lokalny); puste = <c>.explorer3000-wersje</c> w folderze pary.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VersioningFolder { get; set; }

    /// <summary>Ile dni trzymać wersje; 0 = bez limitu.</summary>
    public int VersionKeepDays { get; set; } = 30;

    /// <summary>
    /// Retencja „dziadek-ojciec-syn” zamiast liczby dni: dla każdego pliku najnowsza wersja z każdego z ostatnich
    /// <see cref="VersionKeepDaily"/> dni, <see cref="VersionKeepWeekly"/> tygodni i <see cref="VersionKeepMonthly"/>
    /// miesięcy (domyślnie 7 / 4 / 6), starsze usuwane. Stare zadania: false (zostaje liczba dni, nic nie znika bez pytania).
    /// </summary>
    public bool VersionGfs { get; set; }
    public int VersionKeepDaily { get; set; } = 7;
    public int VersionKeepWeekly { get; set; } = 4;
    public int VersionKeepMonthly { get; set; } = 6;

    /// <summary>Największy łączny rozmiar folderu wersji w MB (po retencji usuwane najstarsze); 0 = bez limitu.</summary>
    public long VersionMaxMB { get; set; }

    /// <summary>
    /// Limit usuwania (4.4): para jest wstrzymywana, gdy synchronizacja usunęłaby (do kosza albo folderu wersji) więcej
    /// niż tyle procent plików w celu (w obustronnej - po każdej stronie osobno). 0 = bez limitu. Cel z mniej niż
    /// <see cref="DeleteLimitMinFiles"/> plikami nie jest sprawdzany (tam kilka usunięć to od razu duży procent).
    /// Z okna można świadomie pominąć („Usuń mimo to”), z harmonogramu para zostaje wstrzymana.
    /// </summary>
    public int MaxDeletePercent { get; set; } = DefaultMaxDeletePercent;

    public const int DefaultMaxDeletePercent = 20;

    /// <summary>
    /// Po ilu dniach bez udanej kopii ostrzegać („nieaktualna”); 0 = według harmonogramu
    /// (<see cref="Services.Sync.SyncFreshness.StaleAfter"/>).
    /// </summary>
    public int StaleAfterDays { get; set; }
    public const int DeleteLimitMinFiles = 10;

    /// <summary>
    /// Znaczniki celu (<c>.explorer3000-target</c>): null = jeszcze nie pytano (pytanie po pierwszej udanej
    /// synchronizacji z okna), true = oznaczaj cele, false = użytkownik nie chce znaczników.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MarkTargets { get; set; }

    /// <summary>
    /// Uruchom, gdy podłączę dysk celu (4.9): gdy program działa (także w tle), zamontowanie dysku zapamiętanego
    /// w <see cref="SyncPair.RightTarget"/> / <see cref="SyncPair.LeftTarget"/> (UUID) uruchamia zadanie jak harmonogram.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RunOnTargetMount { get; set; }

    /// <summary>
    /// Zadanie z danymi wrażliwymi (D32): cel w chmurze tylko przez remote rclone typu <c>crypt</c> - adres
    /// <c>rclone:</c> albo folder zamontowany przez rclone. Inny remote = para wstrzymana.
    /// </summary>
    public bool Sensitive { get; set; }

    /// <summary>Limity rclone dla par z adresem <c>rclone:</c> (D32): zapytań na sekundę i równoległych sprawdzeń; 0 = bez limitu.</summary>
    public int RcloneTpsLimit { get; set; } = DefaultRcloneTpsLimit;
    public int RcloneCheckers { get; set; } = DefaultRcloneCheckers;
    public const int DefaultRcloneTpsLimit = 4;
    public const int DefaultRcloneCheckers = 3;

    /// <summary>Weryfikacja po kopiowaniu (SHA-256 źródła i celu): wyłączona, próbka albo pełna. Tylko pary dysk ↔ dysk.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [JsonConverter(typeof(LenientEnumConverter))]
    public Explorer3000.Services.Sync.SyncVerify Verify { get; set; }

    /// <summary>Polecenie przed przebiegiem (D35): błąd albo przekroczony czas wstrzymuje przebieg. Null = brak.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyncHook? Before { get; set; }

    /// <summary>Polecenie po przebiegu (D35): zawsze, gdy „przed” się udało albo go nie ma; wynik w <c>E3K_RESULT</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyncHook? After { get; set; }

    /// <summary>
    /// Okno zadania tworzy przy zapisie nowy obiekt: przenosi pola z nowszej wersji programu, których okno nie zna
    /// (zadania i terminów - termin rozpoznany po opisie).
    /// </summary>
    public void KeepUnknown(SyncJob previous)
    {
        Extra = previous.Extra;
        foreach (var s in Schedules)
            s.Extra ??= previous.Schedules.FirstOrDefault(o => o.Describe() == s.Describe())?.Extra;
    }

    public bool IsScheduled => Schedules.Count > 0;

    public string DescribeSchedules() => string.Join("; ", Schedules.Select(s => s.Describe()));

    /// <summary>Najbliższe automatyczne uruchomienie po <paramref name="now"/> (bez „przy logowaniu”); null, gdy brak terminów z godziną.</summary>
    public DateTime? NextRun(DateTime now) => Schedules.Select(s => s.NextRun(now)).Where(t => t != null).Min();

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

/// <summary>Polecenie przed albo po przebiegu zadania: program i argumenty (dzielone bez powłoki), limit czasu.</summary>
public sealed class SyncHook
{
    /// <summary>Program albo skrypt (ścieżka albo nazwa z PATH).</summary>
    public string Program { get; set; } = "";

    /// <summary>Argumenty jak w panelu skryptów (<see cref="Services.ScriptLaunch.SplitArgs"/>): bez zmiennych i powłoki.</summary>
    public string Arguments { get; set; } = "";

    public int TimeoutMinutes { get; set; } = DefaultTimeoutMinutes;
    public const int DefaultTimeoutMinutes = 10;

    [JsonIgnore]
    public bool IsSet => !string.IsNullOrWhiteSpace(Program);
}

public sealed class SyncPair
{
    /// <summary>Lewa strona (źródło w trybie lustrzanym i „Uaktualnij”).</summary>
    public string Left { get; set; } = "";

    /// <summary>Prawa strona (cel w trybie lustrzanym i „Uaktualnij”).</summary>
    public string Right { get; set; } = "";

    /// <summary>Zapamiętany cel po lewej (obustronna, scalanie): znacznik i dysk. Null = brak.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyncTargetIdentity? LeftTarget { get; set; }

    /// <summary>Zapamiętany cel po prawej: znacznik i dysk. Null = brak.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SyncTargetIdentity? RightTarget { get; set; }

    /// <summary>Tylko w kopii zadania na czas przebiegu „źródło z migawki”: <see cref="Left"/> leży w migawce.</summary>
    internal Services.Sync.SnapshotOrigin? Snapshot { get; set; }
}

/// <summary>
/// Tożsamość folderu celu: id ze znacznika <c>.explorer3000-target</c> w tym folderze i dysk, na którym leżał przy
/// oznaczeniu (Linux: UUID systemu plików i punkt montowania; Windows: GUID woluminu i jego ścieżka).
/// </summary>
public sealed class SyncTargetIdentity
{
    public string? Marker { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FsUuid { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mount { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? MarkedUtc { get; set; }
}

[JsonConverter(typeof(LenientEnumConverter))]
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
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    [JsonIgnore]
    public bool FromNewerVersion => !Enum.IsDefined(Kind) || !Enum.IsDefined(Day);

    public SyncScheduleKind Kind { get; set; } = SyncScheduleKind.Daily;

    /// <summary>Godzina uruchomienia (Daily, Weekly), np. "21:00".</summary>
    public string Time { get; set; } = "21:00";

    /// <summary>Dzień tygodnia dla Weekly.</summary>
    [JsonConverter(typeof(LenientEnumConverter))]
    public DayOfWeek Day { get; set; } = DayOfWeek.Sunday;

    /// <summary>Odstęp dla Interval, w minutach - jedna z <see cref="IntervalChoices"/> (dzielą dobę równo, więc da się je zapisać w cronie).</summary>
    public int IntervalMinutes { get; set; } = 60;

    public static readonly int[] IntervalChoices = { 5, 10, 15, 30, 60, 120, 180, 240, 360, 720 };

    public static string IntervalLabel(int minutes) => minutes switch
    {
        < 60 => L.T($"co {minutes} minut"),
        60 => L.T("co godzinę"),
        _ when minutes / 60 is 2 or 3 or 4 => L.T($"co {minutes / 60} godziny"),
        _ => L.T($"co {minutes / 60} godzin"),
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
            SyncScheduleKind.Daily => L.T($"codziennie o {at}"),
            SyncScheduleKind.Weekly => L.T($"co tydzień, {DayName(Day)} o {at}"),
            SyncScheduleKind.Interval => IntervalLabel(ValidInterval()),
            _ => L.T("przy logowaniu"),
        };
    }

    /// <summary>
    /// Najbliższy termin po <paramref name="now"/> (czas lokalny). Odstępy liczą się od północy, jak w Harmonogramie
    /// zadań Windows i w cronie. „Przy logowaniu” nie ma terminu (null).
    /// </summary>
    public DateTime? NextRun(DateTime now)
    {
        var (h, m) = ParsedTime();
        switch (Kind)
        {
            case SyncScheduleKind.Daily:
            {
                var t = now.Date.AddHours(h).AddMinutes(m);
                return t > now ? t : t.AddDays(1);
            }
            case SyncScheduleKind.Weekly:
            {
                var t = now.Date.AddHours(h).AddMinutes(m).AddDays(((int)Day - (int)now.DayOfWeek + 7) % 7);
                return t > now ? t : t.AddDays(7);
            }
            case SyncScheduleKind.Interval:
            {
                int every = ValidInterval();
                var minutes = (int)(now - now.Date).TotalMinutes / every * every + every;
                return now.Date.AddMinutes(minutes);
            }
            default:
                return null;
        }
    }

    public static string DayName(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => L.T("poniedziałek"),
        DayOfWeek.Tuesday => L.T("wtorek"),
        DayOfWeek.Wednesday => L.T("środa"),
        DayOfWeek.Thursday => L.T("czwartek"),
        DayOfWeek.Friday => L.T("piątek"),
        DayOfWeek.Saturday => L.T("sobota"),
        _ => L.T("niedziela"),
    };
}
