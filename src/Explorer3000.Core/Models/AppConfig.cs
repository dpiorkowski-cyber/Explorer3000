using System.IO;
using System.Text.Json.Serialization;
using Explorer3000.Services;

namespace Explorer3000.Models;

public sealed class AppConfig
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public List<Workspace> Workspaces { get; set; } = new();
    public int ActiveWorkspace { get; set; }

    /// <summary>System | Light | Dark</summary>
    /// <summary>System | Light | Dark. Nowy użytkownik: ciemny (decyzja właściciela); zapisany config zachowuje wybór.</summary>
    public string ThemeMode { get; set; } = "Dark";

    /// <summary>Motyw kolorów: identyfikator gotowego (<see cref="BuiltInThemes"/>) albo własnego (<see cref="ThemeStore"/>); pusty = domyślny.</summary>
    public string ColorTheme { get; set; } = "";

    /// <summary>Własne motywy z wersji 2.0.0. Przy starcie przechodzą do katalogu motywów (<see cref="ThemeStore.TakeOver"/>) i lista zostaje pusta.</summary>
    public List<ColorTheme> ColorThemes { get; set; } = new();

    /// <summary>
    /// Skąd jest tło głównego okna: "" = własny obrazek (<see cref="BackgroundPicture"/>), a gdy go nie wybrano, tło z motywu;
    /// <see cref="WindowBackground.FromTheme"/> = z motywu, choć własny obrazek jest wybrany; <see cref="WindowBackground.Off"/> = żadne.
    /// </summary>
    public string BackgroundSource { get; set; } = "";

    /// <summary>Własny obrazek w tle głównego okna: pełna ścieżka pliku; pusta = nie wybrano.</summary>
    public string BackgroundPicture { get; set; } = "";

    /// <summary>Własny obrazek powtarzany w kafelkach zamiast jednego na całe okno.</summary>
    public bool BackgroundTiled { get; set; }

    /// <summary>Przyciemnienie własnego obrazka w procentach: ile z niego zakrywa kolor tła okna.</summary>
    public int BackgroundDim { get; set; } = Services.BackgroundPicture.DefaultDim;

    /// <summary>Przyciemnienie obrazka z wybranego motywu, jeśli użytkownik je zmienił; null = takie, jak podaje motyw.</summary>
    public int? ThemeBackgroundDim { get; set; }

    /// <summary>Język interfejsu: System (domyślnie: polski przy polskim systemie, inaczej angielski) | pl | en. Zmiana po ponownym uruchomieniu.</summary>
    public string Language { get; set; } = L.SystemSetting;

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1500;
    public double WindowHeight { get; set; } = 900;
    public bool WindowMaximized { get; set; }

    public List<PinnedFolder> Pinned { get; set; } = new();

    /// <summary>Grupy „Przypiętych” (ukośnik = podgrupa) w kolejności wyświetlania; także puste.</summary>
    public List<string> PinnedGroups { get; set; } = new();

    /// <summary>Grupy „Przypiętych” zwinięte do samego nagłówka.</summary>
    public List<string> PinnedGroupsCollapsed { get; set; } = new();
    public double SidebarWidth { get; set; } = 240;
    /// <summary>Węziej nagłówki „Hosty” i „Przypięte” nie mieszczą się obok swoich przycisków.</summary>
    public const double MinSidebarWidth = 190;
    public bool SidebarVisible { get; set; } = true;
    public bool SidebarThisPcExpanded { get; set; } = true;
    public bool SidebarUserExpanded { get; set; } = true;
    /// <summary>Okno programu zawsze na wierzchu (przycisk na górnym pasku).</summary>
    public bool AlwaysOnTop { get; set; }
    public bool SidebarCloudExpanded { get; set; } = true;
    public bool SidebarNetworkExpanded { get; set; } = true;
    public bool SidebarVirtualExpanded { get; set; } = true;
    /// <summary>„Przypięte” na dole paska: udział w wysokości (belka) i zwinięcie do samego nagłówka.</summary>
    public double SidebarPinnedRatio { get; set; } = 0.35;
    public bool SidebarPinnedCollapsed { get; set; }
    /// <summary>Lokalizacje sieciowe dodane ręcznie (<c>\\serwer</c> albo <c>\\serwer\udział</c>), w sekcji „Sieć”.</summary>
    public List<string> NetworkPlaces { get; set; } = new();

    /// <summary>
    /// Kolejność elementów w sekcjach paska bocznego ustawiona przez użytkownika (sekcja → klucze, zwykle ścieżki).
    /// Elementów spoza listy (nowy dysk, nowa chmura) nie ma w kolejności - trafiają na koniec sekcji.
    /// </summary>
    public Dictionary<string, List<string>> SidebarOrder { get; set; } = new();

    /// <summary>Menu „Widok”: pliki ukryte (wyszarzone; chronione pliki systemowe Windows dalej schowane) i rozszerzenia nazw.</summary>
    public bool ShowHidden { get; set; }

    /// <summary>Domyślny format w „Spakuj…” (<c>Archives.PackFormat</c>: 0 zip, 1 tar.gz, 2 7z). Zmienia go tylko „Ustaw jako domyślne” (<c>PackDefaults</c>).</summary>
    public int PackDefaultFormat { get; set; } = 2;

    /// <summary>Domyślny stopień kompresji w „Spakuj…” (<c>PackLevel</c>: 0 zwykły, 1 szybki, 2 mały plik).</summary>
    public int PackDefaultLevel { get; set; }

    /// <summary>„Spakuj…”: dowiązania symboliczne zapisywane jako dowiązania (część ustawień domyślnych; na początku wyłączone).</summary>
    public bool PackKeepLinks { get; set; }
    public bool ShowExtensions { get; set; } = true;

    /// <summary>Sekcja „Hosty” w pasku bocznym rozwinięta (zwinięte grupy są w bazie hostów).</summary>
    public bool SidebarHostsExpanded { get; set; } = true;
    public bool SidebarSharesExpanded { get; set; } = true;
    public bool SidebarSearchesExpanded { get; set; } = true;
    /// <summary>Zapisane wyszukiwania (sekcja „Wyszukiwania” w pasku bocznym).</summary>
    public List<SavedSearch> SavedSearches { get; set; } = new();
    /// <summary>Grupa „Z systemu” w „Udostępnione” (udziały i serwery ustawione poza programem).</summary>
    public bool SidebarSystemSharesExpanded { get; set; } = true;

    /// <summary>
    /// Zapisane połączenia SFTP / FTP sprzed sekcji „Hosty” (bez haseł). Przy starcie (albo po odblokowaniu bazy)
    /// przenoszone do bazy hostów i czyszczone - nowe połączenia są tylko w bazie hostów.
    /// </summary>
    [JsonConverter(typeof(KeepNewerItems))]
    public List<RemoteConnection> RemoteConnections { get; set; } = new();

    /// <summary>Okno „Baza hostów”: automatyczna blokada i kopie zapasowe bazy hostów.</summary>
    public HostsVaultSettings HostsVault { get; set; } = new();

    /// <summary>Wspólne ustawienia dla kilku komputerów (folder i czy przy starcie; hasło w magazynie haseł).</summary>
    public SharedSettingsOptions SharedSettings { get; set; } = new();

    /// <summary>Lokalny model, który dopisuje zdania do raportu z Porządków (domyślnie wyłączony).</summary>
    public LocalModelOptions LocalModel { get; set; } = new();

    /// <summary>Widok → Rozmiary folderów: liczone w tle i pokazywane w kolumnie „Rozmiar”.</summary>
    public bool ShowFolderSizes { get; set; }

    /// <summary>Okienko podglądu po prawej od paneli (menu Widok, Alt+P) i jego szerokość.</summary>
    public bool PreviewVisible { get; set; }
    public double PreviewWidth { get; set; } = 360;

    /// <summary>Panel ulubionych po prawej: przypięte pliki i skrypty otwierane jednym kliknięciem.</summary>
    public List<FavoriteFile> Favorites { get; set; } = new();

    /// <summary>Grupy ulubionych („Skrypty”, „Skrypty/Serwery” - ukośnik = podgrupa) w kolejności wyświetlania; także puste.</summary>
    public List<string> FavoriteGroups { get; set; } = new();

    /// <summary>Grupy ulubionych zwinięte do samego nagłówka.</summary>
    public List<string> FavoriteGroupsCollapsed { get; set; } = new();
    public bool FavoritesVisible { get; set; }
    public double FavoritesWidth { get; set; } = 240;

    /// <summary>Zadania synchronizacji (dół panelu ulubionych).</summary>
    [JsonConverter(typeof(KeepNewerItems))]
    public List<SyncJob> SyncJobs { get; set; } = new();

    /// <summary>Identyfikatory zadań z nowszej wersji (schowanych): ich wpisy w harmonogramie systemu zostają.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> NewerSyncJobIds => (SyncJobs as KeepingList<SyncJob>)?.Hidden
        .Select(j => j.TryGetProperty(nameof(SyncJob.Id), out var id) ? id.ToString() : "").Where(id => id.Length > 0).ToList()
        ?? (IReadOnlyList<string>)Array.Empty<string>();

    /// <summary>Grupy zadań synchronizacji (zwijane listy w panelu), w kolejności wyświetlania.</summary>
    public List<string> SyncGroups { get; set; } = new();

    /// <summary>Grupy zwinięte do samego nagłówka.</summary>
    public List<string> SyncGroupsCollapsed { get; set; } = new();

    /// <summary>Domyślne katalogi kopii (⚙ w sekcji Synchronizacja) - „Dodaj do synchronizacji” proponuje podfolder w jednym z nich.</summary>
    public List<string> SyncTargets { get; set; } = new();

    /// <summary>Foldery udostępnione w sieci lokalnej (FTPS, SMB, HTTPS), bez haseł.</summary>
    [JsonConverter(typeof(KeepNewerItems))]
    public List<SharedFolder> SharedFolders { get; set; } = new();

    /// <summary>Jednorazowe linki do plików i folderów (bez sekretów - tylko skróty).</summary>
    public List<ShareLink> ShareLinks { get; set; } = new();

    /// <summary>Port serwera jednorazowych linków (0 = domyślny 8444). Stały, bo jest częścią wysłanych linków.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int ShareLinkPort { get; set; }

    /// <summary>
    /// Linux: nazwa, którą inne komputery logują się do udziałów SMB zamiast nazwy konta (Samba „username map”,
    /// ustawia kreator logowania). Null = nazwa konta. Windows: nazwa osobnego konta do udziałów
    /// (<see cref="SharedFolder.SeparateAccount"/>), null = jeszcze nie założone.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SambaLogin { get; set; }

    /// <summary>Sekcja Synchronizacja zwinięta do samego nagłówka na dole panelu.</summary>
    public bool SyncCollapsed { get; set; }

    /// <summary>Kategoria „Z systemu” (timery kopii ustawione poza programem, Linux) zwinięta do nagłówka.</summary>
    public bool SyncSystemCollapsed { get; set; }

    /// <summary>Część wysokości panelu ulubionych zajęta przez sekcję Synchronizacja (belka między nimi).</summary>
    public double SyncPaneRatio { get; set; } = 0.5;

    /// <summary>Sortowanie folderów bez własnego ustawienia (lista na górnym pasku). Domyślnie: najnowsze pierwsze.</summary>
    public string DefaultSortBy { get; set; } = "Modified";
    public bool DefaultSortDescending { get; set; } = true;

    /// <summary>
    /// Sortowanie wybrane ręcznie (klik w nagłówek) dla konkretnego folderu - obowiązuje w każdym panelu
    /// i obszarze roboczym. Klucz: znormalizowana ścieżka.
    /// </summary>
    public Dictionary<string, FolderSort> FolderSorts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Widok zapamiętany dla folderu (miniatury, miniatury z serwera) - <see cref="ViewPrefs"/>. Klucz jak w FolderSorts.</summary>
    public Dictionary<string, FolderView> FolderViews { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Skróty w stylu Total Commandera (faza 1.5, D9; domyślnie wyłączone): F3 podgląd, F4 edycja, F5 / F6 kopiuj / przenieś
    /// do drugiego panelu, Shift+F6 zmiana nazwy, F7 nowy folder, F8 usuń; odświeżanie wtedy Ctrl+R.
    /// </summary>
    public bool TotalCommanderKeys { get; set; }

    /// <summary>
    /// Własne skróty: identyfikator polecenia (<see cref="Services.Cmd"/>) → zmiany wobec zestawu domyślnego. <c>Ctrl+E</c> = dodany,
    /// <c>-F2</c> = wyłączony. Zapisują się tylko różnice, więc nowe domyślne skróty z następnej wersji działają od razu.
    /// </summary>
    public Dictionary<string, List<string>> KeyShortcuts { get; set; } = new();

    /// <summary>Ostatnio użyte w palecie poleceń, najnowsze na początku (<see cref="Services.PaletteItem.Key"/>).</summary>
    public List<string> PaletteRecent { get; set; } = new();

    /// <summary>Rozmiar miniatur w pikselach (suwak w nagłówku panelu, Ctrl+kółko).</summary>
    public int ThumbSize { get; set; } = ViewPrefs.DefaultSize;

    public MenuConfig Menu { get; set; } = MenuConfig.CreateDefault();

    /// <summary>Pliki większe niż limit nie są hashowane automatycznie (tylko F9 / "Oblicz").</summary>
    public int AnalystMaxFileSizeMb { get; set; } = 200;
    public bool AnalystAutoOnNetwork { get; set; }
    public bool AnalystAutoOnRemovable { get; set; }

    public bool RecommendedShown { get; set; }

    /// <summary>
    /// Okno „Witaj w Explorer3000” już było (albo nie jest potrzebne). Domyślnie true: config.json sprzed tego pola
    /// nie ma go w JSON, więc dotychczasowy użytkownik okna nie zobaczy. False ustawia tylko <see cref="CreateDefault"/>,
    /// czyli start bez pliku konfiguracji (nowa instalacja albo pusty EXPLORER3000_CONFIG_DIR).
    /// </summary>
    public bool FirstRunDone { get; set; } = true;

    /// <summary>Hosty: programy do RDP i VNC (okno „Programy połączeń”).</summary>
    public HostViewerSettings HostViewers { get; set; } = new();

    /// <summary>Analiza zajętości: opcje raportu Markdown dla LLM.</summary>
    public DiskReportSettings DiskReport { get; set; } = new();

    /// <summary>Linux: menedżer plików ustawiony przed przejęciem przez Explorer3000 (do przywrócenia).</summary>
    public string? PreviousFileManager { get; set; }

    /// <summary>Linux: skróty akcji „Folder domowy” (tekst GVariant, np. "['&lt;Super&gt;e']") zabrane dla Super+E, do przywrócenia.</summary>
    public string? PreviousHomeKeybinding { get; set; }

    /// <summary>
    /// Linux: edytor dla rozszerzenia („.sh” → identyfikator pliku .desktop, np. org.kde.kate.desktop) do „Edytuj”.
    /// Klucz bez rozszerzenia = nazwa pliku małymi literami (np. „makefile”).
    /// </summary>
    public Dictionary<string, string> Editors { get; set; } = new();

    /// <summary>Linux: edytor dla pozostałych plików; null = domyślny program systemu dla text/plain.</summary>
    public string? DefaultEditor { get; set; }

    /// <summary>Linux: terminal do skryptów, „Otwórz terminal tutaj” i SSH (nazwa programu, np. konsole); null = automatycznie.</summary>
    public string? PreferredTerminal { get; set; }

    /// <summary>Praca w tle: zamknięcie okna je chowa, ikona przy zegarze, start z systemem (Windows i Linux).</summary>
    public bool RunInBackground { get; set; }

    /// <summary>Linux: powiadomienie pulpitu o podłączonym dysku USB z przyciskiem, który go montuje i otwiera.</summary>
    public bool NotifyNewDrives { get; set; } = true;

    /// <summary>Linux, próba: okno na natywnym Waylandzie zamiast XWayland. Czytane przy starcie programu.</summary>
    public bool NativeWayland { get; set; }

    /// <summary>
    /// Pliki zastąpione przy kopiowaniu i przenoszeniu idą do kosza. To stan początkowy przełącznika w oknie „Pliki już
    /// istnieją”: wyłącza go ten, komu na małym dysku ważniejsze jest miejsce.
    /// </summary>
    public bool KeepReplaced { get; set; } = true;

    /// <summary>Okno postępu kopiowania / przenoszenia zamyka się samo po zakończeniu bez błędów (domyślnie zostaje z podsumowaniem).</summary>
    public bool TransferAutoClose { get; set; }

    /// <summary>Kiedy pokazywać okno postępu kopiowania / przenoszenia: według kryteriów, zawsze, nigdy.</summary>
    [JsonConverter(typeof(LenientEnumConverter))]
    public TransferProgressMode TransferProgress { get; set; } = TransferProgressMode.Criteria;

    /// <summary>Kryteria: okno od tylu MB danych do skopiowania…</summary>
    public int TransferProgressMinMb { get; set; } = 100;

    /// <summary>…albo od tylu plików (i zawsze, gdy operacja trwa dłużej niż <see cref="TransferProgressSlowSeconds"/>).</summary>
    public int TransferProgressMinItems { get; set; } = 50;

    /// <summary>Kryteria: wolny dysk albo sieć - okno także wtedy, gdy kopiowanie trwa dłużej niż tyle sekund.</summary>
    public const double TransferProgressSlowSeconds = 2;

    /// <summary>Czy pokazać okno postępu dla operacji o tym rozmiarze (tryb „według kryteriów”).</summary>
    public bool TransferProgressMeets(long bytes, int items) =>
        TransferProgress == TransferProgressMode.Always ||
        TransferProgress == TransferProgressMode.Criteria &&
        (bytes >= (long)Math.Max(0, TransferProgressMinMb) * 1024 * 1024 || items >= Math.Max(0, TransferProgressMinItems));

    /// <summary>Windows: pasek z folderami Explorer3000 przy systemowych oknach otwierania i zapisu plików.</summary>
    public bool FileDialogBar { get; set; } = true;

    /// <summary>Linux X11: pasek z folderami Explorer3000 obok okien „Otwórz / Zapisz” innych programów (domyślnie wyłączony: wysyła klawisze do cudzego okna; okno powitalne proponuje go zaznaczonego, włącza dopiero „Zastosuj”).</summary>
    public bool FolderBarEnabled { get; set; }

    /// <summary>Sprawdzanie GitHub Releases przy starcie (najwyżej raz na dobę).</summary>
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }

    /// <summary>Wersja, którą użytkownik kazał pominąć (np. "0.4.0").</summary>
    public string? SkippedUpdateVersion { get; set; }

    /// <summary>Wersja programu przy ostatnim uruchomieniu („1.5.0-experimental.4”) - „Co nowego” po aktualizacji.</summary>
    public string? LastRunVersion { get; set; }

    /// <summary>
    /// Kanał testowy aktualizacji (wydania „experimental” z GitHub Releases). Null = jak zainstalowana wersja
    /// (testowa sprawdza testowe); false po „Wróć na oficjalne wydanie”.
    /// </summary>
    public bool? ExperimentalUpdates { get; set; }

    /// <summary>
    /// Prywatne repozytorium GitHuba z wersjami testowymi („właściciel/nazwa”), podane przez użytkownika. Null = brak dostępu.
    /// Token do niego jest w magazynie haseł systemu (<see cref="Services.UpdateAccess"/>), nigdy tutaj.
    /// </summary>
    public string? ExperimentalRepo { get; set; }

    /// <summary>Ostatni zwykły (nie tymczasowy) aktywny obszar - zapisywany zamiast zakładki "Otwarte".</summary>
    [JsonIgnore]
    public int LastPersistentActive { get; set; }

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig { FirstRunDone = false };
        var ws = new Workspace { Name = L.T("Obszar Roboczy 1"), Template = "3col" };
        ws.Panes.Add(PaneState.At(KnownPaths.Downloads));
        ws.Panes.Add(PaneState.At(KnownPaths.Documents));
        ws.Panes.Add(PaneState.At(KnownPaths.Desktop));
        ws.Normalize();
        cfg.Workspaces.Add(ws);
        return cfg;
    }

    public void Normalize()
    {
        if (Workspaces.Count == 0)
            Workspaces.AddRange(CreateDefault().Workspaces);
        foreach (var ws in Workspaces)
            ws.Normalize();
        ActiveWorkspace = Math.Clamp(ActiveWorkspace, 0, Workspaces.Count - 1);
        if (ThemeMode is not ("System" or "Light" or "Dark"))
            ThemeMode = "Dark";
        ColorTheme ??= "";
        ColorThemes ??= new();
        var themeIds = BuiltInThemes.All.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        ColorThemes.RemoveAll(t => t == null || string.IsNullOrWhiteSpace(t.Id) || !themeIds.Add(t.Id));
        foreach (var t in ColorThemes)
        {
            t.Name ??= "";
            t.BasedOn ??= "";
            t.Dark ??= new();
            t.Light ??= new();
        }
        BackgroundPicture ??= "";
        BackgroundDim = Math.Clamp(BackgroundDim, 0, Services.BackgroundPicture.MaxDim);
        if (ThemeBackgroundDim is { } themeDim) ThemeBackgroundDim = Math.Clamp(themeDim, 0, Services.BackgroundPicture.MaxDim);
        if (BackgroundSource is not (WindowBackground.FromTheme or WindowBackground.Off)) BackgroundSource = "";
        if (Language is not (L.SystemSetting or L.Polish or L.English))
            Language = L.SystemSetting;
        WindowWidth = Math.Max(700, WindowWidth);
        WindowHeight = Math.Max(450, WindowHeight);
        SidebarWidth = Math.Clamp(double.IsNaN(SidebarWidth) ? 240 : SidebarWidth, MinSidebarWidth, 600);
        Pinned.RemoveAll(p => string.IsNullOrWhiteSpace(p.Path));
        Editors ??= new();
        KeyShortcuts ??= new();
        foreach (var id in KeyShortcuts.Keys.ToList())
            if ((KeyShortcuts[id] = (KeyShortcuts[id] ?? new()).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList()).Count == 0) KeyShortcuts.Remove(id);
        SavedSearches = SavedSearch.Normalize(SavedSearches);
        PaletteRecent = (PaletteRecent ?? new()).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().Take(Services.PaletteSearch.MaxRecent).ToList();
        DiskReport ??= new();
        DiskReport.Normalize();
        Favorites ??= new();
        Favorites.RemoveAll(f => f == null || string.IsNullOrWhiteSpace(f.Path));
        SyncTargets ??= new();
        SyncTargets = SyncTargets.Where(t => !string.IsNullOrWhiteSpace(t)).Take(2).ToList();
        SyncPaneRatio = Math.Clamp(double.IsNaN(SyncPaneRatio) ? 0.5 : SyncPaneRatio, 0.15, 0.85);
        SidebarPinnedRatio = Math.Clamp(double.IsNaN(SidebarPinnedRatio) ? 0.35 : SidebarPinnedRatio, 0.12, 0.85);
        NetworkPlaces ??= new();
        NetworkPlaces = NetworkPlaces.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        SidebarOrder ??= new();
        foreach (var k in SidebarOrder.Keys.ToList())
            SidebarOrder[k] = (SidebarOrder[k] ?? new()).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        SharedFolders ??= new();
        SharedFolders.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.Path));
        // Powtórzone Id (blok skopiowany ręcznie w pliku): drugi wpis dostaje własne, inaczej usunięcie jednego zabiera oba.
        var shareIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in SharedFolders)
        {
            if (string.IsNullOrWhiteSpace(s.Id) || !shareIds.Add(s.Id)) s.Id = SharedFolder.NewId();
            if (!Enum.IsDefined(s.Protocol)) s.Protocol = ShareProtocol.Ftps;
            if (!Enum.IsDefined(s.Login)) s.Login = ShareLogin.Password;
            s.Name ??= "";
            s.User ??= "";
            if (s.Port is < 0 or > 65535) s.Port = 0;
            // Skrzynka i gość zapisane zawsze z „tylko odczyt”: udział SMB bierze prawa wprost z tego pola.
            if (s.UploadOnly || s.Login == ShareLogin.Guest) s.ReadOnly = true;
        }
        ShareLinks ??= new();
        var now = DateTime.UtcNow;
        ShareLinks.RemoveAll(l => l == null || string.IsNullOrWhiteSpace(l.Path) || !l.IsActive(now));
        if (ShareLinkPort is < 1024 or > 65535) ShareLinkPort = 0;
        SyncJobs ??= new();
        SyncJobs.RemoveAll(j => j == null);
        var jobIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var j in SyncJobs)
        {
            j.Pairs ??= new();
            j.Pairs.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Left) || string.IsNullOrWhiteSpace(p.Right));
            j.Excludes ??= new();
            j.Includes ??= new();
            if (j.VersionKeepDays < 0) j.VersionKeepDays = 30;
            if (j.VersionKeepDaily < 0) j.VersionKeepDaily = 7;
            if (j.VersionKeepWeekly < 0) j.VersionKeepWeekly = 4;
            if (j.VersionKeepMonthly < 0) j.VersionKeepMonthly = 6;
            if (j.VersionMaxMB < 0) j.VersionMaxMB = 0;
            j.VersioningFolder = string.IsNullOrWhiteSpace(j.VersioningFolder) ? null : j.VersioningFolder.Trim();
            j.Schedules ??= new();
            if (j.Schedule != null)
            {
                j.Schedules.Add(j.Schedule);
                j.Schedule = null;
            }
            j.Schedules.RemoveAll(s => s == null);
            if (string.IsNullOrWhiteSpace(j.Id) || !jobIds.Add(j.Id)) j.Id = Guid.NewGuid().ToString("N")[..12];
            if (!Enum.IsDefined(j.Mode)) j.Mode = SyncMode.Update; // nigdy w tryb, który usuwa
            j.Group = string.IsNullOrWhiteSpace(j.Group) ? null : j.Group.Trim();
        }
        // Grupy (z podgrupami „A/B”): kolejność z listy, grupa wpisana tylko w elemencie dochodzi na koniec.
        Services.Trees.Sync(this).Normalize();
        Services.Trees.Pinned(this).Normalize();
        Services.FavoritesTree.Normalize(this);
        FavoritesWidth = Math.Clamp(double.IsNaN(FavoritesWidth) ? 240 : FavoritesWidth, 150, 600);
        if (!SortPrefs.IsValidKey(DefaultSortBy))
        {
            DefaultSortBy = "Modified";
            DefaultSortDescending = true;
        }
        // Deserializacja tworzy słownik bez porównywania bez wielkości liter - odtwarzamy go.
        FolderSorts = new Dictionary<string, FolderSort>(
            (FolderSorts ?? new()).Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null && SortPrefs.IsValidKey(kv.Value.By))
                .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()),
            StringComparer.OrdinalIgnoreCase);
        FolderViews = new Dictionary<string, FolderView>(
            (FolderViews ?? new()).Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value is { } v && (v.Thumbs || v.RemoteThumbs))
                .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()),
            StringComparer.OrdinalIgnoreCase);
        ThumbSize = ViewPrefs.ClampSize(ThumbSize == 0 ? ViewPrefs.DefaultSize : ThumbSize);
        Menu ??= MenuConfig.CreateDefault();
        Menu.Normalize();
        AnalystMaxFileSizeMb = Math.Clamp(AnalystMaxFileSizeMb, 1, 100_000);
        TransferProgressMinMb = Math.Clamp(TransferProgressMinMb, 0, 10_000_000);
        TransferProgressMinItems = Math.Clamp(TransferProgressMinItems, 0, 100_000_000);
        if (!Enum.IsDefined(TransferProgress)) TransferProgress = TransferProgressMode.Criteria;
        HostViewers ??= new();
        HostViewers.Normalize();
        (HostsVault ??= new()).Normalize();
        SharedSettings ??= new();
        (LocalModel ??= new()).Ignored ??= new();
    }
}

