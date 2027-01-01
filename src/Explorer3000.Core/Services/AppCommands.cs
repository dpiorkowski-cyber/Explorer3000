namespace Explorer3000.Services;

/// <summary>Dział polecenia w palecie i w oknie skrótów.</summary>
public enum CommandGroup { Files, Selection, View, Go, Workspace, Program }

/// <summary>Co jest otwarte w panelu, w którym działa polecenie.</summary>
[Flags]
public enum CommandPlaces
{
    None = 0,
    Folder = 1,
    Remote = 2,
    Archive = 4,
    Trash = 8,
    ThisPc = 16,
    /// <summary>Miejsca z plikami: folder na dysku, serwer, środek archiwum.</summary>
    Files = Folder | Remote | Archive,
    /// <summary>Wszystko poza listą dysków.</summary>
    Items = Files | Trash,
    All = Items | ThisPc,
}

/// <summary>Stan aktywnego panelu w chwili pokazania palety albo menu.</summary>
/// <param name="Place">Co jest otwarte; <see cref="CommandPlaces.None"/> = nie ma aktywnego panelu.</param>
/// <param name="Selected">Ile elementów jest zaznaczonych.</param>
/// <param name="SelectedFiles">Ile z nich to pliki (nie foldery).</param>
public sealed record CommandContext(CommandPlaces Place, int Selected = 0, int SelectedFiles = 0)
{
    /// <summary>Jest drugi panel z folderem, do którego można kopiować.</summary>
    public bool OtherPane { get; init; }
    /// <summary>Jest drugi panel, cokolwiek pokazuje.</summary>
    public bool SecondPane { get; init; }
    public bool Thumbnails { get; init; }
    public bool CanPaste { get; init; }
    public bool CanPasteShortcut { get; init; }
    public bool CanUndo { get; init; }
    public bool CanRedo { get; init; }
    public bool CanBack { get; init; }
    public bool CanForward { get; init; }
    public bool OtherWorkspace { get; init; }
    public bool TemporaryWorkspace { get; init; }
}

/// <summary>Czego polecenie potrzebuje poza miejscem. Każdy warunek ma w <see cref="AppCommand.Blocked"/> zdanie dla użytkownika.</summary>
[Flags]
public enum Needs
{
    None = 0,
    /// <summary>Miejsce, w którym można coś zmienić (nie archiwum, kosz ani lista dysków).</summary>
    Writable = 1,
    Selection = 2,
    OneFile = 4,
    SomeFile = 8,
    OnlyFiles = 16,
    AtMostOne = 32,
    OtherPane = 64,
    Paste = 128,
    PasteShortcut = 256,
    Undo = 512,
    Redo = 1024,
    Back = 2048,
    Forward = 4096,
    OtherWorkspace = 8192,
    KeptWorkspace = 16384,
    NotArchive = 32768,
    NotThisPc = 65536,
    SecondPane = 131072,
}

/// <summary>Jedno polecenie programu: nazwa, kiedy działa i domyślne skróty. Wykonanie jest po stronie okien (po <see cref="Id"/>).</summary>
public sealed record AppCommand(string Id, CommandGroup Group, string Name)
{
    /// <summary>Domyślne skróty; pierwszy z nich jest w menu.</summary>
    public string[] Keys { get; init; } = Array.Empty<string>();

    /// <summary>Dodatkowe skróty zestawu „Total Commander”. Wygrywają ze zwykłymi (F5 kopiuje zamiast odświeżać).</summary>
    public string[] CommanderKeys { get; init; } = Array.Empty<string>();

    /// <summary>Te same skróty z dodatkowym modyfikatorem, które działały, zanim powstał spis (np. Shift+Enter). Działają, ale nie są pokazywane.</summary>
    public string[] Also { get; init; } = Array.Empty<string>();

    /// <summary>Dotyczy całego okna, więc skrót działa też wtedy, gdy klawiatura jest np. w pasku bocznym. Inaczej: na liście w panelu.</summary>
    public bool Window { get; init; }

