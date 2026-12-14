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
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "Nowa akcja";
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
        B("cut"); B("copy"); B("paste"); B("rename"); B("delete"); B("deletePermanent"); B("copyPath");
        S();
        B("pin"); B("favorite"); B("addSync"); B("newFolder"); B("refresh"); B("setHome");
        S();
        // 2. Wybrane z Windows (pokazują się tylko, jeśli są w natywnym menu)
        W("Otwórz za pomocą"); W("Open with");
        W("7-Zip");
        W("Otwórz za pomocą Code"); W("Open with Code");
        W("Wyślij do"); W("Send to");
        W("Nowy"); W("New");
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
        ["open"] = ("Otwórz", "Enter"),
        ["cut"] = ("Wytnij", "Ctrl+X"),
        ["copy"] = ("Kopiuj", "Ctrl+C"),
        ["paste"] = ("Wklej", "Ctrl+V"),
        ["rename"] = ("Zmień nazwę", "F2"),
        ["delete"] = ("Usuń", "Del"),
        ["deletePermanent"] = ("Usuń trwale", "Shift+Del"),
        ["copyPath"] = ("Kopiuj ścieżkę", "Ctrl+Shift+C"),
        ["pin"] = ("Przypnij do paska / Odepnij", ""),
        ["favorite"] = ("Dodaj do ulubionych / Usuń z ulubionych", "Ctrl+D"),
        ["addSync"] = ("Dodaj do synchronizacji…", ""),
        ["newFolder"] = ("Nowy folder", "Ctrl+Shift+N"),
        ["refresh"] = ("Odśwież", "F5"),
        ["setHome"] = ("Ustaw ten folder jako domowy panelu", ""),
        ["showInExplorer"] = ("Pokaż w Eksploratorze Windows", ""),
    };

    public static readonly Dictionary<string, (string Label, string Description)> Extras = new()
    {
        ["terminal"] = ("Otwórz terminal tutaj", "Windows Terminal albo PowerShell w bieżącym folderze"),
        ["notepadpp"] = ("Otwórz w Notepad++", "Tylko jeśli Notepad++ jest zainstalowany"),
        ["obsidian"] = ("Otwórz w Obsidianie", "Pliki .md leżące w jednym z vaultów Obsidiana"),
        ["notepad"] = ("Otwórz w Notatniku", "Podgląd dowolnego pliku jako tekstu"),
        ["zip"] = ("Utwórz archiwum ZIP", "Wbudowane, bez 7-Zipa"),
        ["unzip"] = ("Rozpakuj tutaj", "Pliki .zip do folderu o tej samej nazwie"),
        ["compare"] = ("Porównaj…", "Dwa zaznaczone foldery albo pliki, albo element zaznaczony tu z elementem zaznaczonym w drugim panelu"),
        ["diskUsage"] = ("Analizuj zajętość…", "Drzewo folderów od największego, największe pliki i typy plików"),
        ["hash"] = ("Oblicz hash", "SHA-256, SHA-1 i MD5 z kopiowaniem"),
        ["virustotal"] = ("Sprawdź w VirusTotal", "Wyszukuje sam hash SHA-256, plik nie jest wysyłany"),
        ["signature"] = ("Sprawdź podpis cyfrowy", "Wystawca, ważność i łańcuch certyfikatów"),
        ["motw"] = ("Pokaż Mark-of-the-Web", "Strefa i adres pobrania, z opcją odblokowania"),
        ["ads"] = ("Pokaż strumienie ADS", "Alternatywne strumienie danych pliku"),
        ["properties"] = ("Właściwości", "Natywne okno właściwości Windows"),
    };

    public static string Describe(MenuEntry e, MenuConfig cfg) => e.Kind switch
    {
        MenuEntryKind.Builtin => Builtins.TryGetValue(e.Id, out var b) ? b.Label : e.Id,
        MenuEntryKind.Extra => Extras.TryGetValue(e.Id, out var x) ? x.Label : e.Id,
        MenuEntryKind.Windows => $"Windows: {e.Id}",
        MenuEntryKind.Custom => "Własna: " + (cfg.CustomActions.FirstOrDefault(c => c.Id == e.Id)?.Name ?? e.Id),
        MenuEntryKind.Separator => "──────── separator ────────",
        MenuEntryKind.AnalystGroup => "Akcje analityka ▸ (podmenu)",
        MenuEntryKind.WindowsAll => "Wszystkie opcje Windows ▸",
        _ => e.Id,
    };
}