public sealed class SharedSettingsOptions
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string? Folder { get; set; }
    public bool AtStart { get; set; }
}

/// <summary>Kiedy pokazywać okno postępu kopiowania / przenoszenia.</summary>
public enum TransferProgressMode
{
    /// <summary>Od <see cref="AppConfig.TransferProgressMinMb"/> MB albo <see cref="AppConfig.TransferProgressMinItems"/> plików, albo gdy trwa długo.</summary>
    Criteria,
    Always,
    Never,
}

public sealed class Workspace
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Name { get; set; } = L.T("Obszar Roboczy");
    public string Template { get; set; } = "3col";

    /// <summary>Proporcje szerokości kolumn (traktowane jako "gwiazdki" w Grid).</summary>
    public List<double> ColumnSizes { get; set; } = new();

    /// <summary>Proporcje wysokości paneli w każdej kolumnie.</summary>
    public List<List<double>> RowSizes { get; set; } = new();

    /// <summary>Panele w kolejności: kolumna po kolumnie, z góry na dół.</summary>
    public List<PaneState> Panes { get; set; } = new();

    /// <summary>Panele "odłożone" przy zmianie na mniejszy układ - wracają, gdy układ znów się powiększy.</summary>
    public List<PaneState> SparePanes { get; set; } = new();

    /// <summary>Zakładka "Otwarte" na foldery otwierane spoza aplikacji - nie jest zapisywana.</summary>
    [JsonIgnore]
    public bool IsTemporary { get; set; }

    public void Normalize()
    {
        var def = LayoutTemplates.Get(Template);
        Template = def.Id;
        int cols = def.RowsPerColumn.Length;

        if (ColumnSizes.Count != cols || ColumnSizes.Any(s => s <= 0 || double.IsNaN(s)))
            ColumnSizes = Enumerable.Repeat(1.0, cols).ToList();

        var rows = new List<List<double>>();
        for (int c = 0; c < cols; c++)
        {
            var r = c < RowSizes.Count ? RowSizes[c] : null;
            if (r == null || r.Count != def.RowsPerColumn[c] || r.Any(s => s <= 0 || double.IsNaN(s)))
                r = Enumerable.Repeat(1.0, def.RowsPerColumn[c]).ToList();
            rows.Add(r);
        }
        RowSizes = rows;

        while (Panes.Count < def.PaneCount)
        {
            if (SparePanes.Count > 0)
            {
                Panes.Add(SparePanes[0]);
                SparePanes.RemoveAt(0);
            }
            else
            {
                Panes.Add(PaneState.At(KnownPaths.DefaultFor(Panes.Count)));
            }
        }
        if (Panes.Count > def.PaneCount)
        {
            SparePanes.InsertRange(0, Panes.Skip(def.PaneCount));
            Panes.RemoveRange(def.PaneCount, Panes.Count - def.PaneCount);
        }
        if (SparePanes.Count > 12)
            SparePanes.RemoveRange(12, SparePanes.Count - 12);

        foreach (var p in Panes)
            p.Normalize();
    }
}