    /// <summary>Skrót działa również w czasie pisania w polu tekstowym.</summary>
    public bool InText { get; init; }

    /// <summary>Tylko w widoku miniatur.</summary>
    public bool Thumbnails { get; init; }

    /// <summary>Gdzie działa. Poza tymi miejscami skrót jest wolny dla kontrolki pod spodem.</summary>
    public CommandPlaces Places { get; init; } = CommandPlaces.All;

    /// <summary>Kiedy ma co zrobić. Skrót na to nie patrzy: naciśnięty bez zaznaczenia nic nie robi albo mówi, czego brakuje.</summary>
    public Needs Needs { get; init; }

    /// <summary>Inne słowa, po których paleta ma znaleźć polecenie.</summary>
    public string Words { get; init; } = "";

    /// <summary>W palecie jest coś lepszego (np. obszary robocze po nazwie zamiast po numerze).</summary>
    public bool HiddenInPalette { get; init; }

    /// <summary>Czy skrót tego polecenia działa w tym panelu.</summary>
    public bool WorksIn(CommandContext context) =>
        (Window || (Places & context.Place) != 0) && (!Thumbnails || context.Thumbnails);

    /// <summary>Czy wybrane w palecie coś teraz zrobi.</summary>
    public bool Suits(CommandContext context) => !HiddenInPalette && Blocked(context) == null;

    /// <summary>
    /// Dlaczego polecenie teraz nic nie zrobi i co zmienić, żeby zadziałało; null = działa. Paleta pokazuje takie polecenia
    /// na szaro na końcu listy, z tym zdaniem.
    /// </summary>
    public string? Blocked(CommandContext c)
    {
        if (!Window && (Places & c.Place) == 0)
            return Places == CommandPlaces.Trash ? L.T("Działa w koszu.") : c.Place switch
            {
                CommandPlaces.None => L.T("Najpierw kliknij panel z plikami."),
                CommandPlaces.ThisPc => L.T("Najpierw otwórz dysk albo folder."),
                CommandPlaces.Trash => L.T("W koszu nie działa."),
                CommandPlaces.Archive => L.T("W archiwum nie działa: najpierw je wypakuj."),
                _ => L.T("Na serwerze nie działa, tylko w folderze na dysku."),
            };
        if (Thumbnails && !c.Thumbnails) return L.T("Działa w widoku miniatur.");
        bool Lacks(Needs need, bool met) => (Needs & need) != 0 && !met;
        if (Lacks(Needs.Writable, c.Place is CommandPlaces.Folder or CommandPlaces.Remote))
            return c.Place switch
            {
                CommandPlaces.Archive => L.T("W archiwum nie działa: najpierw je wypakuj."),
                CommandPlaces.Trash => L.T("W koszu nie działa."),
                _ => L.T("Najpierw otwórz dysk albo folder."),
            };
        if (Lacks(Needs.NotArchive, c.Place != CommandPlaces.Archive)) return L.T("W archiwum nie działa: najpierw je wypakuj.");
        if (Lacks(Needs.NotThisPc, c.Place is not (CommandPlaces.ThisPc or CommandPlaces.None)))
            return c.Place == CommandPlaces.None ? L.T("Najpierw kliknij panel z plikami.") : L.T("Najpierw otwórz dysk albo folder.");
        if (Lacks(Needs.Selection, c.Selected > 0)) return L.T("Najpierw zaznacz plik albo folder.");
        if (Lacks(Needs.OneFile, c is { Selected: 1, SelectedFiles: 1 })) return L.T("Zaznacz jeden plik.");
        if (Lacks(Needs.SomeFile, c.SelectedFiles > 0)) return L.T("Zaznacz co najmniej jeden plik.");
        if (Lacks(Needs.OnlyFiles, c.SelectedFiles > 0 && c.SelectedFiles == c.Selected)) return L.T("Zaznacz same pliki, bez folderów.");
        if (Lacks(Needs.AtMostOne, c.Selected <= 1)) return L.T("Zaznacz tylko jeden plik albo folder.");
        if (Lacks(Needs.OtherPane, c.OtherPane)) return L.T("Otwórz folder w drugim panelu.");
        if (Lacks(Needs.SecondPane, c.SecondPane)) return L.T("Najpierw wybierz układ z dwoma panelami.");
        if (Lacks(Needs.Paste, c.CanPaste)) return L.T("Schowek jest pusty: najpierw coś skopiuj albo wytnij.");
        if (Lacks(Needs.PasteShortcut, c.CanPasteShortcut)) return L.T("Najpierw skopiuj plik albo folder.");
        if (Lacks(Needs.Undo, c.CanUndo)) return L.T("Nie ma czego cofnąć.");
        if (Lacks(Needs.Redo, c.CanRedo)) return L.T("Działa po „Cofnij ostatnią operację”.");
        if (Lacks(Needs.Back, c.CanBack)) return L.T("W tym panelu nie było wcześniej innego folderu.");
        if (Lacks(Needs.Forward, c.CanForward)) return L.T("Działa po „Wstecz”.");
        if (Lacks(Needs.OtherWorkspace, c.OtherWorkspace)) return L.T("Jest tylko jeden obszar roboczy: najpierw dodaj drugi.");
        if (Lacks(Needs.KeptWorkspace, !c.TemporaryWorkspace)) return L.T("Ten obszar jest tymczasowy: najpierw prawy klik na jego nazwie → Zachowaj jako obszar.");
        return null;
    }
}

