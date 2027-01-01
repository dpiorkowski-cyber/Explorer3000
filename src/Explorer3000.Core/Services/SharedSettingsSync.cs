using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Explorer3000.Services;

public sealed class SharedSettingsException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Element wspólnych ustawień w wyniku: rodzaj (np. „ulubione”) i nazwa dla użytkownika.</summary>
public sealed record SharedItem(string Section, string Name);

/// <summary>Element zmieniony na obu komputerach, do wyboru wersji. Różnice to tylko te cechy, które nie są takie same.</summary>
public sealed record SharedConflict(string Key, string Name, bool RemovedHere, bool RemovedThere, IReadOnlyList<SharedDifference> Differences)
{
    /// <summary>Podpis wyboru: skutek na obu komputerach.</summary>
    public static string Choice(bool removed) => removed ? L.T("usuń na obu") : L.T("ta wersja");
}

public enum SharedHealth { Off, Todo, Works, Fails }

/// <summary>Stan wspólnych ustawień na tym komputerze: jedno zdanie i co dalej.</summary>
/// <param name="News">Osobny wiersz, że z drugiego komputera przyszły zmiany; pusty = nie ma ich.</param>
public sealed record SharedStatus(SharedHealth Health, string Title, string Detail, bool AsksPassword = false, string News = "");

/// <summary>Co się stało przy synchronizacji.</summary>
public sealed class SharedReport
{
    public List<SharedItem> Changed { get; } = new();
    public List<SharedItem> Removed { get; } = new();
    public List<SharedItem> Sent { get; } = new();
    /// <summary>Zmienione na obu komputerach i nikt nie wybrał wersji: zostały bez zmian po obu stronach.</summary>
    public List<SharedItem> Waiting { get; } = new();
    public List<SharedItem> NotApplied { get; } = new();

    /// <summary>Rodzaje ustawień, których teraz nie dało się odczytać (np. zablokowana baza hostów).</summary>
    public List<string> Skipped { get; } = new();

    /// <summary>Ile elementów było już takich samych po obu stronach.</summary>
    public int Same { get; internal set; }

    public bool Nothing => Changed.Count + Removed.Count + Sent.Count + NotApplied.Count == 0;

    /// <summary>Wynik w jednym wierszu, do paska stanu.</summary>
    public string Headline
    {
        get
        {
            var text = Nothing && Waiting.Count == 0
                ? L.T("Wspólne ustawienia: bez zmian.")
                : L.T($"Wspólne ustawienia: zmienione tutaj {Changed.Count}, usunięte tutaj {Removed.Count}, wysłane {Sent.Count}.");
            if (Waiting.Count > 0) text += " " + L.T($"Zmienione na obu komputerach, czekają na Twój wybór: {Waiting.Count}. Otwórz „Wspólne ustawienia” i kliknij „Synchronizuj teraz”.");
            if (NotApplied.Count > 0) text += " " + L.T($"Nie udało się zastosować: {NotApplied.Count}.");
            return text;
        }
    }

    /// <summary>Cały wynik, do okna: pod wierszem z liczbami osobne grupy, a w nich po jednym elemencie w wierszu.</summary>
    public string Details
    {
        get
        {
            var text = new StringBuilder(Headline);
            void Add(string header, IEnumerable<SharedItem> items)
            {
                foreach (var group in items.GroupBy(i => i.Section))
                {
                    text.Append($"\n\n{header} {group.Key} ({group.Count()})");
                    foreach (var item in group) text.Append("\n  ").Append(item.Name);
                }
            }
            Add(L.T("Nie udało się zastosować:"), NotApplied);
            Add(L.T("Czekają na wybór wersji:"), Waiting);
            Add(L.T("Zmienione tutaj:"), Changed);
            Add(L.T("Usunięte tutaj:"), Removed);
            Add(L.T("Wysłane:"), Sent);
            if (Same > 0 && !Nothing) text.Append($"\n\n{L.T($"Takie same na obu komputerach: {Same}")}");
            if (Skipped.Count > 0) text.Append($"\n\n{L.T("Pominięte (teraz niedostępne):")} {string.Join(", ", Skipped)}");
            return text.ToString();
        }
    }
}