public sealed class PaneState
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string HomePath { get; set; } = "";
    public string CurrentPath { get; set; } = "";

    /// <summary>Name | Modified | Type | Size</summary>
    public string SortBy { get; set; } = "Modified";
    public bool SortDescending { get; set; } = true;

    /// <summary>Włączony "Widok analityka".</summary>
    public bool AnalystView { get; set; }

    /// <summary>Linux: widok kolumnowy (foldery obok siebie) w tym panelu.</summary>
    public bool ColumnsView { get; set; }

    /// <summary>Widoczne kolumny (poza Nazwą) w zwykłym widoku i w widoku analityka.</summary>
    public List<string>? NormalColumns { get; set; }
    public List<string>? AnalystColumns { get; set; }

    /// <summary>Linux: kolumna „Uprawnienia” dopisana raz do widocznych kolumn (zmiana domyślnych w 1.5).</summary>
    public bool PermissionsShown { get; set; }

    public static readonly string[] DefaultNormalColumns = { "Modified", "Type", "Size" };
    public static readonly string[] DefaultAnalystColumns = { "Size", "Sha256", "Signature", "Motw", "Company", "OrigName" };

    public List<string> GetActiveColumns()
    {
        if (AnalystView) return AnalystColumns ??= DefaultAnalystColumns.ToList();
        return NormalColumns ??= DefaultNormalColumns.ToList();
    }

    public static PaneState At(string path) => new() { HomePath = path, CurrentPath = path };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(HomePath)) HomePath = KnownPaths.Profile;
        if (string.IsNullOrWhiteSpace(CurrentPath)) CurrentPath = HomePath;
        if (!SortPrefs.IsValidKey(SortBy))
        {
            SortBy = "Modified";
            SortDescending = true;
        }
    }
}

