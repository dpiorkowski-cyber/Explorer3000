using System.Text;
using Explorer3000.Models;

namespace Explorer3000.Services.Portal;

/// <summary>Właściwości okna X11 potrzebne do rozpoznania okna wyboru pliku.</summary>
/// <param name="Types">Nazwy atomów z <c>_NET_WM_WINDOW_TYPE</c>, np. <c>_NET_WM_WINDOW_TYPE_DIALOG</c>.</param>
/// <param name="Role"><c>WM_WINDOW_ROLE</c> (GTK3: <c>GtkFileChooserDialog</c>).</param>
public sealed record X11WindowInfo(
    ulong Xid,
    IReadOnlyList<string> Types,
    string? Role,
    string? ResName,
    string? ResClass,
    string? Title,
    bool HasTransientFor,
    int Pid);

public enum DialogKind
{
    None,
    /// <summary>Okno GTK3 rozpoznane po roli: wiemy, że Ctrl+L otwiera pole ścieżki - pasek przełącza folder sam.</summary>
    GtkFileChooser,
    /// <summary>Rozpoznane tylko z typu i tytułu (Qt, KDE, GTK4…): pasek kopiuje ścieżkę do schowka, bez klawiszy.</summary>
    ByTitle,
}

public sealed record DetectedDialog(DialogKind Kind, bool Save)
{
    public static readonly DetectedDialog NotADialog = new(DialogKind.None, false);
}

/// <summary>
/// Ostrożne rozpoznawanie okien „Otwórz / Zapisz” innych programów (pasek folderów, X11). Pewne jest tylko
/// GTK3 (<c>WM_WINDOW_ROLE=GtkFileChooserDialog</c>). Reszta: okno dialogowe (typ DIALOG albo podrzędne)
/// z tytułem z listy - całym albo z listą na początku („Zapisz jako - Dokument”), nigdy po dowolnym słowie.
/// </summary>
public static class FileDialogDetector
{
    public const string GtkRole = "GtkFileChooserDialog";
    const string DialogType = "_NET_WM_WINDOW_TYPE_DIALOG";
    const string NormalType = "_NET_WM_WINDOW_TYPE_NORMAL";

    static readonly string[] OpenTitles =
    {
        "otwórz", "otwórz plik", "otwórz pliki", "otwórz folder", "otwórz obraz", "otwórz dokument", "otwieranie pliku", // i18n: bez tłumaczenia
        "otwieranie", "wybierz plik", "wybierz pliki", "wybierz folder", "wybierz katalog", "wybór pliku", "wybór plików", // i18n: bez tłumaczenia
        "prześlij plik", "prześlij pliki", "wysyłanie pliku", "przesyłanie pliku", "dołącz plik", "dołącz pliki", // i18n: bez tłumaczenia
        "wstaw plik", "wstaw obraz", "importuj", "import", "wczytaj", "załaduj plik", // i18n: bez tłumaczenia
        "open", "open file", "open files", "open folder", "open image", "open document", "select file", "select files",
        "select folder", "select a file", "choose file", "choose files", "choose a file", "file upload", "upload file",
        "upload files", "attach file", "attach files", "insert file", "insert image", "load file", "load", // i18n: bez tłumaczenia
    };

    static readonly string[] SaveTitles =
    {
        "zapisz", "zapisz jako", "zapisz plik", "zapisz plik jako", "zapisz obraz", "zapisz obraz jako", "zapisywanie pliku", // i18n: bez tłumaczenia
        "zapisywanie", "eksportuj", "eksportuj jako", "eksport", "pobierz plik", "zapisz kopię", // i18n: bez tłumaczenia
        "save", "save as", "save file", "save file as", "save image", "save image as", "save copy", "save a copy",
        "export", "export as", "export file", "download file",
    };

