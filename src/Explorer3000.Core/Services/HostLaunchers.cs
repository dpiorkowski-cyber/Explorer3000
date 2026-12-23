using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Skąd sposób hosta bierze program.</summary>
public enum LaunchSource
{
    /// <summary>Wbudowane uruchamianie (mstsc, TightVNC, Remmina, xfreerdp, WWW…), bez zgody.</summary>
    Builtin,

    /// <summary>Własny rodzaj połączenia z ustawień tego komputera (zgoda zapisana w rodzaju).</summary>
    Launcher,

    /// <summary>Program zapisany w sposobie (dawny „Własny program” albo inny program RDP/VNC) - zgoda zapisana w sposobie.</summary>
    MethodProgram,

    /// <summary>Dawne „inny program VNC” z ustawień (przed przeniesieniem do własnego rodzaju), bez zgody jak wcześniej.</summary>
    SettingsProgram,

    /// <summary>Sposób wskazuje własny rodzaj, którego na tym komputerze nie ma.</summary>
    MissingLauncher,
}

/// <summary>
/// Co uruchomi sposób: źródło, rodzaj (dla <see cref="LaunchSource.Launcher"/>), program (jak zapisany - aplikacja szuka go w PATH),
/// szablon argumentów i port.
/// </summary>
public sealed record LaunchResolution(LaunchSource Source, HostLauncher? Launcher, string Program, string Template, int Port)
{
    /// <summary>Program spoza wbudowanych: przed pierwszym uruchomieniem (i po zmianie) okno zgody.</summary>
    public bool NeedsApproval => Source is LaunchSource.Launcher or LaunchSource.MethodProgram;
}

/// <summary>Dostęp do plików i zmiennych środowiska przy wykrywaniu programów (podmieniany w testach).</summary>
public interface IProgramProbe
{
    string? Env(string name);
    bool Exists(string path);
}

/// <summary>Prawdziwy system plików i środowisko.</summary>
public sealed class SystemProgramProbe : IProgramProbe
{
    public static readonly SystemProgramProbe Instance = new();
    public string? Env(string name) => Environment.GetEnvironmentVariable(name);
    public bool Exists(string path) => File.Exists(path);
}

/// <summary>Gotowy szablon rodzaju dla wykrytego programu (podpowiedź przy dodawaniu).</summary>
public sealed record LauncherTemplate(string Name, HostMethodKind BaseKind, string Arguments, string Program)
{
    public HostLauncher Create() => new() { Name = Name, BaseKind = BaseKind, Program = Program, Arguments = Arguments };
}

/// <summary>
/// Własne rodzaje połączeń: wyszukanie rodzaju dla sposobu, rozwiązanie sposobu na program i argumenty,
/// zgoda, przeniesienie dawnego „innego programu VNC” i wykrywanie gotowych szablonów. Bez UI.
/// </summary>
public static class HostLaunchers
{
    /// <summary>Ustawienia tego komputera (aplikacja podaje App.Config.HostViewers); null = brak rodzajów (np. testy).</summary>
    public static Func<HostViewerSettings?>? Source { get; set; }

    public static HostViewerSettings? Current => Source?.Invoke();

    /// <summary>Rodzaj zgody dla własnych rodzajów w <see cref="LaunchApproval"/> (stała, bo zgoda należy do rodzaju, nie sposobu).</summary>
    public const HostMethodKind ApprovalKind = HostMethodKind.Custom;

    // ---------------------------------------------------------- wyszukiwanie

    /// <summary>
    /// Rodzaj wskazany przez sposób: po Id, a gdy go nie ma (baza z innego komputera) - jedyny rodzaj o tej samej nazwie.
    /// Program zawsze pochodzi z ustawień tego komputera. Null = brak (albo sposób nie wskazuje rodzaju).
    /// </summary>
    public static HostLauncher? Find(HostViewerSettings? s, HostMethod m)
    {
        if (s == null || !m.UsesLauncher) return null;
        if (s.FindLauncher(m.LauncherId) is { } byId) return byId;
        var name = m.LauncherName?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        var byName = s.Launchers.Where(l => string.Equals(l.Name, name, StringComparison.CurrentCultureIgnoreCase)).ToList();
        return byName.Count == 1 ? byName[0] : null;
    }

