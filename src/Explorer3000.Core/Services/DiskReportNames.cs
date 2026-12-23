using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Rodzaj pliku w raporcie zajętości (po rozszerzeniu).</summary>
public enum DiskFileKind { Video, Audio, Image, Archive, DiscImage, Installer, Vm, Database, Model, Document, Program, Code, Other }

/// <summary>Rozszerzenia znane raportowi: rodzaj pliku i to, co wolno zostawić po anonimizacji nazwy.</summary>
public static class DiskFileKinds
{
    static readonly Dictionary<string, DiskFileKind> Map = Build(
        (DiskFileKind.Video, ".mp4 .mkv .avi .mov .webm .m4v .wmv .flv .mpg .mpeg .m2ts .vob .ogv .3gp .rmvb .divx .insv .braw .r3d"),
        (DiskFileKind.Audio, ".mp3 .flac .ogg .opus .wav .m4a .m4b .aac .wma .aiff .aif .ape .mka .mid .dsf .cue"),
        (DiskFileKind.Image, ".jpg .jpeg .png .gif .bmp .webp .svg .ico .tif .tiff .heic .heif .avif .jxl .raw .cr2 .cr3 .nef .arw .dng .orf .rw2 .raf .psd .psb .xcf .kra .ai .eps .afphoto .afdesign .blend .xmp"),
        (DiskFileKind.Archive, ".zip .7z .rar .tar .gz .tgz .xz .txz .bz2 .tbz2 .zst .tzst .lz .lz4 .lzma .cab .ace .arj .br .001 .002 .r00 .r01 .par2"), // i18n: bez tłumaczenia
        (DiskFileKind.DiscImage, ".iso .img .nrg .mdf .mds .wim .esd .squashfs .bin"),
        (DiskFileKind.Installer, ".exe .msi .msix .msixbundle .appx .appxbundle .deb .rpm .appimage .run .flatpak .flatpakref .snap .dmg .pkg .apk .xapk .aab .ipa"),
        (DiskFileKind.Vm, ".qcow2 .vdi .vmdk .vhdx .vhd .ova .ovf .vma .vmem .vmsn .avhdx .nvram"),
        (DiskFileKind.Database, ".db .sqlite .sqlite3 .db3 .mdb .accdb .mdf .ldf .ndf .sql .dump .dmp .bson .rdb .ibd .frm .wal .parquet .arrow .avro .pst .ost .mbox .eml"),
        (DiskFileKind.Model, ".gguf .ggml .safetensors .ckpt .pt .pth .onnx .h5 .hdf5 .tflite .npz .npy .pkl"),
        (DiskFileKind.Document, ".pdf .doc .docx .odt .rtf .xls .xlsx .xlsm .ods .csv .tsv .ppt .pptx .odp .epub .mobi .azw3 .djvu .txt .md .tex .one .pages .numbers .key .vsdx .dwg .dxf .stl .step .3mf .gcode .kdbx"),
        (DiskFileKind.Program, ".dll .so .a .lib .o .obj .dylib .jar .war .class .pyc .pyd .node .wasm .pdb .sys .rlib .rmeta .ko .efi .pak .asar .dat .idx .pack .cache"),
        (DiskFileKind.Code, ".cs .csproj .sln .c .h .cpp .hpp .cc .rs .go .java .kt .swift .py .ipynb .js .mjs .cjs .ts .mts .cts .tsx .jsx .vue .svelte .php .rb .pl .lua .sh .fish .ps1 .bat .cmd .html .htm .css .scss .less .json .jsonl .xml .yml .yaml .toml .ini .conf .cfg .log .map .lock .po .mo .resx .xaml .axaml .kql .gradle .cmake .dockerfile .env .properties .patch .diff")); // i18n: bez tłumaczenia

