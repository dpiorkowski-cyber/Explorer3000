namespace Explorer3000.Services;

/// <summary>Rodzina systemu (Linux) według sposobu instalowania programów.</summary>
public enum PackageFamily
{
    /// <summary>Bez apt, pacmana, dnf i zyppera (np. NixOS): program tylko nazywa pakiet.</summary>
    Unknown,
    /// <summary>Debian, Ubuntu, Mint.</summary>
    Apt,
    /// <summary>Arch, CachyOS, Manjaro.</summary>
    Pacman,
    /// <summary>Fedora i pochodne.</summary>
    Dnf,
    /// <summary>openSUSE.</summary>
    Zypper,
    /// <summary>rpm-ostree (Silverblue, Bazzite): /usr tylko do odczytu, nic nie instalujemy.</summary>
    Ostree,
}

/// <summary>Nazwy pakietu w każdej rodzinie, sprawdzone w repozytoriach (kilka nazw po spacji = instalowane razem).</summary>
public sealed record SystemPackage(string Apt, string Pacman, string Dnf, string Zypper)
{
    public string Name(PackageFamily family) => family switch
    {
        PackageFamily.Apt => Apt,
        PackageFamily.Dnf or PackageFamily.Ostree => Dnf,
        PackageFamily.Zypper => Zypper,
        _ => Pacman, // bez znanej rodziny: nazwy z Archa są najbliższe nazwom samych projektów
    };

    /// <summary>Oba pakiety naraz, bez powtórzeń (np. Remmina z dwiema wtyczkami).</summary>
    public SystemPackage With(SystemPackage other) =>
        new(Join(Apt, other.Apt), Join(Pacman, other.Pacman), Join(Dnf, other.Dnf), Join(Zypper, other.Zypper));

    static string Join(string a, string b) => string.Join(' ', a.Split(' ').Union(b.Split(' ')));
}

/// <summary>
/// Pakiety systemowe na Linuksie: rozpoznanie rodziny, nazwy, polecenie instalacji dla roota (pkexec, pełne ścieżki,
/// lista argumentów) i podpowiedź do terminala. Bez okien, żeby testy wykonywały te same polecenia w kontenerach.
/// </summary>
public static class SystemPackages
{
    public const string Apt = "/usr/bin/apt";
    public const string AptGet = "/usr/bin/apt-get";
    const string OstreeBooted = "/run/ostree-booted";
    const string RpmOstree = "/usr/bin/rpm-ostree";

    public static readonly SystemPackage Plocate = new("plocate", "plocate", "plocate", "plocate");
    public static readonly SystemPackage SevenZip = new("7zip", "7zip", "7zip", "7zip");
    public static readonly SystemPackage Attr = new("attr", "attr", "attr", "attr");
    public static readonly SystemPackage ExifTool = new("libimage-exiftool-perl", "perl-image-exiftool", "perl-Image-ExifTool", "exiftool");
    public static readonly SystemPackage GHex = new("ghex", "ghex", "ghex", "ghex");
    public static readonly SystemPackage Meld = new("meld", "meld", "meld", "meld");
    public static readonly SystemPackage SecretTool = new("libsecret-tools", "libsecret", "libsecret", "secret-tool");
    public static readonly SystemPackage Samba = new("samba", "samba", "samba samba-usershares", "samba");
    public static readonly SystemPackage Sshfs = new("sshfs", "sshfs", "fuse-sshfs", "sshfs");
    public static readonly SystemPackage OpenSshClient = new("openssh-client", "openssh", "openssh-clients", "openssh-clients");
    public static readonly SystemPackage Cron = new("cron", "cronie", "cronie", "cronie");
    public static readonly SystemPackage Fuse2 = new("libfuse2", "fuse2", "fuse-libs", "libfuse2");
    public static readonly SystemPackage Remmina = new("remmina", "remmina", "remmina", "remmina");
    public static readonly SystemPackage RemminaRdpPlugin = new("remmina-plugin-rdp", "freerdp", "remmina-plugins-rdp", "remmina-plugin-rdp");
    public static readonly SystemPackage RemminaVncPlugin = new("remmina-plugin-vnc", "libvncserver", "remmina-plugins-vnc", "remmina-plugin-vnc");
    public static readonly SystemPackage RemminaRdp = Remmina.With(RemminaRdpPlugin);
    public static readonly SystemPackage RemminaVnc = Remmina.With(RemminaVncPlugin);
    public static readonly SystemPackage FreeRdp = new("freerdp3-x11", "freerdp", "freerdp", "freerdp");
    public static readonly SystemPackage TigerVnc = new("tigervnc-viewer", "tigervnc", "tigervnc", "tigervnc");
    /// <summary>Fedora nie ma gvncviewer w repozytorium (pusta nazwa).</summary>
    public static readonly SystemPackage GVncViewer = new("gvncviewer", "gtk-vnc", "", "gtk-vnc-tools");
    public static readonly SystemPackage XdgPortal = new("xdg-desktop-portal", "xdg-desktop-portal", "xdg-desktop-portal", "xdg-desktop-portal");
    public static readonly SystemPackage Pkexec = new("pkexec", "polkit", "polkit", "pkexec");

