using System.ComponentModel;
using System.IO;
using Explorer3000.Services;

namespace Explorer3000.Models;

public sealed class FileItem : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public DateTime Modified { get; init; }
    public DateTime Created { get; init; }
    public FileAttributes Attributes { get; init; }
    public long? Size { get; init; }
    /// <summary>Uprawnienia przy wczytaniu listy (tylko Linux, pliki lokalne): po ich zmianie lista się przerysowuje.</summary>
    public UnixFileMode? Mode { get; init; }

    /// <summary>Pozycja w widoku "Ten komputer".</summary>
    public bool IsDrive { get; init; }
    public double DriveUsage { get; init; }
    public string DriveSpaceText { get; init; } = "";

    /// <summary>Ustawienie „Pokaż rozszerzenia” (menu Widok), wspólne dla wszystkich paneli.</summary>
    public static bool ShowExtensions { get; set; } = true;

    /// <summary>Nazwa na liście: bez rozszerzenia, gdy rozszerzenia są schowane (pliki „.bashrc” zostają w całości).</summary>
    public string DisplayName
    {
        get
        {
            var stem = ShowExtensions || IsDirectory || IsDrive ? "" : System.IO.Path.GetFileNameWithoutExtension(Name);
            return PathUtil.Printable(stem.Length > 0 ? stem : Name);
        }
    }

    /// <summary>Ukryty (atrybut Windows albo nazwa od kropki na Linuksie) - widoczny tylko z „Pokaż ukryte”, wyszarzony.</summary>
    public bool IsHidden => !IsDrive && ((Attributes & FileAttributes.Hidden) != 0 || (Name.Length > 1 && Name[0] == '.'));

    /// <summary>Czy element pokazać na liście. Chronione pliki systemowe Windows (ukryte i systemowe) zawsze są schowane, jak w Eksploratorze.</summary>
    public static bool Visible(FileAttributes attributes, string name, bool showHidden)
    {
        bool hidden = (attributes & FileAttributes.Hidden) != 0;
        bool system = (attributes & FileAttributes.System) != 0;
        if (hidden && system) return false;
        if (showHidden) return true;
        return !hidden && !system && !(name.Length > 1 && name[0] == '.' && !OperatingSystem.IsWindows());
    }

    /// <summary>Element kosza: miejsce, z którego go usunięto (<see cref="FullPath"/> to plik w koszu).</summary>
    public string? OriginalPath { get; init; }

    /// <summary>Folder, w którym leży element (kolumna w wynikach wyszukiwania; w koszu - miejsce przed usunięciem).</summary>
    public string ParentFolder => System.IO.Path.GetDirectoryName(OriginalPath ?? FullPath) ?? "";

    /// <summary><see cref="ParentFolder"/> z katalogiem domowym skróconym do „~” (jak w pasku adresu) - widać koniec ścieżki.</summary>
    public string ParentFolderText
    {
        get
        {
            var folder = ParentFolder;
            if (OperatingSystem.IsWindows()) return folder;
            var home = KnownPaths.Profile.TrimEnd('/');
            return home.Length > 1 && (folder == home || folder.StartsWith(home + "/", StringComparison.Ordinal)) ? "~" + folder[home.Length..] : folder;
        }
    }

    /// <summary>Szukanie w treści: „numer linii: fragment” pierwszego trafienia (kolumna „Trafienie”).</summary>
    public string? Match { get; set; }

    /// <summary>Ikona w formacie frameworka UI (ImageSource w WPF, IImage w Avalonii).</summary>
    public object? Icon { get; set; }
    public string TypeName { get; set; } = "";

    AnalysisResult? _a;

    /// <summary>Wynik analizy (widok analityka). Podmieniany w całości, co odświeża kolumny.</summary>
    public AnalysisResult? A
    {
        get => _a;
        set
        {
            if (ReferenceEquals(_a, value)) return;
            _a = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(A)));
        }
    }

    bool _isCut, _isDropTarget, _isRenaming;
    GitState? _git;

    /// <summary>Trwa zmiana nazwy w miejscu - napis w wierszu jest schowany pod polem edycji.</summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        set
        {
            if (_isRenaming == value) return;
            _isRenaming = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRenaming)));
        }
    }

    LabelInfo? _labels;

    /// <summary>Etykiety i komentarz z atrybutów pliku (Linux); null = jeszcze nie czytane.</summary>
    public LabelInfo? Labels
    {
        get => _labels;
        set
        {
            if (Equals(_labels, value)) return;
            _labels = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Labels)));
        }
    }

    /// <summary>Stan w repozytorium gita (znacznik przy nazwie); null = bez zmian albo poza repozytorium.</summary>
    public GitState? Git
    {
        get => _git;
        set
        {
            if (_git == value) return;
            _git = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Git)));
        }
    }

    /// <summary>Wycięty (Ctrl+X) i czeka na wklejenie - wyszarzony jak w Explorerze.</summary>
    public bool IsCut
    {
        get => _isCut;
        set
        {
            if (_isCut == value) return;
            _isCut = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCut)));
        }
    }

    /// <summary>Folder, na który właśnie upuszczono by przeciągane pliki - podświetlony.</summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set
        {
            if (_isDropTarget == value) return;
            _isDropTarget = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDropTarget)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ModifiedText => Modified == default ? "" : Modified.ToString("dd.MM.yyyy HH:mm");
    public string CreatedText => Created == default || IsDrive ? "" : Created.ToString("dd.MM.yyyy HH:mm");
    public string SizeText => IsDrive ? DriveSpaceText
        : Size is long s ? Fmt.Size(s)
        : FolderSize is long f ? Fmt.Size(f)
        : SizePending ? "…" : "";

    long? _folderSize;
    bool _sizePending;

    /// <summary>Policzony rozmiar folderu (Widok → Rozmiary folderów); null, gdy nie liczony.</summary>
    public long? FolderSize
    {
        get => _folderSize;
        set
        {
            if (_folderSize == value) return;
            _folderSize = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FolderSize)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        }
    }

    /// <summary>Rozmiar folderu czeka w kolejce albo jest liczony („…” w kolumnie).</summary>
    public bool SizePending
    {
        get => _sizePending;
        set
        {
            if (_sizePending == value) return;
            _sizePending = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        }
    }

    public string AttributesText
    {
        get
        {
            if (IsDrive) return "";
            var a = Attributes;
            return string.Concat(
                a.HasFlag(FileAttributes.ReadOnly) ? "R" : "",
                a.HasFlag(FileAttributes.Hidden) ? "H" : "",
                a.HasFlag(FileAttributes.System) ? "S" : "",
                a.HasFlag(FileAttributes.Archive) ? "A" : "",
                a.HasFlag(FileAttributes.ReparsePoint) ? "L" : "",
                a.HasFlag(FileAttributes.Encrypted) ? "E" : "",
                a.HasFlag(FileAttributes.Compressed) ? "C" : "");
        }
    }

    public static readonly HashSet<string> AnalystKeys = new()
    {
        "Sha256", "Sha1", "Md5", "Signature", "Motw", "Ads", "Company", "Version", "OrigName", "Entropy",
    };

    /// <summary>
    /// Foldery zawsze nad plikami. Potem wybrana kolumna, a przy remisie nazwa
    /// (sortowanie "naturalne" jak w Explorerze: plik2 przed plik10).
    /// Puste wartości analizy zawsze na końcu.
    /// </summary>
    public static int Compare(FileItem a, FileItem b, string key, bool descending)
    {
        if (a.IsDirectory != b.IsDirectory)
            return a.IsDirectory ? -1 : 1;

        int r;
        if (AnalystKeys.Contains(key))
        {
            var (va, vb) = (a.AnalystValue(key), b.AnalystValue(key));
            bool ea = va == null, eb = vb == null;
            if (ea != eb) return ea ? 1 : -1; // brak wartości na koniec niezależnie od kierunku
            r = ea ? 0 : va!.CompareTo(vb);
        }
        else
        {
            r = key switch
            {
                "Modified" => a.Modified.CompareTo(b.Modified),
                "Created" => a.Created.CompareTo(b.Created),
                "Size" => (a.Size ?? a.FolderSize ?? -1).CompareTo(b.Size ?? b.FolderSize ?? -1),
                "Type" => CompareType(a, b),
                "Attributes" => string.CompareOrdinal(a.AttributesText, b.AttributesText),
                "Folder" => string.Compare(a.ParentFolder, b.ParentFolder, PathUtil.Cmp),
                "Match" => string.Compare(a.Match, b.Match, StringComparison.CurrentCultureIgnoreCase),
                _ => NaturalComparer.Compare(a.Name, b.Name),
            };
        }
        if (descending) r = -r;
        if (r == 0 && key != "Name")
            r = NaturalComparer.Compare(a.Name, b.Name);
        return r;
    }

    /// <summary>
    /// Typ: archiwa (zip, tar.gz, 7z, rar… - system nazywa je różnie) razem jako „Archiwum”, wewnątrz po nazwie typu.
    /// </summary>
    static int CompareType(FileItem a, FileItem b)
    {
        bool aa = !a.IsDirectory && FileKinds.IsArchive(a.Name), ab = !b.IsDirectory && FileKinds.IsArchive(b.Name);
        string ga = aa ? L.T("Archiwum") : a.TypeName ?? "", gb = ab ? L.T("Archiwum") : b.TypeName ?? "";
        int r = string.Compare(ga, gb, StringComparison.CurrentCultureIgnoreCase);
        return r != 0 || !(aa && ab) ? r : string.Compare(a.TypeName, b.TypeName, StringComparison.CurrentCultureIgnoreCase);
    }

    IComparable? AnalystValue(string key)
    {
        var x = A;
        if (x == null) return null;
        static IComparable? S(string? s) => string.IsNullOrEmpty(s) ? null : s.ToLowerInvariant();
        return key switch
        {
            "Sha256" => x.Hash == HashState.Done ? S(x.Sha256) : null,
            "Sha1" => x.Hash == HashState.Done ? S(x.Sha1) : null,
            "Md5" => x.Hash == HashState.Done ? S(x.Md5) : null,
            "Entropy" => x.Entropy,
            "Signature" => x.SignatureDone ? S(x.SignatureStatus) : null,
            "Motw" => S(x.MotwText),
            "Ads" => x.AdsCount > 0 ? x.AdsCount : null,
            "Company" => S(x.Company),
            "Version" => S(x.Version),
            "OrigName" => S(x.OrigName),
            _ => null,
        };
    }
}
