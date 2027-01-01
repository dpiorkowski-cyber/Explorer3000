using System.Text.Json.Serialization;
using Explorer3000.Services;

namespace Explorer3000.Models;

public enum MenuEntryKind
{
    /// <summary>Nasza akcja podstawowa (Otwórz, Kopiuj, Usuń...).</summary>
    Builtin,
    /// <summary>Dodatkowa akcja od nas (terminal, hash, VirusTotal...).</summary>
    Extra,
    /// <summary>Pozycja z natywnego menu Windows, rozpoznawana po nazwie.</summary>
    Windows,
    /// <summary>Własna akcja użytkownika.</summary>
    Custom,
    Separator,
    /// <summary>Miejsce podmenu "Akcje analityka".</summary>
    AnalystGroup,
    /// <summary>Podmenu "Wszystkie opcje Windows".</summary>
    WindowsAll,
}

public sealed class MenuEntry
{
    public MenuEntryKind Kind { get; set; }

    /// <summary>Id akcji (Builtin/Extra/Custom) albo nazwa pozycji Windows.</summary>
    public string Id { get; set; } = "";

    public bool Enabled { get; set; } = true;

    /// <summary>Tylko Extra/Custom: pozycja trafia do podmenu "Akcje analityka".</summary>
    public bool InAnalystSubmenu { get; set; }

    public MenuEntry Clone() => new() { Kind = Kind, Id = Id, Enabled = Enabled, InAnalystSubmenu = InAnalystSubmenu };
}

public sealed class CustomAction
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = L.T("Nowa akcja");
    public string Program { get; set; } = "";
    public string Arguments { get; set; } = "\"{path}\"";
    public string WorkingDirectory { get; set; } = "{dir}";

    /// <summary>files | folders | both | background</summary>
    public string AppliesTo { get; set; } = "files";

    /// <summary>Rozszerzenia oddzielone średnikami, np. ".exe;.dll". Puste = wszystkie.</summary>
    public string Extensions { get; set; } = "";

    /// <summary>each = osobno dla każdego zaznaczonego, once = raz dla wszystkich ({paths}).</summary>
    public string MultiMode { get; set; } = "each";

    public bool RunAsAdmin { get; set; }
    public bool HideWindow { get; set; }
    public bool Confirm { get; set; }

    public CustomAction Clone() => (CustomAction)MemberwiseClone();
}

public sealed class MenuConfig
{
    /// <summary>Pola z nowszej wersji programu - zapisywane bez zmian.</summary>
    [JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }

    public List<MenuEntry> Entries { get; set; } = new();
    public List<CustomAction> CustomActions { get; set; } = new();

    /// <summary>Ile razy użyto pozycji z "Wszystkie opcje Windows" (nazwa -> licznik).</summary>
    public Dictionary<string, int> WindowsUsage { get; set; } = new();

    /// <summary>Pozycje, przy których wybrano "Nigdy" - bez propozycji dodania.</summary>
    public List<string> WindowsNever { get; set; } = new();

    public const int SuggestAfterUses = 3;

    public static MenuConfig CreateDefault()
    {
        var m = new MenuConfig();
        void B(string id) => m.Entries.Add(new MenuEntry { Kind = MenuEntryKind.Builtin, Id = id });
        void X(string id, bool enabled = true, bool analyst = false) =>
            m.Entries.Add(new MenuEntry { Kind = MenuEntryKind.Extra, Id = id, Enabled = enabled, InAnalystSubmenu = analyst });
        void W(string label) => m.Entries.Add(new MenuEntry { Kind = MenuEntryKind.Windows, Id = label });
        void S() => m.Entries.Add(new MenuEntry { Kind = MenuEntryKind.Separator });

        // 1. Nasze akcje
        B("open");
        S();
        B("cut"); B("copy"); B("paste"); B("pasteShortcut"); B("rename"); B("createShortcut"); B("delete"); B("deletePermanent"); B("copyPath");
        S();
        B("pin"); B("favorite"); B("addSync"); B("share"); B("shareLink"); B("saveHost"); B("newFolder"); B("refresh"); B("setHome");
        S();
        // 2. Wybrane z Windows (pokazują się tylko, jeśli są w natywnym menu). Id = nazwa pozycji w natywnym menu
        // (w języku systemu, nie programu), dlatego obie wersje i bez tłumaczenia.
        W("Otwórz za pomocą"); W("Open with"); // i18n: bez tłumaczenia
        W("7-Zip");
        W("Otwórz za pomocą Code"); W("Open with Code"); // i18n: bez tłumaczenia
        W("Wyślij do"); W("Send to"); // i18n: bez tłumaczenia
        W("Nowy"); W("New"); // i18n: bez tłumaczenia
        S();
        // 3. Własne akcje użytkownika trafiają tutaj (przed dodatkowymi)
        // 4. Dodatkowe od nas
        X("terminal");
        X("notepadpp");
        X("obsidian");
        X("notepad", enabled: false);
        X("zip");
        X("unzip");
        X("compare");
        X("diskUsage");
        X("duplicates");
        X("tidy");
        X("sums");
        X("versions");
        m.Entries.Add(new MenuEntry { Kind = MenuEntryKind.AnalystGroup, Id = "analyst" });
        X("hash", analyst: true);
        X("virustotal", analyst: true);
        X("signature", analyst: true);
        X("motw", analyst: true);
        X("ads", analyst: true);
        S();
        X("properties");
        B("showInExplorer");
        S();
        // 5. Siatka bezpieczeństwa
        m.Entries.Add(new MenuEntry { Kind = MenuEntryKind.WindowsAll, Id = "windowsAll" });
        return m;
    }