    public static readonly SystemPackage Flatpak = new("flatpak", "flatpak", "flatpak", "flatpak");
    public static readonly SystemPackage Restic = new("restic", "restic", "restic", "restic");
    public static readonly SystemPackage Podman = new("podman", "podman", "podman", "podman");
    public static readonly SystemPackage Virsh = new("libvirt-clients", "libvirt", "libvirt-client", "libvirt-client");

    public static readonly SystemPackage Poppler = new("poppler-utils", "poppler", "poppler-utils", "poppler-tools");
    /// <summary>Fedora ma w swoim repozytorium wydanie bez zastrzeżonych kodeków (ffmpeg-free).</summary>
    public static readonly SystemPackage Ffmpeg = new("ffmpeg", "ffmpeg", "ffmpeg-free", "ffmpeg");
    public static readonly SystemPackage Bubblewrap = new("bubblewrap", "bubblewrap", "bubblewrap", "bubblewrap");
    public static readonly SystemPackage UtilLinux = new("util-linux", "util-linux", "util-linux", "util-linux");

    /// <summary>Pakiet z poleceniem używanym przez kopie i podgląd albo null (część systemu, nie do doinstalowania).</summary>
    public static SystemPackage? ForProgram(string program) => program switch
    {
        "restic" => Restic,
        "podman" => Podman,
        "virsh" => Virsh,
        "ssh" or "ssh-keygen" => OpenSshClient,
        "pdftoppm" or "pdftotext" => Poppler,
        "ffmpeg" => Ffmpeg,
        "bwrap" => Bubblewrap,
        "prlimit" => UtilLinux,
        _ => null,
    };

    /// <summary>Pakiety z tymi programami naraz; null, gdy żadnego nie znamy.</summary>
    public static SystemPackage? ForPrograms(IEnumerable<string> programs) =>
        programs.Select(ForProgram).OfType<SystemPackage>().Aggregate((SystemPackage?)null, (all, one) => all == null ? one : all.With(one));

    /// <summary>Polecenie instalacji programu na tym systemie (Windows: winget) albo null, gdy go nie znamy.</summary>
    public static string? InstallHint(string program) =>
        OperatingSystem.IsWindows() ? program == "restic" ? "winget install --id restic.restic -e" : null
        : ForProgram(program) is { } package ? Hint(package) : null;

    /// <summary>Komunikat o braku programu, z gotowym poleceniem, gdy je znamy.</summary>
    public static string Missing(string program) => InstallHint(program) is { } hint
        ? L.F("Brak programu {0}. Zainstaluj go: {1}", program, hint)
        : L.F("Brak programu {0} - zainstaluj go.", program);

    static readonly Lazy<PackageFamily> _current = new(() =>
        OperatingSystem.IsLinux() ? Detect(Exists, ReadOsRelease()) : PackageFamily.Unknown);

    /// <summary>Rodzina tego systemu.</summary>
    public static PackageFamily Current => _current.Value;

    static bool Exists(string path) => File.Exists(path);

    static string ReadOsRelease()
    {
        foreach (var path in new[] { "/etc/os-release", "/usr/lib/os-release" })
        {
            try { return File.ReadAllText(path); }
            catch { }
        }
        return "";
    }

    /// <summary>
    /// Stałe ścieżki menedżerów (nie PATH: to uruchamia root). Gdy jest ich kilka (Fedora z pakietem apt, Arch
    /// z dnf), wygrywa ten właściwy dla dystrybucji z os-release.
    /// </summary>
    public static PackageFamily Detect(Func<string, bool> exists, string osRelease)
    {
        if (exists(OstreeBooted)) return exists(RpmOstree) ? PackageFamily.Ostree : PackageFamily.Unknown;
        var found = new List<PackageFamily>();
        if (exists(Apt) || exists(AptGet)) found.Add(PackageFamily.Apt);
        if (exists(UpdateCommands.Pacman)) found.Add(PackageFamily.Pacman);
        if (exists(UpdateCommands.Dnf)) found.Add(PackageFamily.Dnf);
        if (exists(UpdateCommands.Zypper)) found.Add(PackageFamily.Zypper);
        var own = FromOsRelease(osRelease);
        return found.Contains(own) ? own : found.Count > 0 ? found[0] : PackageFamily.Unknown;
    }