/// <summary>
/// Wybrane ustawienia wspólne dla kilku komputerów przez jeden zaszyfrowany plik we wskazanym folderze (folder
/// synchronizowany chmurą, udział sieciowy). Kolejność: <see cref="Load"/> (w tle), <see cref="Prepare"/>
/// i <see cref="Apply"/> (wątek UI), <see cref="Store"/> (w tle).
/// </summary>
public sealed class SharedSettingsSync(string folder, string password, string? stateDir = null, string? computer = null)
{
    public const string FileName = "explorer3000-wspolne.e3ksync"; // i18n: bez tłumaczenia (nazwa pliku)
    public const string SecretTarget = "Explorer3000/shared-settings";
    const string AppName = "Explorer3000";
    const int Version = 1;
    const int HistoryLimit = 100;
    const long MaxFile = 64L * 1024 * 1024;
    const int MassDeleteFrom = 3;

    internal sealed class FileData
    {
        public string App { get; set; } = "";
        public int Version { get; set; }
        /// <summary>Stały identyfikator tego zestawu ustawień (nowy plik = nowy zestaw).</summary>
        public string SetId { get; set; } = "";
        public string Revision { get; set; } = "";
        /// <summary>Wcześniejsze rewizje, od najnowszej: po nich widać, czy plik nie cofnął się do starszej wersji.</summary>
        public List<string> History { get; set; } = new();
        public DateTime WrittenUtc { get; set; }
        public string WrittenBy { get; set; } = "";
        public Dictionary<string, string> Items { get; set; } = new();
    }

    internal sealed class BaseData
    {
        public string SetId { get; set; } = "";
        public string Revision { get; set; } = "";
        public Dictionary<string, string> Items { get; set; } = new();
        /// <summary>Ile elementów czeka na wybór wersji.</summary>
        public int Waiting { get; set; }
        /// <summary>
        /// Zawartość pliku sprzed ostatniego zapisu stąd i ostatnia od innego komputera. Gdy dwa komputery zapiszą plik,
        /// zanim chmura go prześle, zostaje jeden z nich: wspólny przodek pozwala złączyć zmiany bez zgadywania, co usunięto.
        /// </summary>
        public List<AncestorData> Ancestors { get; set; } = new();
    }

    internal sealed class AncestorData
    {
        public string Revision { get; set; } = "";
        public bool FromOther { get; set; }
        public Dictionary<string, string> Items { get; set; } = new();
    }

    public sealed class State
    {
        internal FileData? Remote;
        internal BaseData? Base;
        internal byte[]? Hash;
        internal bool Rejected;
        /// <summary>Wersja pliku z ostatniej synchronizacji tutaj, także gdy <see cref="Base"/> do niego nie pasuje; null = nie było żadnej.</summary>
        internal string? LastRevision;

        internal bool HasNews => Remote != null && LastRevision != null && LastRevision != Remote.Revision;

        /// <summary>Ten komputer już synchronizował, a pliku w folderze nie ma (np. folder chmury jeszcze się nie pobrał).</summary>
        public bool FileMissing { get; internal set; }
        public bool FileExists => Remote != null;

        /// <summary>Czy plik ma tę samą zawartość: po długim namyśle w oknie mógł przyjść nowszy.</summary>
        public bool SameFile(State other) => (Hash ?? []).AsSpan().SequenceEqual(other.Hash ?? []);
        public string? WrittenBy => Remote?.WrittenBy;
        public DateTime? WrittenUtc => Remote?.WrittenUtc;
    }

    public sealed class Plan
    {
        internal readonly State State;
        internal readonly List<ISharedSection> Sections;
        internal readonly SharedMerge.Result Merge;
        internal readonly Dictionary<string, string> Local;
        internal readonly SharedReport Report;
        internal bool Applied;