    /// <summary>
    /// Wszystko, co uruchomią importowane akcje - do pokazania przed importem cudzego pliku: każda akcja z nazwą,
    /// programem i argumentami, bez skracania listy.
    /// </summary>
    public static string ImportPreview(IEnumerable<CustomAction> actions) => string.Join("\n\n", actions.Select(a =>
        $"• {PathUtil.Printable(a.Name)}{(a.RunAsAdmin ? L.T("  [JAKO ADMINISTRATOR]") : "")}\n    {PathUtil.Printable(a.Program)} {PathUtil.Printable(a.Arguments)}"));

    /// <summary>Dokłada brakujące wpisy (np. po aktualizacji aplikacji) i usuwa osierocone.</summary>
    public void Normalize()
    {
        if (Entries.Count == 0)
        {
            var def = CreateDefault();
            Entries = def.Entries;
        }
        var known = CreateDefault().Entries;
        for (int k = 0; k < known.Count; k++)
        {
            var e = known[k];
            if (e.Kind is not (MenuEntryKind.Builtin or MenuEntryKind.Extra or MenuEntryKind.AnalystGroup or MenuEntryKind.WindowsAll)) continue;
            if (Entries.Any(x => x.Kind == e.Kind && x.Id == e.Id)) continue;
            // Nowa pozycja (np. po aktualizacji) trafia za swojego poprzednika z menu domyślnego, nie na koniec.
            var prev = k > 0 ? known[k - 1] : null;
            int at = prev is { Kind: not MenuEntryKind.Separator }
                ? Entries.FindIndex(x => x.Kind == prev.Kind && x.Id == prev.Id)
                : -1;
            if (at >= 0) Entries.Insert(at + 1, e.Clone());
            else Entries.Add(e.Clone());
        }
        var actionIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in CustomActions)
            if (string.IsNullOrWhiteSpace(c.Id) || !actionIds.Add(c.Id)) c.Id = Guid.NewGuid().ToString("N")[..10];
        Entries.RemoveAll(e => e.Kind == MenuEntryKind.Custom && CustomActions.All(c => c.Id != e.Id));
        foreach (var c in CustomActions)
            if (!Entries.Any(e => e.Kind == MenuEntryKind.Custom && e.Id == c.Id))
                InsertCustomEntry(c.Id);
    }

    /// <summary>Nowa własna akcja trafia przed sekcję dodatkowych akcji.</summary>
    public void InsertCustomEntry(string id)
    {
        int at = Entries.FindIndex(e => e.Kind == MenuEntryKind.Extra);
        if (at < 0) at = Entries.Count;
        Entries.Insert(at, new MenuEntry { Kind = MenuEntryKind.Custom, Id = id });
    }

    public MenuConfig Clone() => new()
    {
        Extra = Extra,
        Entries = Entries.Select(e => e.Clone()).ToList(),
        CustomActions = CustomActions.Select(c => c.Clone()).ToList(),
        WindowsUsage = new Dictionary<string, int>(WindowsUsage),
        WindowsNever = WindowsNever.ToList(),
    };
}