public sealed record LayoutTemplate(string Id, string DisplayName, int[] RowsPerColumn)
{
    public int PaneCount => RowsPerColumn.Sum();
    public override string ToString() => DisplayName;
}

public static class LayoutTemplates
{
    /// <summary>Kolejność = kolejność przełączania Ctrl+Shift+strzałkami.</summary>
    public static readonly LayoutTemplate[] All =
    {
        new("1", L.T("1 panel"), new[] { 1 }),
        new("2col", L.T("2 kolumny"), new[] { 1, 1 }),
        new("3col", L.T("3 kolumny"), new[] { 1, 1, 1 }),
        new("4col", L.T("4 kolumny"), new[] { 1, 1, 1, 1 }),
        new("6col", L.T("6 kolumn"), new[] { 1, 1, 1, 1, 1, 1 }),
        new("2rows", L.T("2 rzędy"), new[] { 2 }),
        new("grid4", "2x2", new[] { 2, 2 }),
        new("3x2", "3x2", new[] { 2, 2, 2 }),
        new("2x3", "2x3", new[] { 3, 3 }),
        new("3x3", "3x3", new[] { 3, 3, 3 }),
        new("big1plus2", L.T("1 duży + 2"), new[] { 1, 2 }),
        new("2plusbig1", L.T("2 + 1 duży"), new[] { 2, 1 }),
    };