    /// <summary>Znane, ale nic nie mówią o rodzaju („.bak”): zostają po anonimizacji, w zestawieniu rodzajów to „inne”.</summary>
    static readonly HashSet<string> Neutral = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bak", ".old", ".orig", ".backup", ".bkp", ".tmp", ".temp", ".part", ".crdownload", ".download", ".partial", ".swp", ".torrent", ".bag", ".vma", ".ttf", ".otf", ".woff", ".woff2",
        ".srt", ".sub", ".ass", ".nfo", ".url", ".lnk", ".desktop", ".crx", ".xpi", ".journal", ".gpg", ".asc", ".sig", ".pem", ".crt", ".pub", ".p12", ".pfx", ".ics", ".vcf",
    };

    static Dictionary<string, DiskFileKind> Build(params (DiskFileKind Kind, string Extensions)[] groups)
    {
        var map = new Dictionary<string, DiskFileKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var (kind, list) in groups)
            foreach (var e in list.Split(' ')) map.TryAdd(e, kind); // powtórzone rozszerzenie: pierwszy rodzaj
        return map;
    }

    public static bool IsKnown(string extension) => Map.ContainsKey(extension) || Neutral.Contains(extension);

    public static DiskFileKind Of(ReadOnlySpan<char> extension) =>
        extension.Length > 1 && Map.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(extension, out var k) ? k : DiskFileKind.Other;

    /// <summary>Rozszerzenie z kropką albo puste; „libX.so.5.1” to „.so”.</summary>
    public static ReadOnlySpan<char> Extension(DiskFile f)
    {
        int so = f.Name.IndexOf(".so.", StringComparison.Ordinal);
        if (so > 0) return f.Name.AsSpan(so, 3);
        var ext = Path.GetExtension(f.Name.AsSpan());
        // Same cyfry spoza listy to numer wersji („2.1.354”), nie rozszerzenie.
        return ext.Length > 1 && (IsKnown(ext.ToString()) || ext[1..].ContainsAnyExceptInRange('0', '9')) ? ext : default;
    }

    public static DiskFileKind Of(DiskFile f)
    {
        var ext = Extension(f);
        // .ts / .mts to kod TypeScript albo nagranie z tunera i kamery - rozstrzyga rozmiar.
        if (f.Size >= 5 << 20 && (ext.Equals(".ts", StringComparison.OrdinalIgnoreCase) || ext.Equals(".mts", StringComparison.OrdinalIgnoreCase)))
            return DiskFileKind.Video;
        return Of(ext);
    }

    public static string Name(DiskFileKind k) => k switch
    {
        DiskFileKind.Video => L.T("wideo"),
        DiskFileKind.Audio => L.T("dźwięk"),
        DiskFileKind.Image => L.T("zdjęcia i grafika"),
        DiskFileKind.Archive => L.T("archiwa"),
        DiskFileKind.DiscImage => L.T("obrazy płyt i dysków"),
        DiskFileKind.Installer => L.T("instalatory i programy"),
        DiskFileKind.Vm => L.T("maszyny wirtualne"),
        DiskFileKind.Database => L.T("bazy danych, zrzuty, poczta"),
        DiskFileKind.Model => L.T("modele i dane AI"),
        DiskFileKind.Document => L.T("dokumenty"),
        DiskFileKind.Program => L.T("biblioteki i dane programów"),
        DiskFileKind.Code => L.T("kod i tekst"),
        _ => L.T("inne"),
    };
}

/// <summary>
/// Nazwy i ścieżki w raporcie: względem analizowanego folderu, katalog domowy jako <c>~</c>, a po włączeniu
/// anonimizacji „folder-012” i „plik-034.mkv”. Ta sama nazwa (bez rozszerzenia) ma zawsze ten sam numer, więc widać
/// powtórzenia. Bez zmian zostają tylko nazwy ze stałej listy (foldery systemowe, node_modules, znane programy)
/// i znane rozszerzenia - nieznane rozszerzenie mogłoby być częścią nazwy („umowa.Kowalski”).
/// </summary>
public sealed partial class DiskReportNames
{
    /// <summary>Długie skróty (warstwy kontenerów, obiekty Flatpaka, magazyn pnpm) zjadają limit i nic nie mówią.</summary>
    [GeneratedRegex("(?<=[0-9a-fA-F]{8})[0-9a-fA-F]{24,}")]
    private static partial Regex LongHash();

    const int MaxSegment = 100, MaxPath = 240;