    /// <summary>Rodzina z <c>ID</c>, a potem <c>ID_LIKE</c> pliku os-release.</summary>
    static PackageFamily FromOsRelease(string text)
    {
        string Value(string key) => text.Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..].Trim('"', '\'') ?? "";
        foreach (var id in (Value("ID") + " " + Value("ID_LIKE")).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (id is "debian" or "ubuntu") return PackageFamily.Apt;
            if (id == "arch") return PackageFamily.Pacman;
            if (id is "fedora" or "rhel" or "centos") return PackageFamily.Dnf;
            if (id.Contains("suse", StringComparison.Ordinal)) return PackageFamily.Zypper;
        }
        return PackageFamily.Unknown;
    }

    /// <summary>Czy w tej rodzinie program sam umie instalować pakiety.</summary>
    public static bool CanInstall(PackageFamily family) =>
        family is PackageFamily.Apt or PackageFamily.Pacman or PackageFamily.Dnf or PackageFamily.Zypper;

    /// <summary>
    /// Polecenie instalacji pakietów z repozytorium (dla pkexec) albo null, gdy tu nie instalujemy. Arch: zwykłe
    /// <c>-S</c>, nigdy <c>-Sy pakiet</c> (częściowa aktualizacja); <c>LC_ALL=C</c>, żeby rozpoznać nieaktualną bazę.
    /// </summary>
    public static string[]? InstallCommand(PackageFamily family, IReadOnlyList<string> packages, Func<string, bool>? exists = null)
    {
        if (packages.Count == 0 || packages.Any(p => p.Length == 0 || p.StartsWith('-')))
            throw new ArgumentException("packages: " + string.Join(' ', packages), nameof(packages));
        return family switch
        {
            PackageFamily.Apt => UpdateCommands.AptInstall((exists ?? Exists)(Apt) ? Apt : AptGet, packages, allowDowngrades: false),
            PackageFamily.Pacman => ["/usr/bin/env", "LC_ALL=C", UpdateCommands.Pacman, "-S", "--needed", "--noconfirm", .. packages],
            PackageFamily.Dnf => [UpdateCommands.Dnf, "install", "-y", .. packages],
            PackageFamily.Zypper => [UpdateCommands.Zypper, "--non-interactive", "install", .. packages],
            _ => null,
        };
    }

    /// <summary>Polecenie do terminala (podpowiedź w komunikatach); bez znanego menedżera sama nazwa pakietu.</summary>
    public static string Hint(PackageFamily family, SystemPackage package) => Hint(family, package.Name(family));

    /// <summary>To samo dla podanej nazwy (kilku nazw po spacji).</summary>
    public static string Hint(PackageFamily family, string name) => family switch
    {
        PackageFamily.Apt => "sudo apt install " + name,
        PackageFamily.Pacman => "sudo pacman -S " + name,
        PackageFamily.Dnf => "sudo dnf install " + name,
        PackageFamily.Zypper => "sudo zypper install " + name,
        PackageFamily.Ostree => "sudo rpm-ostree install " + name,
        _ => name.Contains(' ') ? L.F("pakiety {0}", name.Replace(" ", ", ")) : L.F("pakiet {0}", name),
    };

    public static string Hint(SystemPackage package) => Hint(Current, package);

    /// <summary>Zapytanie (jako zwykły użytkownik), czy pakiet jest w repozytoriach.</summary>
    public static (string Program, string[] Args)? AvailabilityQuery(PackageFamily family, string package) => family switch
    {
        PackageFamily.Apt => ("/usr/bin/apt-cache", ["policy", package]),
        PackageFamily.Pacman => (UpdateCommands.Pacman, ["-Si", "--", package]),
        // -C: tylko pamięć podręczna (dnf5 czyta systemową); bez niej nie czekamy na pobieranie spisów.
        PackageFamily.Dnf => (UpdateCommands.Dnf, ["-C", "-q", "repoquery", "--qf", "%{name}\\n", package]),
        PackageFamily.Zypper => (UpdateCommands.Zypper, ["--non-interactive", "--no-refresh", "-q", "search", "--match-exact", "-t", "package", package]),
        _ => null,
    };

    /// <summary>
    /// Odpowiedź na <see cref="AvailabilityQuery"/>. dnf bez spisów i zypper z innym błędem niż „nie ma” (104):
    /// zakładamy, że jest (nazwy są sprawdzone), a brak pokaże sama instalacja.
    /// </summary>
    public static bool IsAvailable(PackageFamily family, string package, int exitCode, string output) => family switch
    {
        PackageFamily.Apt => exitCode == 0 && output.Split('\n').Any(l =>
            l.TrimStart().StartsWith("Candidate:", StringComparison.Ordinal) && !l.Contains("(none)")),
        PackageFamily.Pacman => exitCode == 0,
        PackageFamily.Dnf => exitCode != 0 || output.Split('\n').Any(l => l.Trim() == package),
        PackageFamily.Zypper => exitCode != 104,
        _ => false,
    };

    /// <summary>
    /// Błąd pacmana wynikający ze starej bazy pakietów: pliku nie ma już na serwerze lustrzanym (404), brak pakietu
    /// w bazie, zależności nie pasują do zainstalowanych. Sam brak sieci to co innego.
    /// </summary>
    public static bool PacmanOutOfDate(string errors) =>
        errors.Contains("returned error: 404", StringComparison.Ordinal) ||
        errors.Contains("target not found", StringComparison.Ordinal) ||
        errors.Contains("could not satisfy dependencies", StringComparison.Ordinal);

    public static string PacmanOutOfDateMessage =>
        L.T("Baza pakietów jest nieaktualna: zaktualizuj najpierw cały system (sudo pacman -Syu), potem spróbuj jeszcze raz.");
}