/// <summary>Identyfikatory poleceń. Są w <c>config.json</c> (własne skróty), więc nie zmieniać istniejących.</summary>
public static class Cmd
{
    public const string Open = "file.open", Edit = "file.edit", Cut = "file.cut", Copy = "file.copy", Paste = "file.paste";
    public const string CopyPath = "file.copyPath", CreateShortcut = "file.createShortcut", PasteShortcut = "file.pasteShortcut";
    public const string Rename = "file.rename", CopyToOther = "file.copyToOther", MoveToOther = "file.moveToOther";
    public const string Delete = "file.delete", DeletePermanently = "file.deletePermanently", Restore = "file.restore", EmptyTrash = "file.emptyTrash";
    public const string Properties = "file.properties", AddFavorite = "file.addFavorite", Pack = "file.pack", Unpack = "file.unpack";
    public const string Hash = "file.hash", Compute = "file.compute", NewFolder = "file.newFolder", NewTextFile = "file.newTextFile";
    public const string RepairPermissions = "file.repairPermissions";
    public const string VerifySums = "file.verifySums", CreateSums = "file.createSums", Versions = "file.versions";

    public const string SelectAll = "select.all", SelectNone = "select.none", SelectPattern = "select.pattern", UnselectPattern = "select.unselectPattern";
    public const string SelectInvert = "select.invert", SelectSameType = "select.sameType";

    public const string Refresh = "view.refresh", Hidden = "view.hidden", Extensions = "view.extensions", FolderSizes = "view.folderSizes";
    public const string Thumbnails = "view.thumbnails", ColumnView = "view.columnView", Labels = "file.labels", ZoomIn = "view.zoomIn", ZoomOut = "view.zoomOut", Preview = "view.preview", QuickLook = "view.quicklook";
    public const string Sidebar = "view.sidebar", Favorites = "view.favorites", Analyst = "view.analyst";
    public const string LayoutNext = "view.layoutNext", LayoutPrevious = "view.layoutPrevious", AlwaysOnTop = "view.alwaysOnTop";

    public const string Back = "go.back", Forward = "go.forward", Up = "go.up", Home = "go.home", Path = "go.path", Search = "go.search";
    public const string NextPane = "go.nextPane", Terminal = "go.terminal", SystemManager = "go.systemManager";
    public const string Pin = "go.pin", SetHome = "go.setHome";