    /// <summary>Sposób wskazuje rodzaj, którego tu nie ma.</summary>
    public static bool IsMissing(HostViewerSettings? s, HostMethod m) => m.UsesLauncher && Find(s, m) == null;

    /// <summary>Ustawia w sposobie odwołanie do rodzaju (Id i nazwa na wypadek innego komputera); null = bez rodzaju.</summary>
    public static void Assign(HostMethod m, HostLauncher? l)
    {
        m.LauncherId = l?.Id;
        m.LauncherName = l?.Name;
        if (l != null && m.Kind == HostMethodKind.Custom)
        {
            // Sposób „własny rodzaj” nie ma własnego programu - wszystko bierze z rodzaju.
            m.Program = null;
            m.Arguments = null;
        }
    }

    /// <summary>Ile sposobów w bazie hostów prowadzi do tego rodzaju (ostrzeżenie przy usuwaniu).</summary>
    public static int UsageCount(HostViewerSettings s, HostsDatabase db, HostLauncher l) =>
        db.Hosts.SelectMany(h => h.Methods).Count(m => m.UsesLauncher && ReferenceEquals(Find(s, m), l));

    /// <summary>Rodzaje do listy „Program” w sposobie RDP / VNC: najpierw pasujące rodzajem bazowym, potem pozostałe.</summary>
    public static List<HostLauncher> ForKind(HostViewerSettings? s, HostMethodKind kind) =>
        s == null ? new() : s.Launchers.Where(l => l.BaseKind == kind).Concat(s.Launchers.Where(l => l.BaseKind != kind)).ToList();

    // ---------------------------------------------------------- rozwiązanie sposobu

    /// <summary>
    /// Co uruchomi sposób: własny rodzaj (z ustawień), program zapisany w sposobie, dawny „inny program VNC” albo wbudowane.
    /// Port: sposobu, domyślny rodzaju (tylko sposób „Własny rodzaj”), połączenia plikowego albo rodzaju sposobu.
    /// </summary>
    public static LaunchResolution Resolve(HostViewerSettings? s, HostEntry host, HostMethod m)
    {
        int KindPort() => m.Port ?? m.Connection?.Port ?? HostMethod.DefaultPort(m.Kind, m.Connection?.Protocol ?? RemoteProtocol.Sftp);

        if (m.UsesLauncher)
        {
            var l = Find(s, m);
            if (l == null) return new LaunchResolution(LaunchSource.MissingLauncher, null, "", "", KindPort());
            int port = m.Kind == HostMethodKind.Custom ? m.Port ?? l.DefaultPort : KindPort();
            return new LaunchResolution(LaunchSource.Launcher, l, l.Program.Trim(), Template(l, m.Kind), port);
        }
        switch (m.Kind)
        {
            case HostMethodKind.Custom:
            case HostMethodKind.Rdp or HostMethodKind.Vnc when !string.IsNullOrWhiteSpace(m.Program):
                var (program, template) = HostCommand.MethodCommand(m);
                return new LaunchResolution(LaunchSource.MethodProgram, null, program, template, KindPort());
            case HostMethodKind.Vnc when s != null:
                if (s.VncMode == HostViewerSettings.Launcher && s.FindLauncher(s.VncLauncherId) is { } vl)
                    return new LaunchResolution(LaunchSource.Launcher, vl, vl.Program.Trim(), Template(vl, HostMethodKind.Vnc), KindPort());
                if (s.VncMode == HostViewerSettings.Custom && !string.IsNullOrWhiteSpace(s.VncProgram))
                    return new LaunchResolution(LaunchSource.SettingsProgram, null, s.VncProgram.Trim(),
                        string.IsNullOrWhiteSpace(s.VncArguments) ? HostViewerSettings.DefaultVncArguments : s.VncArguments, KindPort());
                break;
        }
        return new LaunchResolution(LaunchSource.Builtin, null, "", "", KindPort());
    }

