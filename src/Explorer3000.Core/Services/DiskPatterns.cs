using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Rozpoznane rodzaje zajętości: miejsca, które zwykle da się odtworzyć, wyczyścić albo trzeba przejrzeć.</summary>
public enum DiskPattern { NodeModules, PackageCache, BrowserCache, AppCache, Temp, Trash, Backup, Build, Vm, Apps, Downloads }

/// <summary>
/// Rozpoznane miejsce: folder (z całą zawartością), same pliki leżące wprost w folderze (<see cref="FilesOnly"/>)
/// albo pojedynczy plik. <see cref="Detail"/> to zawsze nasz opis, nigdy nazwa z dysku (anonimizacja raportu).
/// </summary>
public sealed record DiskPlace(DiskPattern Pattern, string Detail, DiskNode Folder, DiskFile? File = null, bool FilesOnly = false)
{
    public long Size => File?.Size ?? (FilesOnly ? Folder.FilesSize : Folder.Size);
    public long Allocated => File?.Allocated ?? (FilesOnly ? Folder.FilesAllocated : Folder.Allocated);
    public int Files => File != null ? 1 : FilesOnly ? Folder.FileList.Count : Folder.Files;
    public DateTime Latest => File?.Modified ?? (FilesOnly ? Folder.FilesLatestWrite : Folder.LatestWrite);

    /// <summary>
    /// Folder, którego środek nic nie mówi (tysiące paczek, cache, warstwy kontenerów): raport go nie rozwija w drzewie
    /// i nie wymienia jego plików wśród największych. Kosz, kopie i obrazy maszyn - przeciwnie, tam liczy się każdy plik.
    /// </summary>
    public bool Closed => File == null && Pattern switch
    {
        DiskPattern.NodeModules or DiskPattern.PackageCache or DiskPattern.BrowserCache or DiskPattern.AppCache or DiskPattern.Build or DiskPattern.Apps => true,
        DiskPattern.Vm => Detail is "Podman" or "Docker" or "containerd",
        _ => false,
    };

    /// <summary>Krótki dopisek przy folderze w drzewie.</summary>
    public string Tag => Pattern switch
    {
        DiskPattern.NodeModules => L.T($"pakiety: {Detail}"),
        DiskPattern.PackageCache => L.T($"cache: {Detail}"),
        DiskPattern.Build => L.T($"do odtworzenia: {Detail}"),
        DiskPattern.Vm => L.T($"maszyny i kontenery: {Detail}"),
        DiskPattern.Apps => L.T($"aplikacje: {Detail}"),
        _ => Detail,
    };
}

/// <summary>
/// Rozpoznaje w drzewie zajętości <c>node_modules</c>, pamięci podręczne, pliki tymczasowe, kosze, kopie zapasowe,
/// wyniki budowania, maszyny wirtualne oraz archiwa i instalatory w Pobranych. Każde miejsce trafia do jednej grupy,
/// a do rozpoznanego folderu się nie wchodzi - sumy grup się nie nakładają.
/// </summary>
public static partial class DiskPatterns
{
    static readonly StringComparer NoCase = StringComparer.OrdinalIgnoreCase;

    // Nazwy folderów na dysku, nie teksty interfejsu.
    internal static readonly HashSet<string> Browsers = new(NoCase)
    {
        "mozilla", ".mozilla", "firefox", "librewolf", "waterfox", "zen", "google-chrome", "google-chrome-beta", "google-chrome-unstable",
        "chromium", "BraveSoftware", "Brave-Browser", "vivaldi", "vivaldi-snapshot", "microsoft-edge", "opera", "thorium", "falkon", "epiphany",
        "Chrome", "Edge", "Vivaldi", "Opera Software", "Yandex", "qutebrowser",
        "org.mozilla.firefox", "com.google.Chrome", "org.chromium.Chromium", "com.brave.Browser", "com.vivaldi.Vivaldi",
        "com.microsoft.Edge", "com.opera.Opera", "io.gitlab.librewolf-community", "app.zen_browser.zen",
    };