    public const string WorkspaceNext = "workspace.next", WorkspacePrevious = "workspace.previous", WorkspaceNew = "workspace.new";
    public const string WorkspaceRename = "workspace.rename", WorkspaceDuplicate = "workspace.duplicate";
    /// <summary>Przedrostek: <c>workspace.1</c> … <c>workspace.9</c>.</summary>
    public const string WorkspaceNumber = "workspace.";

    public const string Palette = "app.palette", Undo = "app.undo", Redo = "app.redo", ComparePanes = "app.comparePanes";
    public const string DiskUsage = "app.diskUsage", Duplicates = "app.duplicates", Tidy = "app.tidy", Settings = "app.settings", Shortcuts = "app.shortcuts";
    public const string SharedSettings = "app.sharedSettings", SyncPlan = "app.syncPlan", SyncHistory = "app.syncHistory", HostVault = "app.hostVault", Operations = "app.operations", CustomActions = "app.customActions", Updates = "app.updates", WhatsNew = "app.whatsNew";
    public const string Help = "app.help", ReportBug = "app.reportBug", FirstRun = "app.firstRun", ConfigFolder = "app.configFolder";
}

/// <summary>
/// Spis poleceń programu: jedno miejsce z nazwami i domyślnymi skrótami. Czytają go menu, dymki, klawisze (<see cref="KeyMap"/>),
/// paleta poleceń i okno skrótów. Nowe polecenie: identyfikator w <see cref="Cmd"/>, wpis tutaj i wykonanie w oknie.
/// </summary>
public static class AppCommands
{
    public static IReadOnlyList<AppCommand> All { get; } = Build().ToList();

    static readonly Dictionary<string, AppCommand> ById = All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    public static AppCommand? Find(string id) => ById.GetValueOrDefault(id);

    public static string GroupName(CommandGroup group) => group switch
    {
        CommandGroup.Files => L.T("Pliki"),
        CommandGroup.Selection => L.T("Zaznaczanie"),
        CommandGroup.View => L.T("Widok"),
        CommandGroup.Go => L.T("Przechodzenie"),
        CommandGroup.Workspace => L.T("Obszary robocze"),
        _ => L.T("Program"),
    };

    static string[] K(params string[] keys) => keys;