    /// <summary>Szablon rodzaju; puste argumenty = domyślne dla rodzaju bazowego (albo rodzaju sposobu RDP/VNC).</summary>
    public static string Template(HostLauncher l, HostMethodKind methodKind = HostMethodKind.Custom)
    {
        if (!string.IsNullOrWhiteSpace(l.Arguments)) return l.Arguments.Trim();
        var kind = methodKind is HostMethodKind.Rdp or HostMethodKind.Vnc ? methodKind : l.BaseKind;
        return HostCommand.DefaultTemplate(kind);
    }

    /// <summary>
    /// Sprawdzone dane hosta dla rozwiązanego sposobu (port z <paramref name="r"/>).
    /// <see cref="HostCommandException"/> przy złych danych.
    /// </summary>
    public static HostTarget Target(HostEntry host, HostMethod m, LaunchResolution r) => HostCommand.Target(host, m, port: r.Port);

    /// <summary>
    /// Polecenie dla programu spoza wbudowanych: <paramref name="resolvedProgram"/> to pełna ścieżka znaleziona przez aplikację
    /// (PATH bez bieżącego folderu). Walidacja wartości jak w <see cref="HostCommand.Custom"/>.
    /// </summary>
    public static LaunchCommand Command(LaunchResolution r, HostTarget t, string resolvedProgram) =>
        HostCommand.Custom(resolvedProgram, r.Template, t);

    // ---------------------------------------------------------- zgoda

    /// <summary>Czy polecenie ma ważną zgodę (rodzaj: zgoda w rodzaju; program w sposobie: zgoda w sposobie).</summary>
    public static bool IsApproved(byte[] key, LaunchResolution r, HostMethod m) => r.Source switch
    {
        LaunchSource.Launcher => LaunchApproval.Matches(key, r.Launcher!.ApprovedCommandHash, ApprovalKind, r.Program, r.Template),
        LaunchSource.MethodProgram => LaunchApproval.Matches(key, m.ApprovedCommandHash, m.Kind, r.Program, r.Template),
        _ => !r.NeedsApproval,
    };

    /// <summary>Skrót zgody do zapisania (w rodzaju albo w sposobie - zależnie od źródła).</summary>
    public static string ApprovalHash(byte[] key, LaunchResolution r, HostMethod m) => r.Source == LaunchSource.Launcher
        ? LaunchApproval.Hash(key, ApprovalKind, r.Program, r.Template)
        : LaunchApproval.Hash(key, m.Kind, r.Program, r.Template);

    /// <summary>Zgoda dla samego rodzaju (np. przeniesionego z ustawień, który działał bez pytania).</summary>
    public static string LauncherHash(byte[] key, HostLauncher l, HostMethodKind methodKind = HostMethodKind.Custom) =>
        LaunchApproval.Hash(key, ApprovalKind, l.Program.Trim(), Template(l, methodKind));

    // ---------------------------------------------------------- sprawdzenie rodzaju (okno „Programy połączeń”)

    /// <summary>Co nie pozwala zapisać rodzaju; null = w porządku. Istnienie programu sprawdza aplikacja.</summary>
    public static string? Problem(HostLauncher l, IEnumerable<HostLauncher> others)
    {
        if (string.IsNullOrWhiteSpace(l.Name)) return L.T("Podaj nazwę rodzaju.");
        if (l.Name.Any(char.IsControl)) return L.T("Nazwa rodzaju zawiera znaki sterujące.");
        if (others.Any(o => o.Id != l.Id && string.Equals(o.Name.Trim(), l.Name.Trim(), StringComparison.CurrentCultureIgnoreCase)))
            return L.T($"Rodzaj „{l.Name.Trim()}” już jest. Nazwy muszą się różnić (po nazwie baza z innego komputera znajduje rodzaj).");
        if (HostCommand.CheckProgram(l.Program) is { } p) return p;
        try { HostCommand.SplitTemplate(l.Arguments); }
        catch (HostCommandException ex) { return ex.Message; }
        if (l.Port is int port && HostCommand.CheckPort(port) is { } pe) return pe;
        return null;
    }