    /// <summary>Podfoldery ~/.cache i /var/cache należące do menedżerów pakietów i narzędzi programistycznych.</summary>
    internal static readonly Dictionary<string, string> PackageCaches = new(NoCase)
    {
        ["pip"] = "pip", ["uv"] = "uv", ["pypoetry"] = "Poetry", ["pipenv"] = "Pipenv", ["pnpm"] = "pnpm", ["yarn"] = "Yarn", ["npm"] = "npm",
        ["node"] = "Node.js", ["node-gyp"] = "node-gyp", ["electron"] = "Electron", ["electron-builder"] = "Electron", ["ms-playwright"] = "Playwright",
        ["ms-playwright-go"] = "Playwright", ["Cypress"] = "Cypress", ["puppeteer"] = "Puppeteer", ["prisma"] = "Prisma", ["go-build"] = "Go",
        ["goimports"] = "Go", ["golangci-lint"] = "Go", ["composer"] = "Composer", ["bazel"] = "Bazel", ["ccache"] = "ccache", ["sccache"] = "sccache",
        ["huggingface"] = "Hugging Face", ["torch"] = "PyTorch", ["whisper"] = "Whisper", ["pre-commit"] = "pre-commit", ["deno"] = "Deno", ["bun"] = "Bun",
        ["yay"] = "yay (AUR)", ["paru"] = "paru (AUR)", ["pikaur"] = "pikaur (AUR)", ["trizen"] = "trizen (AUR)", ["pacman"] = "pacman",
        ["apt"] = "apt", ["dnf"] = "dnf", ["libdnf5"] = "dnf", ["zypp"] = "zypper", ["PackageKit"] = "PackageKit", ["conda"] = "conda", ["nuget"] = "NuGet",
    };

    /// <summary>Foldery pamięci podręcznej w danych programów (~/.config, AppData, ~/.var/app).</summary>
    internal static readonly HashSet<string> CacheNames = new(NoCase)
    {
        "Cache", "Caches", "cache2", "Cache_Data", "Code Cache", "GPUCache", "CachedData", "CachedExtensionVSIXs", "CachedExtensions", // i18n: bez tłumaczenia
        "CachedProfilesData", "CacheStorage", "ShaderCache", "GrShaderCache", "GraphiteDawnCache", "DawnCache", "DawnGraphiteCache",
        "DawnWebGPUCache", "INetCache", "component_crx_cache", "extensions_crx_cache",
    };

    internal static readonly HashSet<string> JsBuild = new(NoCase) { ".next", ".nuxt", ".svelte-kit", ".angular", ".turbo", ".parcel-cache", ".vite", ".output", "dist", "build" };
    internal static readonly HashSet<string> PythonCaches = new(NoCase) { "__pycache__", ".mypy_cache", ".pytest_cache", ".ruff_cache", ".tox", ".nox", ".ipynb_checkpoints" };
    static readonly HashSet<string> VmImages = new(NoCase) { ".qcow2", ".vdi", ".vmdk", ".vhdx", ".vhd", ".ova", ".vma" };
    static readonly HashSet<string> BackupExtensions = new(NoCase) { ".bak", ".old", ".orig", ".backup", ".bkp" };
    internal static readonly HashSet<string> Installers = new(NoCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".deb", ".rpm", ".appimage", ".run", ".flatpak", ".snap", ".dmg", ".pkg", ".apk", ".xapk",
    };
    internal static readonly HashSet<string> DiscImages = new(NoCase) { ".iso", ".img", ".nrg", ".mdf" };
    static readonly HashSet<string> Archives = new(NoCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".txz", ".bz2", ".tbz2", ".zst", ".tzst", ".lz", ".lzma", ".cab",
    };