    static IEnumerable<AppCommand> Build()
    {
        const CommandPlaces files = CommandPlaces.Files, folder = CommandPlaces.Folder, items = CommandPlaces.Items, trash = CommandPlaces.Trash;

        const CommandGroup g = CommandGroup.Files;
        yield return new(Cmd.Open, g, L.T("Otwórz")) { Keys = K("Enter"), Also = K("Shift+Enter", "Ctrl+Enter", "Ctrl+Shift+Enter"), Needs = Needs.Selection };
        yield return new(Cmd.Edit, g, L.T("Edytuj plik")) { CommanderKeys = K("F4"), Needs = Needs.OneFile, Words = L.T("edytor zmień treść") };
        yield return new(Cmd.Cut, g, L.T("Wytnij")) { Keys = K("Ctrl+X"), Also = K("Ctrl+Shift+X"), Places = files, Needs = Needs.Selection | Needs.Writable };
        yield return new(Cmd.Copy, g, L.T("Kopiuj")) { Keys = K("Ctrl+C"), Places = items, Needs = Needs.Selection };
        yield return new(Cmd.Paste, g, L.T("Wklej")) { Keys = K("Ctrl+V"), Also = K("Ctrl+Shift+V"), Places = files, Needs = Needs.Paste | Needs.Writable, Words = L.T("schowek obrazek zrzut ekranu") };
        yield return new(Cmd.CopyPath, g, L.T("Kopiuj ścieżkę")) { Keys = K("Ctrl+Shift+C"), Words = L.T("adres schowek") };
        yield return new(Cmd.CreateShortcut, g, L.T("Utwórz skrót")) { Keys = K("Ctrl+M"), Places = files, Needs = Needs.Selection | Needs.Writable, Words = L.T("dowiązanie link") };
        yield return new(Cmd.PasteShortcut, g, L.T("Wklej skrót")) { Keys = K("Ctrl+Shift+M"), Places = files, Needs = Needs.PasteShortcut | Needs.Writable, Words = L.T("dowiązanie link") };
        yield return new(Cmd.Rename, g, L.T("Zmień nazwę")) { Keys = K("F2"), CommanderKeys = K("Shift+F6"), Also = K("Shift+F2", "Ctrl+F2", "Ctrl+Shift+F2"), Places = files, Needs = Needs.Selection | Needs.Writable };
        yield return new(Cmd.CopyToOther, g, L.T("Kopiuj do drugiego panelu")) { CommanderKeys = K("F5"), Needs = Needs.Selection | Needs.OtherPane | Needs.NotThisPc };
        yield return new(Cmd.MoveToOther, g, L.T("Przenieś do drugiego panelu")) { CommanderKeys = K("F6"), Needs = Needs.Selection | Needs.OtherPane | Needs.Writable };
        yield return new(Cmd.Delete, g, L.T("Przenieś do kosza")) { Keys = K("Delete"), CommanderKeys = K("F8"), Also = K("Ctrl+Delete"), Places = files | trash, Needs = Needs.Selection | Needs.Writable, Words = L.T("usuń skasuj") };
        yield return new(Cmd.DeletePermanently, g, L.T("Usuń trwale")) { Keys = K("Shift+Delete"), Also = K("Ctrl+Shift+Delete"), CommanderKeys = K("Shift+F8"), Places = files | trash, Needs = Needs.Selection | Needs.NotArchive, Words = L.T("skasuj na zawsze") };
        yield return new(Cmd.Restore, g, L.T("Przywróć z kosza")) { Places = trash, Needs = Needs.Selection };
        yield return new(Cmd.EmptyTrash, g, L.T("Opróżnij kosz")) { Window = true };
        yield return new(Cmd.NewFolder, g, L.T("Nowy folder")) { Keys = K("Ctrl+Shift+N"), CommanderKeys = K("F7"), Places = files, Needs = Needs.Writable, Words = L.T("utwórz katalog") };
        yield return new(Cmd.NewTextFile, g, L.T("Nowy dokument tekstowy")) { CommanderKeys = K("Shift+F4"), Places = folder, Words = L.T("utwórz plik") };
        yield return new(Cmd.Pack, g, L.T("Spakuj…")) { CommanderKeys = K("Alt+F5"), Places = folder | CommandPlaces.Remote, Needs = Needs.Selection, Words = L.T("archiwum zip 7z") };
        yield return new(Cmd.Unpack, g, L.T("Wypakuj do folderu")) { CommanderKeys = K("Alt+F9"), Places = folder, Needs = Needs.OnlyFiles, Words = L.T("rozpakuj archiwum zip 7z") };
        yield return new(Cmd.AddFavorite, g, L.T("Dodaj do ulubionych")) { Keys = K("Ctrl+D"), Places = folder, Needs = Needs.SomeFile };
        yield return new(Cmd.Hash, g, L.T("Policz sumę kontrolną")) { Places = folder, Needs = Needs.OneFile, Words = L.T("hash suma kontrolna sha256 md5") };
        yield return new(Cmd.VerifySums, g, L.T("Sprawdź sumy…")) { Places = folder, Needs = Needs.OneFile, Words = L.T("suma kontrolna sha256 md5 lista") };
        yield return new(Cmd.CreateSums, g, L.T("Utwórz listę sum")) { Places = folder, Needs = Needs.Selection, Words = L.T("suma kontrolna sha256 md5 lista") };
        yield return new(Cmd.Compute, g, L.T("Policz sumy kontrolne i podpis dla zaznaczonych")) { Keys = K("F9"), Also = K("Shift+F9", "Ctrl+F9", "Ctrl+Shift+F9"), Needs = Needs.SomeFile, Words = L.T("hash suma kontrolna sha256") };
        yield return new(Cmd.Versions, g, L.T("Wcześniejsze wersje…")) { Places = folder, Needs = Needs.AtMostOne, Words = L.T("historia migawki snapper restic kopia przywróć odzyskaj") };
        yield return new(Cmd.RepairPermissions, g, L.T("Napraw uprawnienia…")) { Places = folder };
        yield return new(Cmd.Labels, g, L.T("Etykiety i komentarz…")) { Places = folder, Needs = Needs.Selection, Words = L.T("tag opis notatka dolphin") };
        yield return new(Cmd.Properties, g, L.T("Właściwości")) { Keys = K("Alt+Enter"), Needs = Needs.NotThisPc, Words = L.T("rozmiar data uprawnienia") };

        const CommandGroup s = CommandGroup.Selection;
        yield return new(Cmd.SelectAll, s, L.T("Zaznacz wszystko")) { Keys = K("Ctrl+A") };
        yield return new(Cmd.SelectNone, s, L.T("Usuń zaznaczenie")) { Needs = Needs.Selection, Words = L.T("odznacz") };
        yield return new(Cmd.SelectPattern, s, L.T("Zaznacz po wzorcu…")) { Keys = K("Ctrl+S"), CommanderKeys = K("NumPlus"), Places = items, Words = L.T("maska gwiazdka rozszerzenie") };
        yield return new(Cmd.UnselectPattern, s, L.T("Odznacz po wzorcu…")) { CommanderKeys = K("NumMinus"), Places = items, Needs = Needs.Selection, Words = L.T("maska gwiazdka rozszerzenie") };
        yield return new(Cmd.SelectInvert, s, L.T("Odwróć zaznaczenie")) { Keys = K("Ctrl+Shift+I"), CommanderKeys = K("NumMultiply"), Places = items };
        yield return new(Cmd.SelectSameType, s, L.T("Zaznacz pliki tego samego typu")) { CommanderKeys = K("Alt+NumPlus"), Places = items, Needs = Needs.Selection, Words = L.T("rozszerzenie") };

        const CommandGroup v = CommandGroup.View;
        yield return new(Cmd.Refresh, v, L.T("Odśwież")) { Keys = K("F5"), CommanderKeys = K("Ctrl+R"), Also = K("Shift+F5", "Ctrl+F5", "Ctrl+Shift+F5") };
        yield return new(Cmd.Thumbnails, v, L.T("Przełącz listę i miniatury")) { Places = items, Words = L.T("widok siatka ikony zdjęcia") };
        yield return new(Cmd.ColumnView, v, L.T("Widok kolumnowy (foldery obok siebie)")) { Places = files, Words = L.T("kolumny finder mac widok") };
        yield return new(Cmd.ZoomIn, v, L.T("Większe miniatury")) { Keys = K("Ctrl+Plus", "Ctrl+NumPlus"), Also = K("Ctrl+Shift+Plus"), Thumbnails = true };
        yield return new(Cmd.ZoomOut, v, L.T("Mniejsze miniatury")) { Keys = K("Ctrl+Minus", "Ctrl+NumMinus"), Also = K("Ctrl+Shift+Minus"), Thumbnails = true };
        yield return new(Cmd.Hidden, v, L.T("Pokaż / schowaj pliki ukryte")) { Keys = K("Ctrl+H"), Window = true };
        yield return new(Cmd.Extensions, v, L.T("Pokaż / schowaj rozszerzenia nazw")) { Window = true };
        yield return new(Cmd.FolderSizes, v, L.T("Rozmiary folderów")) { Window = true, Words = L.T("licz ile zajmuje") };
        yield return new(Cmd.QuickLook, v, L.T("Szybki podgląd")) { Keys = K("Space"), Places = files | trash, Needs = Needs.Selection, Words = L.T("duży podgląd spacja quick look") };
        yield return new(Cmd.Preview, v, L.T("Okienko podglądu")) { Keys = K("Alt+P"), CommanderKeys = K("F3"), Window = true, InText = true };
        yield return new(Cmd.Sidebar, v, L.T("Pokaż / ukryj pasek boczny")) { Keys = K("Ctrl+B"), Window = true };
        yield return new(Cmd.Favorites, v, L.T("Pokaż / ukryj ulubione i synchronizację")) { Keys = K("Ctrl+Shift+B"), Window = true };
        yield return new(Cmd.Analyst, v, L.T("Widok analityka")) { Keys = K("Ctrl+Shift+A"), Window = true, Words = L.T("kolumny hash podpis entropia") };
        yield return new(Cmd.LayoutNext, v, L.T("Następny układ paneli")) { Keys = K("Ctrl+Shift+Right"), Window = true };
        yield return new(Cmd.LayoutPrevious, v, L.T("Poprzedni układ paneli")) { Keys = K("Ctrl+Shift+Left"), Window = true };
        yield return new(Cmd.AlwaysOnTop, v, L.T("Okno zawsze na wierzchu")) { Window = true };

        const CommandGroup go = CommandGroup.Go;
        yield return new(Cmd.Back, go, L.T("Wstecz")) { Keys = K("Alt+Left"), Needs = Needs.Back };
        yield return new(Cmd.Forward, go, L.T("Naprzód")) { Keys = K("Alt+Right"), Needs = Needs.Forward };
        yield return new(Cmd.Up, go, L.T("Folder wyżej")) { Keys = K("Backspace", "Alt+Up"), Also = K("Shift+Backspace", "Ctrl+Backspace", "Ctrl+Shift+Backspace", "Alt+Backspace"), Words = L.T("w górę, folder nadrzędny") };
        yield return new(Cmd.Home, go, L.T("Folder startowy panelu"));
        yield return new(Cmd.Path, go, L.T("Wpisz ścieżkę")) { Keys = K("Ctrl+L"), Window = true, InText = true, Words = L.T("adres przejdź") };
        yield return new(Cmd.Search, go, L.T("Szukaj")) { Keys = K("Ctrl+F"), CommanderKeys = K("Alt+F7"), Window = true, InText = true, Needs = Needs.NotThisPc, Words = L.T("znajdź filtr") };
        yield return new(Cmd.NextPane, go, L.T("Następny panel")) { Keys = K("F6"), CommanderKeys = K("Tab"), Needs = Needs.SecondPane, Words = L.T("przełącz drugi") };
        yield return new(Cmd.Terminal, go, L.T("Otwórz terminal tutaj")) { Places = folder, Words = L.T("konsola") };
        yield return new(Cmd.SystemManager, go, L.T("Pokaż w systemowym menedżerze plików")) { Places = folder | trash };
        yield return new(Cmd.Pin, go, L.T("Przypnij ten folder do paska bocznego")) { Places = folder | CommandPlaces.Remote };
        yield return new(Cmd.SetHome, go, L.T("Ustaw jako folder startowy panelu")) { Places = files };

        const CommandGroup w = CommandGroup.Workspace;
        yield return new(Cmd.WorkspaceNext, w, L.T("Następny obszar roboczy")) { Keys = K("Ctrl+Tab"), Window = true, InText = true, Needs = Needs.OtherWorkspace };
        yield return new(Cmd.WorkspacePrevious, w, L.T("Poprzedni obszar roboczy")) { Keys = K("Ctrl+Shift+Tab"), Window = true, InText = true, Needs = Needs.OtherWorkspace };
        yield return new(Cmd.WorkspaceNew, w, L.T("Nowy obszar roboczy")) { Window = true, Words = L.T("zakładka karta") };
        yield return new(Cmd.WorkspaceRename, w, L.T("Zmień nazwę obszaru roboczego")) { Window = true, Needs = Needs.KeptWorkspace, Words = L.T("zakładka karta") };
        yield return new(Cmd.WorkspaceDuplicate, w, L.T("Duplikuj obszar roboczy")) { Window = true, Needs = Needs.KeptWorkspace, Words = L.T("zakładka karta kopia") };
        for (int i = 1; i <= 9; i++)
            yield return new(Cmd.WorkspaceNumber + i, w, L.T($"Obszar roboczy {i}")) { Keys = K("Ctrl+" + i), Also = K("Ctrl+Shift+" + i), Window = true, HiddenInPalette = true };

        const CommandGroup p = CommandGroup.Program;
        yield return new(Cmd.Palette, p, L.T("Paleta poleceń")) { Keys = K("Ctrl+K", "Ctrl+Shift+P"), Window = true, InText = true, HiddenInPalette = true };
        yield return new(Cmd.Undo, p, L.T("Cofnij ostatnią operację")) { Keys = K("Ctrl+Z"), Window = true, Needs = Needs.Undo };
        yield return new(Cmd.Redo, p, L.T("Ponów cofniętą operację")) { Keys = K("Ctrl+Y", "Ctrl+Shift+Z"), Window = true, Needs = Needs.Redo };
        yield return new(Cmd.Operations, p, L.T("Pokaż operacje na plikach")) { Keys = K("Ctrl+J"), Window = true, Words = L.T("kopiowanie przenoszenie kolejka postęp wstrzymaj") };
        yield return new(Cmd.ComparePanes, p, L.T("Porównaj foldery dwóch paneli")) { Window = true, Needs = Needs.OtherPane, Words = L.T("różnice") };
        yield return new(Cmd.DiskUsage, p, L.T("Analiza zajętości dysku")) { Window = true, Words = L.T("co zajmuje miejsce rozmiar porządki") };
        yield return new(Cmd.Tidy, p, L.T("Porządki w tym folderze…")) { Places = folder, Words = L.T("stary dysk śmieci sprzątanie kwarantanna kopie") };
        yield return new(Cmd.Duplicates, p, L.T("Znajdź duplikaty w tym folderze")) { Places = folder, Words = L.T("powtórzone takie same pliki") };
        yield return new(Cmd.Settings, p, L.T("Ustawienia programu")) { Window = true, Words = L.T("opcje preferencje wygląd motyw język") };
        yield return new(Cmd.Shortcuts, p, L.T("Skróty klawiszowe…")) { Window = true, Words = L.T("klawisze klawiatura total commander") };
        yield return new(Cmd.SharedSettings, p, L.T("Wspólne ustawienia…")) { Window = true, Words = L.T("synchronizacja komputerów chmura laptop") };
        yield return new(Cmd.SyncPlan, p, L.T("Panel synchronizacji…")) { Window = true, Words = L.T("kopia zapasowa backup zadania harmonogram") };
        yield return new(Cmd.SyncHistory, p, L.T("Historia synchronizacji…")) { Window = true, Words = L.T("kopia zapasowa backup raport wynik") };
        yield return new(Cmd.HostVault, p, L.T("Baza hostów")) { Window = true, Words = L.T("serwery ssh sftp hasła sejf") };
        yield return new(Cmd.CustomActions, p, L.T("Własne akcje menu…")) { Window = true, Words = L.T("menu skrypt program") };
        yield return new(Cmd.FirstRun, p, L.T("Kreator pierwszego uruchomienia")) { Window = true };
        yield return new(Cmd.Updates, p, L.T("Sprawdź aktualizacje")) { Window = true, Words = L.T("nowa wersja") };
        yield return new(Cmd.WhatsNew, p, L.T("Co nowego")) { Window = true, Words = L.T("nowa wersja zmiany") };
        yield return new(Cmd.ConfigFolder, p, L.T("Otwórz folder konfiguracji")) { Window = true, Words = "config.json" };
        yield return new(Cmd.ReportBug, p, L.T("Zgłoś błąd…")) { Window = true, Words = L.T("dziennik problem") };
        yield return new(Cmd.Help, p, L.T("Pomoc")) { Keys = K("F1"), Window = true, Words = L.T("instrukcja") };
    }
}