    // ---------------------------------------------------------- przeniesienie dawnego ustawienia

    /// <summary>
    /// Dawne „inny program VNC” (VncMode = custom) staje się własnym rodzajem i domyślnym programem VNC.
    /// Działało bez pytania, więc rodzaj dostaje od razu zgodę kluczem <paramref name="approvalKey"/> (bez klucza zapyta raz).
    /// Pola VncProgram / VncArguments zostają (starsza wersja programu dalej je rozumie). True = ustawienia zmienione.
    /// </summary>
    public static bool MigrateLegacyVnc(HostViewerSettings s, byte[]? approvalKey)
    {
        if (s.VncMode != HostViewerSettings.Custom || string.IsNullOrWhiteSpace(s.VncProgram)) return false;
        var program = s.VncProgram.Trim();
        var args = string.IsNullOrWhiteSpace(s.VncArguments) ? HostViewerSettings.DefaultVncArguments : s.VncArguments.Trim();
        var existing = s.Launchers.FirstOrDefault(l => string.Equals(l.Program, program, StringComparison.OrdinalIgnoreCase) && l.Arguments == args);
        if (existing == null)
        {
            bool windows = program.Contains('\\') || program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            var known = KnownTemplates(windows)
                .FirstOrDefault(t => string.Equals(HostLauncher.ProgramName(t.Program), HostLauncher.ProgramName(program), StringComparison.OrdinalIgnoreCase)
                                     && t.BaseKind == HostMethodKind.Vnc
                                     && (t.Folder.Length == 0 || program.Contains(t.Folder, StringComparison.OrdinalIgnoreCase)));
            var name = known?.Name ?? HostLauncher.ProgramName(program);
            if (name.Length == 0) name = L.T("Program VNC");
            var baseName = name;
            for (int i = 2; s.Launchers.Any(l => string.Equals(l.Name, name, StringComparison.CurrentCultureIgnoreCase)); i++) name = $"{baseName} ({i})";
            existing = new HostLauncher { Name = name, BaseKind = HostMethodKind.Vnc, Program = program, Arguments = args };
            s.Launchers.Add(existing);
        }
        if (approvalKey != null) existing.ApprovedCommandHash = LauncherHash(approvalKey, existing, HostMethodKind.Vnc);
        s.VncMode = HostViewerSettings.Launcher;
        s.VncLauncherId = existing.Id;
        return true;
    }

    // ---------------------------------------------------------- gotowe szablony

    /// <summary>Znany program: nazwa, rodzaj, argumenty i gdzie go szukać (Windows: folder w Program Files; Linux: nazwa w PATH).</summary>
    sealed record Known(string Name, HostMethodKind BaseKind, string Arguments, string Program, string Folder);

    static IEnumerable<Known> KnownTemplates(bool windows) => windows
        ? new Known[]
        {
            new("TightVNC", HostMethodKind.Vnc, HostViewerSettings.DefaultVncArguments, "tvnviewer.exe", "TightVNC"),
            new("RealVNC", HostMethodKind.Vnc, HostViewerSettings.DefaultVncArguments, "vncviewer.exe", @"RealVNC\VNC Viewer"),
            new("UltraVNC", HostMethodKind.Vnc, HostViewerSettings.DefaultVncArguments, "vncviewer.exe", @"uvnc bvba\UltraVNC"),
            new("TigerVNC", HostMethodKind.Vnc, HostViewerSettings.DefaultVncArguments, "vncviewer.exe", "TigerVNC"),
            new("PuTTY", HostMethodKind.Ssh, "-ssh {user}@{host} -P {port}", "putty.exe", "PuTTY"), // i18n: bez tłumaczenia (argumenty programu)
            new("WinSCP", HostMethodKind.Ssh, "sftp://{user}@{host}:{port}/", "WinSCP.exe", "WinSCP"),
        }
        : new Known[]
        {
            new("Remmina (VNC)", HostMethodKind.Vnc, "-c vnc://{host}:{port}", "remmina", ""),
            new("Remmina (RDP)", HostMethodKind.Rdp, "-c rdp://{host}:{port}", "remmina", ""),
            new("vncviewer (TigerVNC)", HostMethodKind.Vnc, HostViewerSettings.DefaultVncArguments, "vncviewer", ""),
            new("gvncviewer (port 5900)", HostMethodKind.Vnc, "{host}", "gvncviewer", ""), // i18n: bez tłumaczenia (nazwa szablonu = nazwa rodzaju, po niej inny komputer znajduje rodzaj)
        };