        internal Plan(State state, List<ISharedSection> sections, SharedMerge.Result merge, Dictionary<string, string> local, SharedReport report) =>
            (State, Sections, Merge, Local, Report) = (state, sections, merge, local, report);

        /// <summary>
        /// Zmienione na obu komputerach, bez wybranej wersji. Zostaną bez zmian, chyba że <see cref="Prepare"/> dostanie wybory.
        /// </summary>
        public List<SharedConflict> Conflicts { get; } = new();

        /// <summary>Nazwa komputera, który ostatnio zapisał wspólny plik; null = ten albo nieznany.</summary>
        public string? OtherComputer { get; internal set; }

        /// <summary>Gdy niepusta: duża część elementów zniknie - przed <see cref="Apply"/> trzeba zapytać użytkownika.</summary>
        public List<string> MassDelete { get; } = new();
    }

    readonly string _stateDir = stateDir ?? ConfigService.Dir;
    readonly string _computer = computer ?? Environment.MachineName;

    public string FilePath => Path.Combine(folder, FileName);

    /// <summary>
    /// Stan wspólnych ustawień na tym komputerze, do okna. „Działa” jest dopiero wtedy, gdy plik otworzył się zapamiętanym
    /// hasłem, a ten komputer już z nim synchronizował. Na drugim komputerze widać też, czy plik zdążył się pobrać z chmury.
    /// Odszyfrowuje plik, więc poza wątkiem okna.
    /// </summary>
    /// <param name="password">Zapamiętane hasło pliku; null = brak.</param>
    /// <param name="locked">Hasło jest w zablokowanej bazie hostów, więc nie wiadomo, czy pasuje.</param>
    public static SharedStatus Status(string? folder, string? password, bool locked = false, string? stateDir = null)
    {
        if (string.IsNullOrEmpty(folder))
            return new(SharedHealth.Off, L.T("Nieskonfigurowane."), L.T("Wybierz folder, który sam się kopiuje między komputerami, np. z chmury."));
        if (!Directory.Exists(folder))
            return new(SharedHealth.Fails, L.T("Nie działa: folder jest niedostępny."), L.T("Podłącz dysk albo włącz chmurę, która tworzy ten folder. Możesz też wybrać inny."));
        var sync = new SharedSettingsSync(folder, password ?? "", stateDir);
        bool there = File.Exists(sync.FilePath);
        if (locked)
            return new(SharedHealth.Todo, L.T("Baza hostów jest zablokowana."), L.T("Jest w niej hasło pliku. „Synchronizuj teraz” poprosi o hasło główne."));
        if (string.IsNullOrEmpty(password))
            return there
                ? new(SharedHealth.Todo, L.T("Jest tu plik z innego komputera."), L.T("Zostało wpisanie jego hasła, tego samego co na tamtym komputerze."), AsksPassword: true)
                : new(SharedHealth.Todo, L.T("Pliku jeszcze tu nie ma."), L.T("Na pierwszym komputerze ustaw hasło. Na kolejnym poczekaj, aż plik się tu pobierze."));
        try
        {
            var state = sync.Load();
            if (state.FileMissing)
                return new(SharedHealth.Fails, L.T("Nie działa: pliku nie ma już w folderze."), L.T("Poczekaj, aż chmura go pobierze, albo kliknij „Synchronizuj teraz”, żeby utworzyć go od nowa."));
            if (state.Remote == null)
                return new(SharedHealth.Todo, L.T("Gotowe do pierwszej synchronizacji."), L.T("Kliknij „Synchronizuj teraz”. Jeśli to kolejny komputer, poczekaj, aż plik się tu pobierze."));
            if (state.Base == null && !state.Rejected)
                return new(SharedHealth.Todo, L.T("Hasło pasuje do pliku."), L.T("Zostało połączenie ustawień: kliknij „Synchronizuj teraz”."));
            var last = L.T($"Ostatnia synchronizacja: {Sync.SyncPlanRow.Relative(File.GetLastWriteTime(sync.BasePath))}.");
            if (state.Base is { Waiting: > 0 } waiting)
                return new(SharedHealth.Todo, L.T("Zostało wybranie wersji."), L.T($"Zmienione na obu komputerach: {waiting.Waiting}. Kliknij „Synchronizuj teraz”, program zapyta, co zostawić.") + " " + last);
            return new(SharedHealth.Works, L.T("Skonfigurowane, działa."), last,
                News: state.HasNews ? L.T($"Są nowe zmiany z komputera {state.Remote.WrittenBy}: kliknij „Synchronizuj teraz”.") : "");
        }
        catch (WrongPasswordException)
        {
            return new(SharedHealth.Fails, L.T("Nie działa: hasło nie pasuje do pliku."), L.T("Wpisz hasło, które ustawiono na innym komputerze."), AsksPassword: true);
        }
        catch (Exception ex) when (ex is SharedSettingsException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new(SharedHealth.Fails, L.T("Nie działa."), ex.Message);
        }
    }