    public static DetectedDialog Detect(X11WindowInfo w, int ownPid)
    {
        if (w.Pid == ownPid && ownPid > 0) return DetectedDialog.NotADialog;
        if (string.Equals(w.ResName, "explorer3000", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(w.ResClass, "explorer3000", StringComparison.OrdinalIgnoreCase))
            return DetectedDialog.NotADialog;

        var title = Normalize(w.Title ?? "");
        bool save = Matches(title, SaveTitles);

        if (w.Role == GtkRole) return new DetectedDialog(DialogKind.GtkFileChooser, save);

        bool dialog = w.Types.Contains(DialogType) || (w.HasTransientFor && (w.Types.Count == 0 || w.Types.Contains(NormalType)));
        if (!dialog || title.Length == 0) return DetectedDialog.NotADialog;
        if (save || Matches(title, OpenTitles)) return new DetectedDialog(DialogKind.ByTitle, save);
        return DetectedDialog.NotADialog;
    }

    /// <summary>Małe litery, bez wielokropka na końcu i podwójnych spacji.</summary>
    static string Normalize(string title)
    {
        var t = title.Trim().ToLowerInvariant().Replace(' ', ' ');
        while (t.Contains("  ")) t = t.Replace("  ", " ");
        t = t.TrimEnd('…', '.', ':', ' ');
        return t;
    }

    /// <summary>Cały tytuł z listy albo pozycja z listy, a po niej separator („ - ”, „ – ”, „ — ”, „: ”, „ | ”).</summary>
    static bool Matches(string title, string[] list)
    {
        foreach (var item in list)
        {
            if (title == item) return true;
            if (title.Length > item.Length && title.StartsWith(item, StringComparison.Ordinal))
            {
                var rest = title[item.Length..];
                if (rest.StartsWith(" - ") || rest.StartsWith(" – ") || rest.StartsWith(" — ") || rest.StartsWith(": ") || rest.StartsWith(" | ") || rest.StartsWith("…")) // i18n: bez tłumaczenia
                    return true;
            }
        }
        return false;
    }
}

/// <summary>Znak → keysym X11 (Latin-1 wprost, reszta Unicode jako 0x01000000 + kod; Enter i Tab osobno).</summary>
public static class X11Keys
{
    public const uint Return = 0xff0d;
    public const uint Tab = 0xff09;
    public const uint ControlL = 0xffe3;
    public const uint ShiftL = 0xffe1;

    /// <summary>
    /// Czy ścieżkę wolno wpisać w cudze okno: nowa linia w nazwie folderu byłaby Enterem w połowie ścieżki (okno
    /// zapisu przyjęłoby inne miejsce), tabulator przeniósłby resztę do innego pola.
    /// </summary>
    public static bool CanType(string path) => !path.Any(char.IsControl);

    public static IEnumerable<uint> Keysyms(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            int v = rune.Value;
            if (v == '\n') yield return Return;
            else if (v == '\t') yield return Tab;
            else if (v < 0x20 || v == 0x7f) continue; // sterujących nie wysyłamy
            else if (v < 0x100) yield return (uint)v;
            else yield return 0x01000000u | (uint)v;
        }
    }
}

/// <summary>Foldery „otwarte w Explorer3000” do okna wyboru i paska: panele bieżącego obszaru najpierw, potem pozostałe.</summary>
public static class OpenFolders
{
    public static List<string> FromConfig(AppConfig cfg, Func<string, bool> exists, int max = 24)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var order = cfg.Workspaces.Select((w, i) => (w, i))
            .OrderBy(t => t.i == cfg.ActiveWorkspace ? 0 : 1).ThenBy(t => t.i).Select(t => t.w);
        foreach (var ws in order)
            foreach (var pane in ws.Panes)
            {
                var p = pane.CurrentPath;
                if (string.IsNullOrWhiteSpace(p) || KnownPaths.IsVirtualPlace(p)) continue;
                var key = p.Length > 1 ? p.TrimEnd('/') : p;
                if (!seen.Add(key) || !exists(key)) continue;
                result.Add(key);
                if (result.Count >= max) return result;
            }
        return result;
    }

    /// <summary>Przypięte foldery, które istnieją (z nazwą wyświetlaną).</summary>
    public static List<(string Path, string Name)> Pinned(AppConfig cfg, Func<string, bool> exists) =>
        cfg.Pinned.Where(p => !string.IsNullOrWhiteSpace(p.Path) && exists(p.Path))
            .Select(p => (p.Path, string.IsNullOrWhiteSpace(p.Name) ? PathUtil.DisplayName(p.Path) : p.Name!)).ToList();
}
