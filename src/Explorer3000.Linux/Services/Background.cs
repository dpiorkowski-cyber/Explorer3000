using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Start z sesją pulpitu: plik ~/.config/autostart/explorer3000.desktop z flagą --w-tle (XDG Autostart).</summary>
public static class Autostart
{
    public const string Flag = AppFlags.Background;

    static string Dir
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var config = string.IsNullOrEmpty(xdg) ? Path.Combine(KnownPaths.Profile, ".config") : xdg;
            return Path.Combine(config, "autostart");
        }
    }

    public static string FilePath => Path.Combine(Dir, "explorer3000.desktop");

    public static bool IsEnabled
    {
        get
        {
            try
            {
                if (!File.Exists(FilePath)) return false;
                var text = File.ReadAllText(FilePath);
                return !text.Contains("Hidden=true", StringComparison.OrdinalIgnoreCase) &&
                       !text.Contains("X-GNOME-Autostart-enabled=false", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Set(bool enabled)
    {
        if (!enabled)
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
            return;
        }
        Directory.CreateDirectory(Dir);
        var icon = File.Exists("/usr/share/icons/hicolor/512x512/apps/explorer3000.png")
            ? "explorer3000"
            : Path.Combine(AppContext.BaseDirectory, "explorer3000.png");
        var comment = L.T("Explorer3000 w tle (ikona w zasobniku, Super+E)");
        // i18n: bez tłumaczenia - plik .desktop (klucze techniczne), tłumaczony jest tylko Comment
        File.WriteAllText(FilePath, $"""
            [Desktop Entry]
            Type=Application
            Name=Explorer3000
            Comment={comment}
            Exec={Hotkey.ExecQuoted} {Flag}
            Icon={icon}
            Terminal=false
            NoDisplay=true
            X-GNOME-Autostart-enabled=true

            """);
    }
}

/// <summary>
/// Super+E otwiera Explorer3000: własny skrót w ustawieniach pulpitu (gsettings). Cinnamon i GNOME domyślnie mają
/// Super+E przypisane do akcji „Folder domowy” - zabieramy je stamtąd i oddajemy przy wyłączeniu.
/// </summary>
public static class Hotkey
{
    const string Name = "Explorer3000";
    const string Binding = "<Super>e";

    sealed record DesktopKeys(
        string ListSchema,          // schemat z listą własnych skrótów
        string ListKey,             // klucz listy
        string CustomSchema,        // relokowalny schemat pojedynczego skrótu
        string PathPrefix,          // ścieżka dconf skrótów
        bool ListHoldsPaths,        // GNOME: lista pełnych ścieżek; Cinnamon: lista nazw customN
        bool BindingIsArray,        // Cinnamon: binding to 'as', GNOME: 's'
        string HomeSchema);         // schemat z akcją „Folder domowy”

    static readonly DesktopKeys Cinnamon = new(
        "org.cinnamon.desktop.keybindings", "custom-list",
        "org.cinnamon.desktop.keybindings.custom-keybinding",
        "/org/cinnamon/desktop/keybindings/custom-keybindings/",
        ListHoldsPaths: false, BindingIsArray: true,
        "org.cinnamon.desktop.keybindings.media-keys");

    static readonly DesktopKeys Gnome = new(
        "org.gnome.settings-daemon.plugins.media-keys", "custom-keybindings",
        "org.gnome.settings-daemon.plugins.media-keys.custom-keybinding",
        "/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/",
        ListHoldsPaths: true, BindingIsArray: false,
        "org.gnome.settings-daemon.plugins.media-keys");

    static DesktopKeys? Current
    {
        get
        {
            var desktop = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").ToUpperInvariant();
            if (desktop.Contains("CINNAMON")) return Cinnamon;
            if (desktop.Contains("GNOME") || desktop.Contains("UNITY")) return Gnome;
            return null;
        }
    }

    /// <summary>Pulpit, na którym umiemy ustawić skrót (Cinnamon, GNOME).</summary>
    public static bool IsSupported => Current != null && Desktop.Which("gsettings") != null;

    /// <summary>Polecenie programu w formacie Exec (ścieżka w cudzysłowie, gdy ma spacje).</summary>
    public static string ExecQuoted
    {
        get
        {
            var exe = Environment.ProcessPath ?? "explorer3000";
            return exe.Contains(' ') ? $"\"{exe}\"" : exe;
        }
    }

    public static bool IsEnabled => IsSupported && FindOurs(Current!) != null;

    public static void Enable(AppConfig cfg)
    {
        var k = Current ?? throw new InvalidOperationException(L.T("Ten pulpit nie jest obsługiwany (tylko Cinnamon i GNOME)."));
        var list = GetList(k.ListSchema, k.ListKey);
        var id = FindOurs(k, list);
        if (id == null)
        {
            int n = 0;
            while (list.Contains(k.ListHoldsPaths ? $"{k.PathPrefix}custom{n}/" : $"custom{n}")) n++;
            id = $"custom{n}";
        }

        // Super+E zabieramy z akcji „Folder domowy” (inaczej dwa skróty walczą o ten sam klawisz).
        var home = GetList(k.HomeSchema, "home");
        if (home.Any(IsSuperE))
        {
            cfg.PreviousHomeKeybinding ??= Format(home);
            Set(k.HomeSchema, "home", Format(home.Where(b => !IsSuperE(b))));
        }

        // Najpierw treść skrótu, potem lista - Cinnamon wczytuje skrót, gdy zmieni się lista.
        var schema = $"{k.CustomSchema}:{k.PathPrefix}{id}/";
        Set(schema, "name", Quote(Name));
        Set(schema, "command", Quote(ExecQuoted));
        Set(schema, "binding", k.BindingIsArray ? Format(new[] { Binding }) : Quote(Binding));
        var entry = k.ListHoldsPaths ? $"{k.PathPrefix}{id}/" : id;
        if (!list.Contains(entry))
            Set(k.ListSchema, k.ListKey, Format(list.Append(entry)));
    }

    public static void Disable(AppConfig cfg)
    {
        var k = Current;
        if (k == null || Desktop.Which("gsettings") == null) return;
        var list = GetList(k.ListSchema, k.ListKey);
        while (FindOurs(k, list) is { } id)
        {
            var entry = k.ListHoldsPaths ? $"{k.PathPrefix}{id}/" : id;
            list.Remove(entry);
            Set(k.ListSchema, k.ListKey, Format(list));
            Run("reset-recursively", $"{k.CustomSchema}:{k.PathPrefix}{id}/");
        }

        if (cfg.PreviousHomeKeybinding is { } previous)
        {
            // Oddaj Super+E akcji „Folder domowy”, zachowując skróty dodane w międzyczasie przez użytkownika.
            var home = GetList(k.HomeSchema, "home");
            foreach (var b in Parse(previous))
                if (!home.Contains(b)) home.Insert(Math.Min(home.Count, Parse(previous).IndexOf(b)), b);
            Set(k.HomeSchema, "home", Format(home));
            cfg.PreviousHomeKeybinding = null;
        }
    }

    static string? FindOurs(DesktopKeys k) => FindOurs(k, GetList(k.ListSchema, k.ListKey));

    /// <summary>Nasz skrót rozpoznajemy po nazwie i poleceniu (ścieżka programu mogła się zmienić).</summary>
    static string? FindOurs(DesktopKeys k, List<string> list)
    {
        foreach (var entry in list)
        {
            var id = k.ListHoldsPaths ? entry.TrimEnd('/').Split('/').Last() : entry;
            if (!id.StartsWith("custom", StringComparison.Ordinal)) continue;
            var schema = $"{k.CustomSchema}:{k.PathPrefix}{id}/";
            var name = Unquote(Get(schema, "name") ?? "");
            var command = Unquote(Get(schema, "command") ?? "");
            if (name == Name && command.Contains("explorer3000", StringComparison.OrdinalIgnoreCase)) return id;
        }
        return null;
    }

    static bool IsSuperE(string binding) =>
        binding.Replace(" ", "").Equals(Binding, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ gsettings

    static string? Get(string schema, string key) => Desktop.Capture("gsettings", "get", schema, key);

    static void Set(string schema, string key, string value)
    {
        if (!Run("set", schema, key, value))
            throw new InvalidOperationException(L.T($"gsettings set {schema} {key} nie powiodło się."));
    }

    static bool Run(params string[] args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("gsettings") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(5000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    static List<string> GetList(string schema, string key) => Parse(Get(schema, key) ?? "");

    /// <summary>Tablica napisów w formacie GVariant: "@as []", "['a', 'b']".</summary>
    public static List<string> Parse(string text)
    {
        var result = new List<string>();
        var s = text.Trim();
        if (s.StartsWith("@as", StringComparison.Ordinal)) s = s[3..].Trim();
        int i = 0;
        while (i < s.Length)
        {
            char q = s[i];
            if (q != '\'' && q != '"')
            {
                i++;
                continue;
            }
            var sb = new System.Text.StringBuilder();
            i++;
            while (i < s.Length && s[i] != q)
            {
                if (s[i] == '\\' && i + 1 < s.Length) i++;
                sb.Append(s[i++]);
            }
            i++;
            result.Add(sb.ToString());
        }
        return result;
    }

    public static string Format(IEnumerable<string> items)
    {
        var parts = items.Select(Quote).ToList();
        return parts.Count == 0 ? "@as []" : "[" + string.Join(", ", parts) + "]";
    }

    static string Quote(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    static string Unquote(string s)
    {
        var items = Parse(s);
        return items.Count > 0 ? items[0] : s;
    }
}