/// <summary>Nazwy i opisy akcji wbudowanych.</summary>
public static class MenuCatalog
{
    public static readonly Dictionary<string, (string Label, string Gesture)> Builtins = new()
    {
        ["open"] = (L.T("Otwórz"), "Enter"),
        ["cut"] = (L.T("Wytnij"), "Ctrl+X"),
        ["copy"] = (L.T("Kopiuj"), "Ctrl+C"),
        ["paste"] = (L.T("Wklej"), "Ctrl+V"),
        ["pasteShortcut"] = (L.T("Wklej skrót"), "Ctrl+Shift+M"),
        ["rename"] = (L.T("Zmień nazwę"), "F2"),
        ["createShortcut"] = (L.T("Utwórz skrót"), "Ctrl+M"),
        ["delete"] = (L.T("Usuń"), "Del"),
        ["deletePermanent"] = (L.T("Usuń trwale"), "Shift+Del"),
        ["copyPath"] = (L.T("Kopiuj ścieżkę"), "Ctrl+Shift+C"),
        ["pin"] = (L.T("Przypnij do paska bocznego / Odepnij"), ""),
        ["favorite"] = (L.T("Dodaj do ulubionych / Usuń z ulubionych"), "Ctrl+D"),
        ["addSync"] = (L.T("Dodaj do synchronizacji…"), ""),
        ["share"] = (L.T("Udostępnij w sieci…"), ""),
        ["shareLink"] = (L.T("Udostępnij link…"), ""),
        ["saveHost"] = (L.T("Zapisz połączenie w Hostach…"), ""),
        ["newFolder"] = (L.T("Nowy folder"), "Ctrl+Shift+N"),
        ["refresh"] = (L.T("Odśwież"), "F5"),
        ["setHome"] = (L.T("Ustaw jako folder startowy panelu"), ""),
        ["showInExplorer"] = (L.T("Pokaż w Eksploratorze Windows"), ""),
    };

    public static readonly Dictionary<string, (string Label, string Description)> Extras = new()
    {
        ["terminal"] = (L.T("Otwórz terminal tutaj"), L.T("Windows Terminal albo PowerShell w bieżącym folderze")),
        ["notepadpp"] = (L.T("Otwórz w Notepad++"), L.T("Tylko jeśli Notepad++ jest zainstalowany")),
        ["obsidian"] = (L.T("Otwórz w Obsidianie"), L.T("Pliki .md leżące w jednym z vaultów Obsidiana")),
        ["notepad"] = (L.T("Otwórz w Notatniku"), L.T("Podgląd dowolnego pliku jako tekstu")),
        ["zip"] = (L.T("Spakuj…"), L.T("zip i tar.gz wbudowane, 7z z zainstalowanym 7-Zip")),
        ["unzip"] = (L.T("Wypakuj do folderu"), L.T("zip, 7z, rar, tar.gz… do folderu o tej samej nazwie (z 7-Zip także iso, cab)")),
        ["compare"] = (L.T("Porównaj…"), L.T("Dwa zaznaczone foldery albo pliki, albo element zaznaczony tu z elementem zaznaczonym w drugim panelu")),
        ["diskUsage"] = (L.T("Analizuj zajętość…"), L.T("Drzewo folderów od największego, największe pliki i typy plików")),
        ["duplicates"] = (L.T("Znajdź duplikaty…"), L.T("Pliki o identycznej treści w zaznaczonych folderach, usuwanie kopii do Kosza")),
        ["tidy"] = (L.T("Porządki…"), L.T("Przegląd starego folderu albo dysku: co masz już gdzie indziej, co jest śmieciem, a o czym trzeba zdecydować")),
        ["sums"] = (L.T("Utwórz listę sum / Sprawdź sumy…"), L.T("Plik SHA256SUMS dla zaznaczonych, a na takiej liście sprawdzenie, czy pliki się nie zmieniły")),
        ["versions"] = (L.T("Wcześniejsze wersje…"), L.T("Ten plik albo folder z kopii restic i z synchronizacji, z przywracaniem")),
        ["hash"] = (L.T("Policz sumę kontrolną"), L.T("SHA-256, SHA-1 i MD5 z kopiowaniem")),
        ["virustotal"] = (L.T("Sprawdź w VirusTotal"), L.T("Wysyła tylko sumę kontrolną SHA-256, a plik zostaje na tym komputerze")),
        ["signature"] = (L.T("Sprawdź podpis cyfrowy"), L.T("Wystawca, ważność i łańcuch certyfikatów")),
        ["motw"] = (L.T("Pokaż Mark-of-the-Web"), L.T("Strefa i adres pobrania, z opcją odblokowania")),
        ["ads"] = (L.T("Pokaż strumienie ADS"), L.T("Alternatywne strumienie danych pliku")),
        ["properties"] = (L.T("Właściwości"), L.T("Natywne okno właściwości Windows")),
    };

    public static string Describe(MenuEntry e, MenuConfig cfg) => e.Kind switch
    {
        MenuEntryKind.Builtin => Builtins.TryGetValue(e.Id, out var b) ? b.Label : e.Id,
        MenuEntryKind.Extra => Extras.TryGetValue(e.Id, out var x) ? x.Label : e.Id,
        MenuEntryKind.Windows => $"Windows: {e.Id}",
        MenuEntryKind.Custom => L.T($"Własna: {cfg.CustomActions.FirstOrDefault(c => c.Id == e.Id)?.Name ?? e.Id}"),
        MenuEntryKind.Separator => L.T("──────── separator ────────"),
        MenuEntryKind.AnalystGroup => L.T("Akcje analityka ▸ (podmenu)"),
        MenuEntryKind.WindowsAll => L.T("Wszystkie opcje Windows ▸"),
        _ => e.Id,
    };
}