    /// <summary>Znacznik pliku i stanu tego komputera: gdy się zmieni, okno czyta <see cref="Status"/> od nowa.</summary>
    public static string Stamp(string? folder, string? stateDir = null)
    {
        if (string.IsNullOrEmpty(folder)) return "";
        var sync = new SharedSettingsSync(folder, "", stateDir);
        try { return $"{Directory.Exists(folder)} {StampOf(sync.FilePath)} {StampOf(sync.BasePath)}"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "?"; }
    }

    static string? StampOf(string path) => new FileInfo(path) is { Exists: true } f ? $"{f.Length}:{f.LastWriteTimeUtc.Ticks}" : null;

    /// <summary>Znacznik samego wspólnego pliku; null = nie ma go albo nie da się go teraz odczytać.</summary>
    internal static string? FileStamp(string folder)
    {
        try { return StampOf(Path.Combine(folder, FileName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Zmiany z drugiego komputera, których tu jeszcze nie ma; null = nie ma ich albo ten komputer jeszcze nie synchronizował.
    /// Bez hasła pliku nie da się otworzyć, więc rozstrzyga <see cref="SeenPath"/>: czy to ten sam plik co po ostatniej synchronizacji.
    /// </summary>
    internal static SharedNews? FindNews(string folder, string? password, string? stateDir)
    {
        var sync = new SharedSettingsSync(folder, password ?? "", stateDir);
        if (!File.Exists(sync.BasePath)) return null;
        if (string.IsNullOrEmpty(password))
        {
            if (sync.ReadFile() is not { } data) return null;
            var (now, seen) = (HashText(SHA256.HashData(data)), sync.ReadSeen());
            // Stan zapisany przez 3.0.0 nie ma skrótu: do pierwszej synchronizacji zostaje data.
            bool other = seen != null ? seen != now : File.GetLastWriteTimeUtc(sync.FilePath) > File.GetLastWriteTimeUtc(sync.BasePath);
            return other ? new(now, null) : null;
        }
        var state = sync.Load();
        return state.HasNews ? new(state.Remote!.Revision, state.Remote.WrittenBy) : null;
    }

    string BasePath => Path.Combine(_stateDir, "shared-base.e3k");

    /// <summary>
    /// Skrót zaszyfrowanego pliku z ostatniej synchronizacji tutaj, do odczytu bez hasła. Data by nie wystarczyła: chmura
    /// zachowuje tę z drugiego komputera, więc plik, który dotarł później, może być starszy od ostatniej synchronizacji.
    /// </summary>
    string SeenPath => Path.Combine(_stateDir, "shared-seen.txt");

    static string HashText(byte[] hash) => Convert.ToHexString(hash);

    string? ReadSeen()
    {
        try { return File.ReadAllText(SeenPath).Trim() is { Length: 64 } hash ? hash : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Poprzednia zawartość wspólnego pliku sprzed usunięć albo konfliktów (na tym komputerze).</summary>
    public string PreviousPath => Path.Combine(_stateDir, "shared-previous.e3ksync");

    /// <summary>Odczyt wspólnego pliku i stanu tego komputera. Złe hasło = <see cref="WrongPasswordException"/>.</summary>
    public State Load()
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new SharedSettingsException(L.T($"Folder wspólnych ustawień jest niedostępny:\n{folder}"));
        var state = new State();
        var data = ReadFile();
        if (data != null)
        {
            state.Hash = SHA256.HashData(data);
            state.Remote = ReadShared(data);
        }
        state.Base = ReadBase();
        state.LastRevision = state.Base?.Revision;
        if (state.Remote == null) state.FileMissing = state.Base != null;
        else if (state.Base is { } b && b.SetId == state.Remote.SetId && b.Revision != state.Remote.Revision && !state.Remote.History.Contains(b.Revision))
        {
            // Plik nie pochodzi od wersji, którą ten komputer widział (przywrócony starszy albo dwa zapisy naraz):
            // baza kazałaby usunąć to, czego w nim brakuje. Wspólny przodek jest bezpieczny; bez niego nic nie jest usuwane.
            var common = b.Ancestors.FirstOrDefault(a => a.Revision == state.Remote.Revision || state.Remote.History.Contains(a.Revision));
            state.Base = common == null ? null : new BaseData { SetId = b.SetId, Revision = common.Revision, Items = common.Items, Ancestors = b.Ancestors };
            state.Rejected = true;
        }
        if (state.Base != null && state.Base.SetId != state.Remote?.SetId) state.Base = null;
        return state;
    }

    byte[]? ReadFile()
    {
        try
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists) return null;
            if (info.Length > MaxFile) throw new SharedSettingsException(L.T($"Plik wspólnych ustawień jest za duży:\n{FilePath}"));
            return File.ReadAllBytes(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SharedSettingsException(L.T($"Nie udało się odczytać wspólnych ustawień:\n{FilePath}\n{ex.Message}"), ex);
        }
    }

    FileData ReadShared(byte[] data)
    {
        var plain = SecureBox.Decrypt(data, password);
        try
        {
            var file = JsonSerializer.Deserialize<FileData>(plain);
            if (file == null || file.App != AppName || file.SetId.Length == 0)
                throw new SharedSettingsException(L.T($"To nie jest plik wspólnych ustawień Explorer3000:\n{FilePath}"));
            if (file.Version > Version)
                throw new SharedSettingsException(L.T("Wspólne ustawienia zapisała nowsza wersja programu. Zaktualizuj program na tym komputerze."));
            file.Items ??= new();
            file.History ??= new();
            return file;
        }
        catch (JsonException ex)
        {
            throw new SharedSettingsException(L.T($"Plik wspólnych ustawień jest uszkodzony:\n{FilePath}"), ex);
        }
    }

    /// <summary>Brak albo nieczytelny stan = jak pierwsza synchronizacja: nic nie jest usuwane.</summary>
    BaseData? ReadBase()
    {
        try
        {
            if (!File.Exists(BasePath)) return null;
            var b = JsonSerializer.Deserialize<BaseData>(SecureBox.Decrypt(File.ReadAllBytes(BasePath), password));
            return b?.Items == null ? null : b;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or WrongPasswordException)
        {
            return null;
        }
    }

    /// <summary>Porównuje ten komputer ze wspólnym plikiem. Niczego jeszcze nie zmienia (poza identyfikatorami tych samych hostów).</summary>
    public Plan Prepare(State state, IReadOnlyList<ISharedSection> sections, IReadOnlyDictionary<string, SharedSide>? choices = null)
    {
        var remote = state.Remote?.Items ?? new Dictionary<string, string>();
        var baseItems = state.Base?.Items;
        var local = new Dictionary<string, string>(StringComparer.Ordinal);
        var readable = new List<ISharedSection>();
        var report = new SharedReport();
        foreach (var s in sections)
        {
            var items = s.Read(remote, baseItems);
            if (items == null)
            {
                report.Skipped.Add(s.Name);
                continue;
            }
            readable.Add(s);
            foreach (var (k, v) in items) local[k] = v;
        }
        bool Managed(string key) => readable.Any(s => key.StartsWith(s.Prefix, StringComparison.Ordinal));
        var merge = SharedMerge.Run(baseItems, local, remote, Managed, choices);
        var plan = new Plan(state, readable, merge, local, report);
        if (state.Remote is { WrittenBy: { Length: > 0 } by } && by != _computer) plan.OtherComputer = by;
        foreach (var s in readable)
        {
            bool Mine(string key) => key.StartsWith(s.Prefix, StringComparison.Ordinal);
            report.Same += local.Count(kv => Mine(kv.Key) && remote.GetValueOrDefault(kv.Key) == kv.Value);
            foreach (var key in merge.Waiting.Where(Mine))
            {
                var (mine, other) = (local.GetValueOrDefault(key), remote.GetValueOrDefault(key));
                plan.Conflicts.Add(new(key, s.Describe(key, mine ?? other), mine == null, other == null, s.Differences(key, mine, other)));
            }
            var here = merge.Local.Where(c => c.Value == null && Mine(c.Key)).Select(c => s.Describe(c.Key, local.GetValueOrDefault(c.Key))).ToList();
            if (Many(here.Count, local.Keys.Count(Mine))) plan.MassDelete.AddRange(here);
            var there = remote.Where(r => Mine(r.Key) && !merge.Shared.ContainsKey(r.Key)).Select(r => s.Describe(r.Key, r.Value)).ToList();
            if (Many(there.Count, remote.Keys.Count(Mine))) plan.MassDelete.AddRange(there);
        }
        return plan;
    }

    static bool Many(int removed, int all) => removed >= MassDeleteFrom && removed * 2 > all;

    /// <summary>Stosuje zmiany na tym komputerze.</summary>
    /// <param name="saveConfig">Zapis config.json; false = nieudany, wtedy stanu synchronizacji nie wolno zapisać.</param>
    public SharedReport Apply(Plan plan, Func<bool> saveConfig)
    {
        var report = plan.Report;
        var local = plan.Merge.Local;
        bool touchesConfig = plan.Sections.Any(s => s.InConfig && local.Keys.Any(k => k.StartsWith(s.Prefix, StringComparison.Ordinal)));
        var config = Path.Combine(_stateDir, "config.json");
        if (touchesConfig && File.Exists(config)) SafeFile.CopyAside(config, "przed-synchronizacja");
        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in plan.Sections)
        {
            var changes = local.Where(c => c.Key.StartsWith(s.Prefix, StringComparison.Ordinal)).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
            if (changes.Count == 0) continue;
            foreach (var key in s.Apply(changes)) failed.Add(key);
        }
        if (touchesConfig && !saveConfig())
            throw new SharedSettingsException(L.T("Nie udało się zapisać ustawień na tym komputerze, więc wspólny plik zostaje bez zmian."));
        var remote = plan.State.Remote?.Items ?? new Dictionary<string, string>();
        foreach (var s in plan.Sections)
        {
            bool Mine(string key) => key.StartsWith(s.Prefix, StringComparison.Ordinal);
            SharedItem Item(string name) => new(s.Name, name);
            foreach (var (key, value) in local.Where(c => Mine(c.Key)))
            {
                var item = Item(s.Describe(key, value ?? plan.Local.GetValueOrDefault(key)));
                if (failed.Contains(key)) report.NotApplied.Add(item);
                else if (value == null) report.Removed.Add(item);
                else report.Changed.Add(item);
            }
            foreach (var (key, value) in plan.Merge.Shared.Where(c => Mine(c.Key)))
                if (remote.GetValueOrDefault(key) != value) report.Sent.Add(Item(s.Describe(key, value)));
            foreach (var (key, value) in remote.Where(c => Mine(c.Key) && !plan.Merge.Shared.ContainsKey(c.Key)))
                report.Sent.Add(Item(L.T($"usunięcie: {s.Describe(key, value)}")));
            foreach (var key in plan.Merge.Waiting.Where(Mine))
                report.Waiting.Add(Item(s.Describe(key, plan.Local.GetValueOrDefault(key) ?? remote.GetValueOrDefault(key))));
        }
        // Nieudane: baza pamięta stan sprzed synchronizacji, więc następnym razem zmiana przyjdzie ponownie.
        foreach (var key in failed)
        {
            if (plan.Local.TryGetValue(key, out var old)) plan.Merge.Base[key] = old;
            else plan.Merge.Base.Remove(key);
        }
        plan.Applied = true;
        return report;
    }

    /// <summary>Zapisuje wspólny plik (gdy coś się zmieniło) i stan tego komputera.</summary>
    public void Store(Plan plan)
    {
        if (!plan.Applied) throw new InvalidOperationException("Apply");
        var state = plan.State;
        var shared = plan.Merge.Shared;
        try
        {
            var current = ReadFile();
            if (current == null ? state.Hash != null : state.Hash == null || !SHA256.HashData(current).AsSpan().SequenceEqual(state.Hash))
                throw new SharedSettingsException(L.T("Wspólny plik zmienił się w trakcie (zapisał go drugi komputer). Synchronizuj jeszcze raz."));
            var file = state.Remote;
            var hash = state.Hash;
            var ancestors = state.Base?.Ancestors ?? new();
            if (file == null || !Same(file.Items, shared))
            {
                bool loses = plan.Merge.Conflicts.Count > 0 || file?.Items.Keys.Any(k => !shared.ContainsKey(k)) == true;
                if (current != null && loses) SafeFile.Write(PreviousPath, current);
                file = new FileData
                {
                    App = AppName,
                    Version = Version,
                    SetId = file?.SetId ?? NewId(),
                    Revision = NewId(),
                    History = file == null ? new() : file.History.Prepend(file.Revision).Take(HistoryLimit).ToList(),
                    WrittenUtc = DateTime.UtcNow,
                    WrittenBy = _computer,
                    Items = shared,
                };
                var data = Encrypt(file);
                SafeFile.Write(FilePath, data);
                hash = SHA256.HashData(data);
                if (state.Remote is { } read)
                    ancestors = ancestors.Where(a => a.FromOther).Take(1)
                        .Prepend(new AncestorData { Revision = read.Revision, FromOther = read.WrittenBy != _computer, Items = read.Items }).ToList();
            }
            SafeFile.Write(BasePath, Encrypt(new BaseData
            {
                SetId = file.SetId, Revision = file.Revision, Items = plan.Merge.Base, Waiting = plan.Merge.Waiting.Count, Ancestors = ancestors,
            }));
            SafeFile.Write(SeenPath, Encoding.ASCII.GetBytes(HashText(hash!)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SharedSettingsException(L.T($"Nie udało się zapisać wspólnych ustawień:\n{FilePath}\n{ex.Message}"), ex);
        }
    }

    static string NewId() => Guid.NewGuid().ToString("N")[..16];

    static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    byte[] Encrypt<T>(T value)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(value);
        try { return SecureBox.Encrypt(plain, password); }
        finally { Array.Clear(plain); }
    }

    /// <summary>Zapomina stan tego komputera (po wyłączeniu synchronizacji albo zmianie folderu).</summary>
    public static void Forget(string? stateDir = null)
    {
        try
        {
            foreach (var name in new[] { "shared-base.e3k", "shared-seen.txt" })
                File.Delete(Path.Combine(stateDir ?? ConfigService.Dir, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
