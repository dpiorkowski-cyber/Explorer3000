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
            Exec={ExecQuoting.DesktopExec(Environment.ProcessPath ?? "explorer3000")} {Flag}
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

    /// <summary>Pulpit, na którym umiemy ustawić skrót (Cinnamon, GNOME, KDE Plasma).</summary>
    public static bool IsSupported => Kde.Active ? Kde.Available : Current != null && Desktop.Which("gsettings") != null;

    /// <summary>Polecenie programu w skrócie klawiszowym (składnia powłoki).</summary>
    public static string Command => ExecQuoting.Shell(Environment.ProcessPath ?? "explorer3000");

    public static bool IsEnabled
    {
        get
        {
            if (!IsSupported) return false;
            try { return Kde.Active ? Kde.IsEnabled : FindOurs(Current!) != null; }
            catch (InvalidOperationException) { return false; } // tylko do pokazania stanu; Enable i Disable czytają od nowa
        }
    }

    public static void Enable(AppConfig cfg)
    {
        if (Kde.Active)
        {
            Kde.Enable(cfg);
            return;
        }
        var k = Current ?? throw new InvalidOperationException(L.T("Ten pulpit nie jest obsługiwany (tylko Cinnamon, GNOME i KDE Plasma)."));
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
        Set(schema, "command", Quote(Command));
        Set(schema, "binding", k.BindingIsArray ? Format(new[] { Binding }) : Quote(Binding));
        var entry = k.ListHoldsPaths ? $"{k.PathPrefix}{id}/" : id;
        if (!list.Contains(entry))
            Set(k.ListSchema, k.ListKey, Format(list.Append(entry)));
    }

    public static void Disable(AppConfig cfg)
    {
        if (Kde.Active)
        {
            Kde.Disable(cfg);
            return;
        }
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

    /// <summary>
    /// KDE Plasma: skróty uruchamiania programów w <c>~/.config/kglobalshortcutsrc</c>, grupa
    /// <c>[services][plik.desktop]</c>, klucz <c>_launch</c>. Meta+E ma domyślnie Dolphin - zabieramy (wartość
    /// <c>none</c>) i oddajemy przy wyłączeniu. Plik kglobalaccel czyta tylko przy starcie sesji, więc każdą zmianę
    /// dostaje też przez D-Bus i działa ona od razu. Wartością w <c>[services]</c> jest sam skrót: dopisane
    /// po przecinku „domyślny, nazwa” (format pozostałych grup) Plasma 6 czyta jako dalsze klawisze sekwencji
    /// i Super+E nie robi nic.
    /// </summary>
    public static class Kde
    {
        const string File = "kglobalshortcutsrc";
        const string Ours = "explorer3000.desktop";
        const string Dolphin = "org.kde.dolphin.desktop";
        const string Key = "Meta+E";
        const string Marker = "kde:"; // PreviousHomeKeybinding: poprzednia wartość skrótu Dolphina (pusta = domyślna)
        const int MetaE = 0x10000000 | 0x45;

        public static bool Active => (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("KDE", StringComparison.OrdinalIgnoreCase);
        public static bool Available => Desktop.Which("kwriteconfig6") != null && Desktop.Which("kreadconfig6") != null;

        public static bool IsEnabled => Read(Ours)?.Split(',')[0].Trim().Equals(Key, StringComparison.OrdinalIgnoreCase) == true;

        public static void Enable(AppConfig cfg)
        {
            var dolphin = Read(Dolphin);
            if (!(cfg.PreviousHomeKeybinding ?? "").StartsWith(Marker, StringComparison.Ordinal))
                cfg.PreviousHomeKeybinding = Marker + (dolphin ?? "");
            Write(Dolphin, "none");
            Write(Ours, Key);
            Activate(TimeSpan.FromSeconds(3));
        }

        /// <summary>
        /// Skrót włączony w pliku, a nieczynny w działającej Plasmie: wpis z wersji do 1.5.0-experimental.11
        /// („Meta+E,none,Explorer3000”) albo włączony w tej sesji przez wersję, która czekała na ponowne zalogowanie.
        /// Poprawia go przy starcie programu; innych skrótów nie rusza.
        /// </summary>
        public static void Repair()
        {
            if (!Active || !Available || !IsEnabled) return;
            if (Read(Ours)!.Trim() != Key) Write(Ours, Key);
            else if (IsLive) return;
            Activate(TimeSpan.FromSeconds(10));
        }

        /// <summary>Czy działająca Plasma ma teraz Meta+E przypisane do nas (plik mówi tylko, co wczyta przy logowaniu).</summary>
        public static bool IsLive =>
            Accel("shortcut", "as", "4", Ours, "_launch", "Explorer3000", "Explorer3000")?.Trim() == $"ai 1 {MetaE}";

        /// <summary>Włączony w pliku, ale Plasma go nie przyjęła: zadziała dopiero po ponownym zalogowaniu.</summary>
        public static bool NeedsLogin => Active && IsEnabled && !IsLive;

        /// <summary>
        /// Skrót od razu w działającym kglobalaccel. Nieznanego mu programu setForeignShortcut nie rusza, dlatego najpierw
        /// pusta akcja: przy niej wczytuje on plik .desktop (tak samo robi „Dodaj program” w Ustawieniach systemowych).
        /// Klawisza zajętego przez inny program niż Dolphin nie odbiera.
        /// </summary>
        static void Activate(TimeSpan limit)
        {
            DefaultFileManager.EnsureDesktopEntry(); // bez pliku .desktop kglobalaccel nie utworzy skrótu
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                Accel("doRegister", "as", "4", Ours, "", "Explorer3000", "");
                Accel("unregister", "ss", Ours, "");
                Accel("setForeignShortcut", "asai", "4", Dolphin, "_launch", "Dolphin", "Dolphin", "0");
                Accel("setForeignShortcut", "asai", "4", Ours, "_launch", "Explorer3000", "Explorer3000", "1", MetaE.ToString());
                // Plik .desktop sprzed chwili: Plasma szuka nowych najwyżej co 1,5 s.
                if (IsLive || waiting.Elapsed > limit) return;
                Thread.Sleep(500);
            }
        }

        static string? Accel(string method, string signature, params string[] args) =>
            Desktop.Capture("busctl", ["--user", "call", "org.kde.kglobalaccel", "/kglobalaccel", "org.kde.KGlobalAccel", method, signature, .. args]);

        public static void Disable(AppConfig cfg)
        {
            if (!Available) return;
            // Najpierw z działającego kglobalaccel: inaczej zapisałby nasz skrót z powrotem przy wylogowaniu.
            Accel("unregister", "ss", Ours, "_launch");
            Delete(Ours);
            if (cfg.PreviousHomeKeybinding is { } prev && prev.StartsWith(Marker, StringComparison.Ordinal))
            {
                var value = prev[Marker.Length..];
                if (value.Length == 0) Delete(Dolphin);
                else Write(Dolphin, value);
                cfg.PreviousHomeKeybinding = null;
                if (value.Length == 0 || value.Split(',')[0].Trim().Equals(Key, StringComparison.OrdinalIgnoreCase))
                    Accel("setForeignShortcut", "asai", "4", Dolphin, "_launch", "Dolphin", "Dolphin", "1", MetaE.ToString());
            }
        }

        /// <summary>Null: brak wpisu (kreadconfig6 daje wtedy kod 0 i pusty wynik). Nieudany odczyt to wyjątek.</summary>
        static string? Read(string service)
        {
            var v = Desktop.Require("kreadconfig6", "--file", File, "--group", "services", "--group", service, "--key", "_launch");
            return string.IsNullOrEmpty(v) ? null : v;
        }

        static void Write(string service, string value) => Change(service, value);

        static void Delete(string service) => Change(service, "--delete");

        static void Change(string service, string value)
        {
            // Liczy się kod wyjścia, nie tekst.
            if (ProcessCapture.Run("kwriteconfig6", ["--file", File, "--group", "services", "--group", service, "--key", "_launch", value],
                    TimeSpan.FromSeconds(15)) is not { ExitCode: 0 })
                throw new InvalidOperationException(L.T("Nie udało się zapisać skrótu KDE (kwriteconfig6)."));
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
            var name = Unquote(Get(schema, "name"));
            var command = Unquote(Get(schema, "command"));
            if (name == Name && command.Contains("explorer3000", StringComparison.OrdinalIgnoreCase)) return id;
        }
        return null;
    }

    static bool IsSuperE(string binding) =>
        binding.Replace(" ", "").Equals(Binding, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ gsettings

    /// <summary>Wyjątek przy nieudanym odczycie: listę skrótów zapisujemy potem w całości, razem ze skrótami użytkownika.</summary>
    static string Get(string schema, string key) => Desktop.Require("gsettings", "get", schema, key);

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

    static List<string> GetList(string schema, string key) => Parse(Get(schema, key));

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