    public static int IndexOf(string? id) => Math.Max(0, Array.FindIndex(All, t => t.Id == id));

    public static LayoutTemplate Get(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All[1];

    /// <summary>
    /// Minimalny rozmiar panelu przy <paramref name="count"/> panelach i podziałkach w <paramref name="available"/>:
    /// <paramref name="preferred"/>, jeśli tyle się mieści. Gdy nie, połowa równego podziału (ale nie mniej niż 48),
    /// żeby wszystkie panele były w oknie, a podziałki miały luz (minimum = równy podział blokuje przeciąganie).
    /// </summary>
    public static double FitMin(double available, int count, double splitters, double preferred)
    {
        if (count <= 0 || available <= 0 || double.IsNaN(available) || double.IsInfinity(available)) return preferred;
        double fit = Math.Floor((available - splitters) / count) - 1;
        if (fit >= preferred) return preferred;
        return Math.Clamp(Math.Max(Math.Floor(fit / 2), 48), 0, Math.Max(fit, 0));
    }
}

public sealed class PinnedFolder
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Path { get; set; } = "";

    /// <summary>Własna nazwa wyświetlana na pasku; null = nazwa folderu.</summary>
    public string? Name { get; set; }

    /// <summary>Grupa w „Przypiętych” („Praca”, „Praca/Klienci” - ukośnik = podgrupa); null = bez grupy.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Group { get; set; }
}