    // „old” i „stary” tylko jako cała nazwa albo dopisek na końcu („projekt_old”, „blog (stary)”):
    // „Stare zdjęcia”, „stary-blog” czy film „The Old Guard” to nie kopie.
    [GeneratedRegex(@"(?<![\p{L}])(backups?|bak|bkp|kopi[aei])(?![\p{L}])|(^|[\s_.\-(\[])(old|star[eya])[\s_.\-)\]\d]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BackupFolder();

    [GeneratedRegex(@"(?<![\p{L}])(backups?|bak|bkp|kopi[aei])(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BackupFile();

    /// <summary>Tytuł grupy w raporcie.</summary>
    public static string Title(DiskPattern p) => p switch
    {
        DiskPattern.NodeModules => "node_modules",
        DiskPattern.PackageCache => L.T("Cache menedżerów pakietów i narzędzi"),
        DiskPattern.BrowserCache => L.T("Cache przeglądarek"),
        DiskPattern.AppCache => L.T("Cache innych programów"),
        DiskPattern.Temp => L.T("Pliki tymczasowe"),
        DiskPattern.Trash => L.T("Kosz"),
        DiskPattern.Backup => L.T("Kopie zapasowe i stare wersje"),
        DiskPattern.Build => L.T("Wyniki budowania i środowiska projektów"),
        DiskPattern.Vm => L.T("Maszyny wirtualne i kontenery"),
        DiskPattern.Apps => L.T("Zainstalowane aplikacje"),
        _ => L.T("Archiwa i instalatory w Pobranych"),
    };

    /// <summary>Jedno zdanie dla LLM: co to jest i co zwykle da się z tym zrobić.</summary>
    public static string Hint(DiskPattern p) => p switch
    {
        DiskPattern.NodeModules => L.T("Pakiety JavaScript, do odtworzenia instalacją w projekcie. npm i yarn trzymają pełną kopię w każdym projekcie, pnpm dowiązuje pliki ze wspólnego magazynu - usunięcie node_modules zrobionego przez pnpm zwalnia mało."),
        DiskPattern.PackageCache => L.T("Pobrane pakiety i narzędzia. Zwykle do wyczyszczenia poleceniem danego narzędzia, pobiorą się ponownie."),
        DiskPattern.BrowserCache => L.T("Odtworzy się sam; czyścić z ustawień przeglądarki albo przy zamkniętej przeglądarce."),
        DiskPattern.AppCache => L.T("Foldery, które programy oznaczają jako pamięć podręczną. Zwykle odtworzą się same."),
        DiskPattern.Temp => L.T("Miejsca na pliki tymczasowe i foldery o nazwie tmp / temp. Pliki mogą być używane przez działające programy."),
        DiskPattern.Trash => L.T("Usunięte pliki, które nadal zajmują miejsce do opróżnienia kosza."),
        DiskPattern.Backup => L.T("Rozpoznane po nazwie, rozszerzeniu albo strukturze. Przed usunięciem sprawdzić, czy istnieje nowsza kopia."),
        DiskPattern.Build => L.T("Do odtworzenia budowaniem projektu albo ponownym utworzeniem środowiska."),
        DiskPattern.Vm => L.T("Dyski maszyn i obrazy kontenerów. Mogą zawierać jedyną kopię danych."),
        DiskPattern.Apps => L.T("Programy i ich środowiska, nie cache. Nie usuwać plików ręcznie; nieużywane środowiska Flatpaka usuwa `flatpak uninstall --unused`."),
        _ => L.T("Często już niepotrzebne po rozpakowaniu albo instalacji."),
    };

    /// <summary>Wszystkie rozpoznane miejsca pod <paramref name="root"/> (bez samego korzenia).</summary>
    public static List<DiskPlace> Find(DiskNode root, DiskReportContext ctx, CancellationToken ct = default)
    {
        var list = new List<DiskPlace>();
        var stack = new Stack<(DiskNode Node, bool Downloads)>();
        stack.Push((root, IsInside(root.FullPath, ctx.Downloads)));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (node, downloads) = stack.Pop();
            if (IsCacheHome(node, ctx) && node.FileList.Count > 0)
                list.Add(new DiskPlace(DiskPattern.AppCache, L.T("pliki wprost w folderze cache"), node, FilesOnly: true));
            else
                foreach (var f in node.FileList)
                    if (MatchFile(f, downloads) is { } place) list.Add(place);
            foreach (var c in node.Children)
            {
                if (Match(c, ctx) is { } m) list.Add(new DiskPlace(m.Pattern, m.Detail, c));
                else stack.Push((c, downloads || PathUtil.SamePath(c.FullPath, ctx.Downloads)));
            }
        }
        return list;
    }

    static bool IsInside(string path, string? folder) => !string.IsNullOrEmpty(folder) && PathUtil.IsSameOrInside(path, folder);

    /// <summary>Nazwa folderu; korzeń skanowania ma w <see cref="DiskNode.Name"/> całą ścieżkę.</summary>
    internal static string NameOf(DiskNode n) => n.Parent != null ? n.Name : Path.GetFileName(n.FullPath);

    /// <summary>Folder albo któryś nad nim ma nazwę kopii („backup”, „stare”).</summary>
    internal static bool LooksLikeBackup(DiskNode n)
    {
        for (var at = n; at.Parent != null; at = at.Parent)
            if (BackupFolder().IsMatch(at.Name)) return true;
        return false;
    }

    static string ParentName(DiskNode n) =>
        n.Parent != null ? NameOf(n.Parent) : Path.GetFileName(Path.GetDirectoryName(n.FullPath) ?? "");

    static string GrandName(DiskNode n) =>
        n.Parent != null ? ParentName(n.Parent) : Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(n.FullPath) ?? "") ?? "");

    static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>~/.cache albo /var/cache: każdy podfolder to cache osobnego programu, więc raport rozbija je na podfoldery.</summary>
    static bool IsCacheHome(DiskNode n, DiskReportContext ctx) =>
        NameOf(n) == ".cache" || n.FullPath == "/var/cache" || (!string.IsNullOrEmpty(ctx.CacheHome) && PathUtil.SamePath(n.FullPath, ctx.CacheHome));

    static bool HasFile(DiskNode n, string name) => n.FileList.Any(f => Is(f.Name, name));
    static bool HasFolder(DiskNode n, string name) => n.Children.Any(c => Is(c.Name, name));

    /// <summary>Rodzaj folderu albo null. Opis (<c>Detail</c>) bez nazw z dysku.</summary>
    internal static (DiskPattern Pattern, string Detail)? Match(DiskNode n, DiskReportContext ctx)
    {
        if (IsCacheHome(n, ctx)) return null; // rozbijany na podfoldery
        var name = NameOf(n);
        var parent = ParentName(n);

        if (Is(name, "node_modules")) return (DiskPattern.NodeModules, NodeManager(n));
        if (Is(name, ".pnpm-store") || Is(name, "store") && Is(parent, "pnpm")) return (DiskPattern.PackageCache, L.T("wspólny magazyn pnpm"));
        // Obiekty Flatpaka to tysiące plików nazwanych skrótem - bez tego zapychają listę największych.
        if (Is(name, "flatpak") && (Is(parent, "share") || n.FullPath == "/var/lib/flatpak") && HasFolder(n, "repo")) return (DiskPattern.Apps, "Flatpak");

        // ---------------- kosze i kopie synchronizacji programu
        if (Is(name, "Trash") && Is(parent, "share") || Is(name, "$Recycle.Bin") || Is(name, "RECYCLER") ||
            name == ".Trash" || name.StartsWith(".Trash-", StringComparison.Ordinal))
            return (DiskPattern.Trash, L.T("kosz systemu"));
        if (Is(name, Sync.SyncBin.Name)) return (DiskPattern.Backup, L.T("kosz synchronizacji Explorer3000"));
        if (Is(name, Sync.SyncVersions.Name)) return (DiskPattern.Backup, L.T("wersje plików z synchronizacji Explorer3000"));

        // ---------------- cache
        if (n.Parent != null ? IsCacheHome(n.Parent, ctx) : parent == ".cache")
        {
            if (Browsers.Contains(name)) return (DiskPattern.BrowserCache, L.T("cache przeglądarki"));
            return PackageCaches.TryGetValue(name, out var tool) ? (DiskPattern.PackageCache, tool) : (DiskPattern.AppCache, L.T("cache programu"));
        }
        if (Tool(name, parent, n) is { } t) return (DiskPattern.PackageCache, t);

        // ---------------- pliki tymczasowe
        if (n.FullPath is "/tmp" or "/var/tmp" || !string.IsNullOrEmpty(ctx.Temp) && PathUtil.SamePath(n.FullPath, ctx.Temp) ||
            Is(name, "Temp") && (Is(parent, "Local") || Is(parent, "Windows")))
            return (DiskPattern.Temp, L.T("folder tymczasowy systemu"));

        // ---------------- wyniki budowania (tylko z plikiem projektu obok)
        if (Build(n, name) is { } b) return (DiskPattern.Build, b);

        // ---------------- maszyny i kontenery
        if (Is(name, "containers") && Is(parent, "share")) return (DiskPattern.Vm, "Podman");
        if (Is(name, "docker") && Is(parent, "lib")) return (DiskPattern.Vm, "Docker");
        if (Is(name, "containerd") && Is(parent, "lib")) return (DiskPattern.Vm, "containerd");
        if (Is(name, "images") && Is(parent, "libvirt")) return (DiskPattern.Vm, "libvirt");
        if (Is(name, "machines") && Is(parent, "lib")) return (DiskPattern.Vm, "systemd-nspawn");
        if (Is(name, "VirtualBox VMs")) return (DiskPattern.Vm, "VirtualBox");

        // ---------------- cache w danych programów
        if (CacheNames.Contains(name) && OwnerKind(n) is { } owner)
            return owner ? (DiskPattern.BrowserCache, L.T("cache przeglądarki")) : (DiskPattern.AppCache, L.T("cache programu"));
        if (HasFile(n, "CACHEDIR.TAG")) return (DiskPattern.AppCache, L.T("oznaczony plikiem CACHEDIR.TAG"));

        // ---------------- kopie zapasowe
        if (Is(name, ".snapshots")) return (DiskPattern.Backup, L.T("migawki (snapper)"));
        if (Is(name, "timeshift")) return (DiskPattern.Backup, L.T("migawki (Timeshift)"));
        if (Is(name, "Windows.old")) return (DiskPattern.Backup, L.T("poprzednia instalacja Windows"));
        if (Is(name, "WindowsImageBackup") || Is(name, "FileHistory")) return (DiskPattern.Backup, L.T("kopia systemu Windows"));
        if (HasFolder(n, "data") && HasFolder(n, "index") && HasFolder(n, "keys") && HasFolder(n, "snapshots") && HasFile(n, "config"))
            return (DiskPattern.Backup, L.T("repozytorium restic"));
        if (HasFolder(n, "data") && HasFile(n, "config") && n.FileList.Any(f => f.Name.StartsWith("integrity.", StringComparison.Ordinal)))
            return (DiskPattern.Backup, L.T("repozytorium borg"));
        if (BackupFolder().IsMatch(name)) return (DiskPattern.Backup, L.T("folder z nazwą kopii"));

        if (Is(name, "tmp") || Is(name, "temp") || Is(name, ".tmp")) return (DiskPattern.Temp, L.T("folder o nazwie tmp / temp"));
        return null;
    }

    /// <summary>npm, yarn, pnpm albo bun - po plikach, które menedżer zostawia w node_modules i obok.</summary>
    static string NodeManager(DiskNode n)
    {
        if (HasFolder(n, ".pnpm") || HasFile(n, ".modules.yaml")) return "pnpm";
        if (HasFile(n, ".package-lock.json")) return "npm";
        if (HasFile(n, ".yarn-integrity") || HasFile(n, ".yarn-state.yml")) return "yarn";
        // Pakiet w monorepo nie ma własnego pliku blokady - jest w którymś folderze wyżej.
        var p = n.Parent;
        for (int i = 0; i < 5 && p != null; i++, p = p.Parent)
        {
            if (HasFile(p, "pnpm-lock.yaml")) return "pnpm";
            if (HasFile(p, "package-lock.json")) return "npm";
            if (HasFile(p, "yarn.lock")) return "yarn";
            if (HasFile(p, "bun.lock") || HasFile(p, "bun.lockb")) return "bun";
        }
        return L.T("menedżer nieznany");
    }

    /// <summary>Magazyny narzędzi poza ~/.cache.</summary>
    static string? Tool(string name, string parent, DiskNode n)
    {
        if (Is(name, ".npm") || Is(name, "npm-cache")) return "npm";
        if (Is(parent, "pnpm") && Is(name, "package-manager-store")) return "pnpm";
        if (Is(parent, ".nuget") && Is(name, "packages")) return "NuGet";
        if (Is(parent, "NuGet") && (Is(name, "v3-cache") || Is(name, "http-cache") || Is(name, "plugins-cache"))) return "NuGet";
        if (Is(parent, ".cargo") && (Is(name, "registry") || Is(name, "git"))) return "Cargo";
        if (Is(parent, ".rustup") && Is(name, "toolchains")) return "rustup";
        if (Is(parent, ".gradle") && (Is(name, "caches") || Is(name, "wrapper"))) return "Gradle";
        if (Is(parent, ".m2") && Is(name, "repository")) return "Maven";
        if (Is(parent, "pkg") && Is(name, "mod") && Is(GrandName(n), "go")) return "Go";
        if (Is(parent, "berry") && Is(name, "cache")) return "Yarn";
        if (Is(name, "Cache") && Is(parent, "Yarn")) return "Yarn";
        if (Is(name, "Cache") && Is(parent, "pip")) return "pip";
        if (Is(name, "cache") && Is(parent, "uv")) return "uv";
        if (Is(name, "cache") && Is(parent, "install") && Is(GrandName(n), ".bun")) return "Bun";
        if (Is(name, "pkgs") && parent.Contains("conda", StringComparison.OrdinalIgnoreCase)) return "conda";
        if (Is(name, "Download") && Is(parent, "SoftwareDistribution")) return "Windows Update";
        return null;
    }

    static string? Build(DiskNode n, string name)
    {
        // Pliki z pakietów systemu (Python w /usr/lib) - nie do sprzątania.
        if (n.FullPath.StartsWith("/usr/", StringComparison.Ordinal) && !n.FullPath.StartsWith("/usr/local/", StringComparison.Ordinal)) return null;
        if (HasFile(n, "pyvenv.cfg")) return L.T("środowisko wirtualne Pythona");
        if (PythonCaches.Contains(name)) return L.T("pliki pośrednie Pythona");
        if (n.Parent is not { } p) return null;
        if (Is(name, "target"))
        {
            if (HasFile(p, "Cargo.toml") || HasFile(n, "CACHEDIR.TAG")) return "Rust (Cargo)";
            if (HasFile(p, "pom.xml")) return "Maven";
        }
        if ((Is(name, "bin") || Is(name, "obj")) && p.FileList.Any(f => f.Name.EndsWith("proj", StringComparison.OrdinalIgnoreCase) &&
                Path.GetExtension(f.Name).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj" or ".vcxproj")) return ".NET";
        if ((Is(name, "build") || Is(name, ".gradle")) && (HasFile(p, "build.gradle") || HasFile(p, "build.gradle.kts") || HasFile(p, "settings.gradle"))) return "Gradle";
        if (Is(name, "build") && HasFile(p, "CMakeLists.txt")) return "CMake";
        if (JsBuild.Contains(name) && HasFile(p, "package.json")) return "JavaScript";
        return null;
    }

    /// <summary>Folder w danych programu: true = przeglądarka, false = inny program, null = nie dane programów.</summary>
    static bool? OwnerKind(DiskNode n)
    {
        bool data = false;
        var dir = Path.GetDirectoryName(n.FullPath);
        while (!string.IsNullOrEmpty(dir))
        {
            var name = Path.GetFileName(dir);
            if (name.Length == 0) break;
            if (Browsers.Contains(name)) return true;
            if (Is(name, ".config") || Is(name, "AppData") || Is(name, ".var") || Is(name, "ProgramData") || Is(name, "share") && Is(Path.GetFileName(Path.GetDirectoryName(dir)) ?? "", ".local"))
                data = true;
            dir = Path.GetDirectoryName(dir);
        }
        return data ? false : null;
    }

    static DiskPlace? MatchFile(DiskFile f, bool downloads)
    {
        var name = f.Name;
        int dot = name.LastIndexOf('.');
        var ext = dot > 0 ? name.AsSpan(dot) : default;
        if (ext.Length > 0)
        {
            if (Has(VmImages, ext)) return new(DiskPattern.Vm, L.T("obraz dysku maszyny"), f.Folder, f);
            if (Has(BackupExtensions, ext)) return new(DiskPattern.Backup, L.T("rozszerzenie kopii"), f.Folder, f);
        }
        if (name.EndsWith('~')) return new(DiskPattern.Backup, L.T("kopia z edytora"), f.Folder, f);
        // Sama nazwa to słaba przesłanka: drobne pliki („backup.svg” w kodzie programu) tylko zawyżałyby liczbę miejsc.
        if (f.Size >= 1 << 20 && BackupFile().IsMatch(name)) return new(DiskPattern.Backup, L.T("plik z nazwą kopii"), f.Folder, f);
        if (!downloads || ext.Length == 0) return null;
        var kind = Has(Installers, ext) ? L.T("instalator") : Has(DiscImages, ext) ? L.T("obraz płyty") : Has(Archives, ext) ? L.T("archiwum") : null;
        if (kind == null) return null;
        // Folder o tej samej nazwie obok: archiwum zwykle jest już rozpakowane.
        var stem = Stem(name);
        bool unpacked = f.Folder.Children.Any(c => Is(c.Name, stem));
        return new(DiskPattern.Downloads, unpacked ? L.T($"{kind}, obok jest folder o tej samej nazwie") : kind, f.Folder, f);
    }

    static bool Has(HashSet<string> set, ReadOnlySpan<char> ext) => set.GetAlternateLookup<ReadOnlySpan<char>>().Contains(ext);

    /// <summary>Nazwa bez rozszerzenia, także podwójnego („dane.tar.gz” → „dane”).</summary>
    static string Stem(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? stem[..^4] : stem;
    }
}