    /// <summary>
    /// Gotowe szablony dla programów znalezionych na tym komputerze. Windows: Program Files, Program Files (x86),
    /// %LOCALAPPDATA%\Programs (instalacja dla użytkownika); TightVNC także z <paramref name="tightVncPath"/>.
    /// Linux: PATH (bez bieżącego folderu). Program w szablonie to pełna ścieżka.
    /// </summary>
    public static List<LauncherTemplate> Detect(IProgramProbe probe, bool windows, string? tightVncPath = null)
    {
        var result = new List<LauncherTemplate>();
        if (windows)
        {
            var roots = new[] { "ProgramFiles", "ProgramW6432", "ProgramFiles(x86)" }.Select(probe.Env)
                .Concat(new[] { probe.Env("LOCALAPPDATA") is { Length: > 0 } local ? local.TrimEnd('\\') + @"\Programs" : null })
                .Where(d => !string.IsNullOrEmpty(d)).Select(d => d!.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var k in KnownTemplates(windows: true))
            {
                string? found = null;
                if (k.Name == "TightVNC" && !string.IsNullOrEmpty(tightVncPath) && probe.Exists(tightVncPath)) found = tightVncPath;
                found ??= roots.Select(r => $@"{r}\{k.Folder}\{k.Program}").FirstOrDefault(probe.Exists);
                if (found != null) result.Add(new LauncherTemplate(k.Name, k.BaseKind, k.Arguments, found));
            }
        }
        else
        {
            var path = probe.Env("PATH");
            foreach (var k in KnownTemplates(windows: false))
            {
                if (HostTools.Resolve(k.Program, path, windows: false, probe.Exists) is { } found)
                    result.Add(new LauncherTemplate(k.Name, k.BaseKind, k.Arguments, found));
            }
        }
        return result;
    }

    // ---------------------------------------------------------- opis

    /// <summary>Komunikat dla sposobu, którego rodzaju nie ma na tym komputerze (aplikacja dokleja propozycję otwarcia ustawień).</summary>
    public static string MissingMessage(HostMethod m)
    {
        var name = string.IsNullOrWhiteSpace(m.LauncherName) ? null : m.LauncherName!.Trim();
        return name != null
            ? L.T($"Sposób „{m.DisplayName}” używa własnego rodzaju połączenia „{name}”, którego nie ma na tym komputerze (np. baza hostów pochodzi z innego komputera albo rodzaj został usunięty).\n\nDodaj w „Programy połączeń” rodzaj o nazwie „{name}” albo wybierz inny w oknie hosta (Edytuj…).")
            : L.T($"Sposób „{m.DisplayName}” używa własnego rodzaju połączenia, którego nie ma na tym komputerze (np. baza hostów pochodzi z innego komputera albo rodzaj został usunięty).\n\nDodaj rodzaj w „Programy połączeń” i wybierz go w oknie hosta (Edytuj…).");
    }

    /// <summary>Opis programu sposobu do listy w oknie hosta i podpowiedzi; null = sposób bez rodzaju.</summary>
    public static string? Describe(HostViewerSettings? s, HostMethod m)
    {
        if (!m.UsesLauncher) return null;
        var l = Find(s, m);
        if (l == null) return L.T($"brak programu „{(string.IsNullOrWhiteSpace(m.LauncherName) ? "?" : m.LauncherName!.Trim())}” na tym komputerze");
        return m.Kind == HostMethodKind.Custom ? HostLauncher.ProgramName(l.Program) : L.T($"przez {l.Name}");
    }
}