/// <summary>Wyszukiwanie zapamiętane w pasku bocznym: tekst z pola (z filtrami), zasięg i folder.</summary>
public sealed class SavedSearch
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Name { get; set; } = "";

    public string Query { get; set; } = "";

    /// <summary>Jak na liście przy polu szukania: 0 ten folder, 1 z podfolderami, 2 cały komputer (plocate), 3 w treści plików.</summary>
    public int Scope { get; set; }

    /// <summary>Folder, w którym szukać; puste = folder otwarty w panelu.</summary>
    public string Folder { get; set; } = "";

    /// <summary>Bez pustych i powtórzonych (nazwa jest kluczem, jak przy zapisywaniu).</summary>
    public static List<SavedSearch> Normalize(List<SavedSearch>? list)
    {
        var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var result = new List<SavedSearch>();
        foreach (var s in list ?? new())
        {
            if (s == null || string.IsNullOrWhiteSpace(s.Query)) continue;
            if (string.IsNullOrWhiteSpace(s.Name)) s.Name = s.Query;
            if (s.Scope is < 0 or > 3) s.Scope = 0;
            s.Folder ??= "";
            if (names.Add(s.Name)) result.Add(s);
        }
        return result;
    }
}

/// <summary>Plik przypięty w panelu ulubionych. Domyślnie link do oryginału, na życzenie z kopią zapasową.</summary>
public sealed class FavoriteFile
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Path { get; set; } = "";

    /// <summary>Własna nazwa wyświetlana w panelu; null = nazwa pliku.</summary>
    public string? Name { get; set; }

    /// <summary>„Zachowaj kopię”: kopia w katalogu danych programu, używana, gdy oryginał zniknie.</summary>
    public bool KeepCopy { get; set; }

    /// <summary>Nazwa pliku kopii w <c>FavoritesStore.CopiesDir</c>.</summary>
    public string? CopyFile { get; set; }

    /// <summary>Czas modyfikacji oryginału (UTC) w chwili zrobienia kopii - nowszy oryginał odświeża kopię.</summary>
    public DateTime? CopiedFromUtc { get; set; }

    /// <summary>Linux: uruchamianie w terminalu. null = automatycznie (skrypty w terminalu, programy bez).</summary>
    public bool? RunInTerminal { get; set; }

    /// <summary>Argumenty skryptu / programu, dzielone jak w powłoce (<c>ScriptLaunch.SplitArgs</c>), bez jej interpretacji.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; set; }

    /// <summary>Grupa w panelu („Skrypty/Serwery”); puste = bez grupy.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string Group { get; set; } = "";
}