    readonly string _root, _home;
    readonly bool _anonymize, _homeBelowRoot;
    readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);

    public DiskReportNames(string root, string home, bool anonymize)
    {
        _root = root;
        _home = home;
        _anonymize = anonymize;
        _homeBelowRoot = home.Length > 0 && !PathUtil.SamePath(root, home) && PathUtil.IsSameOrInside(home, root);
    }

    /// <summary>Ile nazw zastąpiono.</summary>
    public int Replaced => _numbers.Count;

    static char Sep => Path.DirectorySeparatorChar;

    /// <summary>Analizowany folder: „~/Pobrane/”, „/mnt/dysk/”, „C:\”.</summary>
    public string Root => _home.Length > 0 && PathUtil.IsSameOrInside(_root, _home) ? WithHome(_root, folder: true) : Absolute(_root);

    /// <summary>Ścieżka folderu albo pliku względem korzenia; folder kończy się separatorem.</summary>
    public string Relative(string fullPath, bool folder)
    {
        if (PathUtil.SamePath(fullPath, _root)) return "." + Sep;
        if (_homeBelowRoot && PathUtil.IsSameOrInside(fullPath, _home)) return WithHome(fullPath, folder);
        return Limit(Join(After(fullPath, _root), folder), MaxPath);
    }

    /// <summary>Nazwa folderu w drzewie (jeden człon, z separatorem na końcu).</summary>
    public string FolderName(DiskNode n) =>
        (_homeBelowRoot && PathUtil.SamePath(n.FullPath, _home) ? "~" : Segment(n.Name, folder: true)) + Sep;

    /// <summary>Rozszerzenie do zestawienia; po anonimizacji nieznane = null.</summary>
    public string? Extension(string ext) => !_anonymize || DiskFileKinds.IsKnown(ext) ? Limit(Clean(ext), 20) : null;

    string WithHome(string path, bool folder)
    {
        var rest = After(path, _home);
        return rest.Length == 0 ? "~" + Sep : Limit("~" + Sep + Join(rest, folder), MaxPath);
    }

    string Absolute(string path)
    {
        var root = Path.GetPathRoot(path) ?? "";
        // Udział sieciowy (\\serwer\udział) to też nazwy - każdy człon osobno.
        var lead = root.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\" : root;
        var rest = path[Math.Min(lead.Length, path.Length)..].Trim(Sep);
        return rest.Length == 0 ? lead : Limit(lead + Join(rest, folder: true), MaxPath);
    }

    static string After(string path, string parent) => path.Length <= parent.Length ? "" : path[parent.Length..].Trim(Sep);

    string Join(string relative, bool folder)
    {
        var parts = relative.Split(Sep, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++) parts[i] = Segment(parts[i], folder || i < parts.Length - 1);
        return string.Join(Sep, parts) + (folder ? Sep.ToString() : "");
    }

    string Segment(string name, bool folder)
    {
        if (_anonymize) return Alias(name, folder);
        return Limit(Clean(LongHash().Replace(name, "…")), MaxSegment);
    }

    string Alias(string name, bool folder)
    {
        if (Known.Contains(name)) return name;
        string stem = name, tail = "";
        if (!folder)
        {
            if (stem.Length > 1 && stem.EndsWith('~')) (stem, tail) = (stem[..^1], "~");
            // Najwyżej dwa rozszerzenia („zrzut.sql.gz”), tylko ze znanej listy.
            for (int i = 0; i < 2; i++)
            {
                var ext = Path.GetExtension(stem);
                if (ext.Length < 2 || ext.Length == stem.Length || !DiskFileKinds.IsKnown(ext)) break;
                stem = stem[..^ext.Length];
                tail = ext.ToLowerInvariant() + tail;
            }
            if (Known.Contains(stem)) return stem + tail;
        }
        if (!_numbers.TryGetValue(stem, out int n)) _numbers[stem] = n = _numbers.Count + 1;
        return (stem.StartsWith('.') ? "." : "") + (folder ? L.T("folder") : L.T("plik")) + "-" + n.ToString("000", CultureInfo.InvariantCulture) + tail;
    }

    // =====================================================================
    // Tekst bezpieczny w Markdownie
    // =====================================================================

    /// <summary>
    /// Nazwa bez znaków, które psują raport albo ukrywają treść: nowe linie, znaki sterujące, zmiana kierunku pisma,
    /// znaki niewidoczne (także „tagi” Unicode, którymi da się przemycić ukryty tekst do LLM) jako <c>\u{202E}</c>.
    /// </summary>
    public static string Clean(string s)
    {
        bool dirty = false;
        foreach (var c in s)
            if (char.IsControl(c) || char.IsSurrogate(c) || c > 0x7F && Hidden(CharUnicodeInfo.GetUnicodeCategory(c))) { dirty = true; break; }
        if (!dirty) return s;
        var sb = new StringBuilder(s.Length + 8);
        foreach (var r in s.EnumerateRunes()) // niesparowany surogat = U+FFFD
        {
            if (Hidden(Rune.GetUnicodeCategory(r))) sb.Append($"\\u{{{r.Value:X}}}");
            else sb.Append(r.ToString());
        }
        return sb.ToString();
    }

    static bool Hidden(UnicodeCategory c) => c is UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned;

    /// <summary>Skraca środek („początek…koniec.mkv”), nie rozcinając pary surogatów.</summary>
    static string Limit(string s, int max)
    {
        if (s.Length <= max) return s;
        int head = max * 6 / 10, tail = s.Length - (max - head - 1);
        if (char.IsHighSurrogate(s[head - 1])) head--;
        if (char.IsLowSurrogate(s[tail])) tail++;
        return s[..head] + "…" + s[tail..];
    }

    /// <summary>Kod w linii: płot dłuższy niż najdłuższy ciąg odwrotnych apostrofów w nazwie, w tabeli także <c>|</c> z ukośnikiem.</summary>
    public static string Code(string text, bool table = false)
    {
        int run = LongestRun(text);
        var fence = new string('`', run + 1);
        // Spacja przy apostrofie albo spacji na brzegu: Markdown zdejmuje po jednej z każdej strony.
        bool pad = text.Length > 0 && (text[0] is '`' or ' ' || text[^1] is '`' or ' ');
        if (table) text = text.Replace("|", "\\|");
        return pad ? $"{fence} {text} {fence}" : fence + text + fence;
    }

    public static int LongestRun(string text)
    {
        int best = 0, cur = 0;
        foreach (var c in text)
        {
            cur = c == '`' ? cur + 1 : 0;
            if (cur > best) best = cur;
        }
        return best;
    }

    // Nazwy folderów i plików na dysku, które nic nie mówią o użytkowniku.
    static readonly HashSet<string> Known = BuildKnown();

    /// <summary>Nazwa folderu albo pliku, która nic nie mówi o użytkowniku (foldery systemowe, znane programy).</summary>
    internal static bool IsKnown(string name) => Known.Contains(name);

    static HashSet<string> BuildKnown()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Rozdzielone znakiem |.
        const string names =
            // system
            "C:|D:|E:|F:|G:|bin|boot|dev|etc|home|lib|lib64|media|mnt|opt|proc|root|run|sbin|srv|sys|tmp|temp|usr|var|local|share|state|log|logs|spool|crash|coredump|journal|cache|caches|" +
            "Windows|WinSxS|System32|SysWOW64|Program Files|Program Files (x86)|ProgramData|Users|Public|Default|AppData|Roaming|LocalLow|Packages|Microsoft|Installer|SoftwareDistribution|Download|INetCache|" + // i18n: bez tłumaczenia
            "pagefile.sys|hiberfil.sys|swapfile.sys|swapfile|MEMORY.DMP|CACHEDIR.TAG|" +
            // foldery użytkownika
            "Downloads|Documents|Desktop|Pictures|Music|Videos|Templates|Movies|Photos|Projects|Screenshots|Camera|DCIM|Library|Applications|" +
            "Pobrane|Dokumenty|Pulpit|Obrazy|Muzyka|Wideo|Filmy|Zdjęcia|Szablony|Publiczny|Projekty|Zrzuty ekranu|Chmura|Serwery|" + // i18n: bez tłumaczenia
            ".cache|.config|.local|.var|app|data|files|info|expunged|old|new|backup|backups|kopia|kopie|archive|archives|archiwum|src|docs|tests|test|assets|images|models|blobs|" +
            // kosze i kopie
            "Trash|.Trash|$Recycle.Bin|RECYCLER|.explorer3000-kosz|.explorer3000-wersje|.snapshots|timeshift|Windows.old|WindowsImageBackup|FileHistory|snapshots|snapshot|index|keys|locks|" + // i18n: bez tłumaczenia
            // programowanie
            "node_modules|.pnpm-store|.pnpm|pnpm|store|.npm|_cacache|npm-cache|.yarn|berry|.nuget|NuGet|packages|v3-cache|http-cache|.cargo|registry|git|.git|objects|pack|lfs|.rustup|toolchains|.gradle|wrapper|dists|" +
            ".m2|repository|go|pkg|mod|.bun|install|pkgs|envs|miniconda3|anaconda3|miniforge3|conda|.venv|venv|site-packages|target|debug|release|obj|out|.vscode|.vscode-server|extensions|.idea|.dotnet|.android|avd|Sdk|sdk|.pyenv|.nvm|versions|" +
            // programy
            "Steam|steamapps|common|compatdata|shadercache|workshop|lutris|heroic|bottles|.wine|drive_c|flatpak|flatpaks|snap|snapd|docker|overlay2|volumes|containerd|containers|storage|overlay|podman|libvirt|qemu|VirtualBox VMs|machines|" +
            "discord|Slack|spotify|Signal|TelegramDesktop|Telegram Desktop|Code|Code - OSS|VSCodium|Cursor|User|workspaceStorage|globalStorage|Service Worker|JetBrains|Toolbox|obsidian|thunderbird|.thunderbird|Nextcloud|Dropbox|OneDrive|" +
            "ollama|.ollama|.lmstudio|LM Studio|huggingface|hub|baloo|akonadi|thumbnails|fontconfig|mesa_shader_cache|nvidia|GLCache|plasmashell|appstream|Explorer3000|.claude|claude|User Data|Profiles|WSL|wsl|ext4.vhdx|systemd|pacman|sync|PackageKit"; // i18n: bez tłumaczenia
        foreach (var n in names.Split('|')) set.Add(n);
        set.UnionWith(DiskPatterns.Browsers);
        set.UnionWith(DiskPatterns.PackageCaches.Keys);
        set.UnionWith(DiskPatterns.CacheNames);
        set.UnionWith(DiskPatterns.JsBuild);
        set.UnionWith(DiskPatterns.PythonCaches);
        return set;
    }
}