public static class KnownPaths
{
    /// <summary>Wirtualna lokalizacja "Ten komputer" (lista dysków).</summary>
    public const string ThisPc = "::thispc";

    public static bool IsThisPc(string? path) => path == ThisPc;

    /// <summary>Wirtualna lokalizacja „Kosz” (Linux: wszystkie kosze freedesktop, te same co w Dolphinie).</summary>
    public const string Trash = "::trash";

    public static bool IsTrash(string? path) => path == Trash;

    /// <summary>Lokalizacja programu, nie folder na dysku („Ten komputer”, „Kosz”).</summary>
    public static bool IsVirtualPlace(string? path) => IsThisPc(path) || IsTrash(path);

    /// <summary>Adres wpisany w pasku, który oznacza kosz (jak w Dolphinie: <c>trash:/</c>).</summary>
    public static bool IsTrashAddress(string text) =>
        text is "trash:" or "trash:/" or "trash:///" || IsTrash(text);

    public static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Downloads => OperatingSystem.IsWindows()
        ? Path.Combine(Profile, "Downloads")
        : XdgUserDir("XDG_DOWNLOAD_DIR") ?? Path.Combine(Profile, "Downloads");

    /// <summary>Foldery użytkownika na Linuxie (zlokalizowane, np. "Pobrane") z ~/.config/user-dirs.dirs.</summary>
    public static string? XdgUserDir(string key)
    {
        try
        {
            var cfg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(cfg)) cfg = Path.Combine(Profile, ".config");
            var file = Path.Combine(cfg, "user-dirs.dirs");
            if (!File.Exists(file)) return null;
            foreach (var raw in File.ReadAllLines(file))
            {
                var line = raw.Trim();
                if (!line.StartsWith(key + "=")) continue;
                var value = line[(key.Length + 1)..].Trim().Trim('"').Replace("$HOME", Profile);
                return Directory.Exists(value) ? value : null;
            }
        }
        catch { }
        return null;
    }
    public static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
    public static string AppData => Path.Combine(Profile, "AppData");
    public static string Pictures => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    public static string Music => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
    public static string Videos => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

    public static string DefaultFor(int index) => (index % 3) switch
    {
        0 => Downloads,
        1 => Documents,
        _ => Desktop,
    };
}
