using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Explorer3000.Services;

public enum DiskRowKind { Folder, FileGroup, File }

/// <summary>
/// Wiersz drzewa zajętości w płaskiej liście (wcięcie zamiast zagnieżdżonych kontrolek, więc lista z wirtualizacją
/// znosi setki tysięcy plików). Folder, zbiorczy wiersz „[n plików]” albo pojedynczy plik.
/// </summary>
public sealed class DiskRow : INotifyPropertyChanged
{
    /// <summary>Długość paska udziału w pikselach (pełny pasek = 100% folderu nadrzędnego).</summary>
    public const double BarLength = 80;
    const double IndentStep = 18;

    internal DiskRow(DiskRowKind kind, DiskNode node, DiskFile? file)
    {
        Kind = kind;
        Node = node;
        File = file;
    }

    public DiskRowKind Kind { get; }
    /// <summary>Folder wiersza; dla „[n plików]” i pliku: folder, w którym leżą pliki.</summary>
    public DiskNode Node { get; }
    public DiskFile? File { get; }
    public int Depth { get; internal set; }
    public bool IsExpanded { get; internal set; }
    internal bool IsViewRoot { get; set; }

    public bool IsFolder => Kind == DiskRowKind.Folder;
    public bool IsGroup => Kind == DiskRowKind.FileGroup;
    public bool IsFile => Kind == DiskRowKind.File;

    /// <summary>Ścieżka do akcji (dla „[n plików]”: folder).</summary>
    public string FullPath => File?.FullPath ?? Node.FullPath;

    public bool CanExpand => Kind switch
    {
        DiskRowKind.Folder => !Node.IsListed || Node.Children.Count > 0 || Node.FileList.Count > 0,
        DiskRowKind.FileGroup => Node.FileList.Count > 0,
        _ => false,
    };

    public string Glyph => CanExpand ? (IsExpanded ? "▾" : "▸") : "";
    public double Indent => Depth * IndentStep;

    public string Name => Kind switch
    {
        DiskRowKind.Folder => IsViewRoot ? Node.FullPath : Node.Name,
        DiskRowKind.FileGroup => $"[{Node.FileList.Count:N0} {Pl(Node.FileList.Count, "plik", "pliki", "plików")}]",
        _ => File!.Name,
    };

    public long Size => Kind switch
    {
        DiskRowKind.Folder => Node.Size,
        DiskRowKind.FileGroup => Node.FilesSize,
        _ => File!.Size,
    };

    public long Allocated => Kind switch
    {
        DiskRowKind.Folder => Node.Allocated,
        DiskRowKind.FileGroup => Node.FilesAllocated,
        _ => File!.Allocated,
    };

    /// <summary>Udział w folderze nadrzędnym (0..1).</summary>
    public double Share
    {
        get
        {
            long parent = Kind switch
            {
                DiskRowKind.Folder => IsViewRoot || Node.Parent == null ? Node.Size : Node.Parent.Size,
                _ => Node.Size,
            };
            if (parent <= 0) return IsViewRoot ? 1 : 0;
            return Math.Clamp((double)Size / parent, 0, 1);
        }
    }

    public double BarWidth => Math.Round(Share * BarLength, 1);
    public string SizeText => Kind == DiskRowKind.Folder && !Node.IsListed && Size == 0 ? "…" : Fmt.Size(Size);
    public string AllocatedText => Kind == DiskRowKind.Folder && !Node.IsListed && Allocated == 0 ? "" : Fmt.Size(Allocated);

    public string FilesText => Kind switch
    {
        DiskRowKind.Folder => Node.IsListed || Node.Files > 0 ? Node.Files.ToString("N0") : "",
        DiskRowKind.FileGroup => Node.FileList.Count.ToString("N0"),
        _ => "",
    };

    public string FoldersText => Kind == DiskRowKind.Folder && (Node.IsListed || Node.Folders > 0) ? Node.Folders.ToString("N0") : "";
    public string PercentText => $"{Share * 100:0.0} %";

    public DateTime Modified => Kind switch
    {
        DiskRowKind.Folder => Node.LatestWrite,
        DiskRowKind.FileGroup => Node.FilesLatestWrite,
        _ => File!.Modified,
    };

    public string ModifiedText => Modified == default ? "" : Modified.ToString("dd.MM.yyyy HH:mm");

    /// <summary>Folder jeszcze w trakcie skanowania (wyszarzony).</summary>
    public bool IsPending => Kind == DiskRowKind.Folder && !Node.IsComplete;
    /// <summary>W folderze (albo pod nim) są foldery bez dostępu.</summary>
    public bool IsDenied => Kind == DiskRowKind.Folder && Node.DeniedInside > 0;

    public string Tip => Kind switch
    {
        DiskRowKind.Folder when Node.AccessDenied => $"{Node.FullPath}\nBrak dostępu do zawartości folderu",
        DiskRowKind.Folder when Node.DeniedInside > 0 => $"{Node.FullPath}\nBrak dostępu: {Node.DeniedInside:N0} {Pl(Node.DeniedInside, "folder", "foldery", "folderów")} w środku",
        DiskRowKind.FileGroup => $"Pliki leżące bezpośrednio w {Node.FullPath}",
        _ => FullPath,
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Odświeża wszystkie kolumny (pusta nazwa właściwości = wszystkie).</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    public static string Pl(int n, string one, string few, string many)
    {
        if (n == 1) return one;
        int last = n % 10, lastTwo = n % 100;
        return last is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? few : many;
    }
}

/// <summary>Lista wierszy z hurtową podmianą (jedno zdarzenie Reset zamiast tysięcy Add).</summary>
public sealed class DiskRowCollection : ObservableCollection<DiskRow>
{
    public void ReplaceAll(IReadOnlyList<DiskRow> rows)
    {
        Items.Clear();
        foreach (var r in rows) Items.Add(r);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>
/// Stan widoku drzewa zajętości wspólny dla Windows i Linuxa: rozwinięte foldery, bieżący korzeń widoku
/// (dwuklik zagłębia się bez ponownego skanowania), spłaszczenie do listy wierszy z dziećmi od największego.
/// Wiersze są trwałe (ten sam obiekt dla tego samego folderu), więc zaznaczenie przeżywa odświeżenia.
/// Wołać tylko z wątku UI.
/// </summary>
public sealed class DiskUsageTree
{
    readonly Dictionary<DiskNode, DiskRow> _folderRows = new();
    readonly Dictionary<DiskNode, DiskRow> _groupRows = new();
    readonly Dictionary<DiskFile, DiskRow> _fileRows = new();
    // Rozwinięcie po ścieżce, nie po obiekcie: po ponownym skanowaniu gałęzi foldery wracają rozwinięte.
    readonly HashSet<string> _expanded = new(PathUtil.Comparer);
    readonly HashSet<string> _expandedGroups = new(PathUtil.Comparer);
    readonly Dictionary<DiskNode, (IReadOnlyList<DiskFile> Source, DiskFile[] Sorted)> _sortedFiles = new();

    public DiskUsageTree(DiskNode root)
    {
        ScanRoot = root;
        ViewRoot = root;
        _expanded.Add(root.FullPath);
        Update();
    }

    public DiskRowCollection Rows { get; } = new();
    public DiskNode ScanRoot { get; }
    public DiskNode ViewRoot { get; private set; }

    /// <summary>Foldery od korzenia skanowania do korzenia widoku (ścieżka nad drzewem).</summary>
    public IReadOnlyList<DiskNode> Breadcrumb
    {
        get
        {
            var list = new List<DiskNode>();
            for (var n = ViewRoot; n != null; n = n.Parent)
            {
                list.Add(n);
                if (ReferenceEquals(n, ScanRoot)) break;
            }
            list.Reverse();
            return list;
        }
    }

    public void SetViewRoot(DiskNode node)
    {
        if (!IsInside(node, ScanRoot)) node = ScanRoot;
        ViewRoot = node;
        _expanded.Add(node.FullPath);
        Update();
    }

    /// <summary>Korzeń widoku o poziom wyżej (Backspace). False, gdy już jest korzeniem skanowania.</summary>
    public bool ViewUp()
    {
        if (ReferenceEquals(ViewRoot, ScanRoot) || ViewRoot.Parent == null) return false;
        _expanded.Add(ViewRoot.FullPath); // folder, z którego wychodzimy, zostaje rozwinięty
        ViewRoot = ViewRoot.Parent;
        _expanded.Add(ViewRoot.FullPath);
        Update();
        return true;
    }

    public void Toggle(DiskRow row)
    {
        if (row.IsExpanded) Collapse(row);
        else Expand(row);
    }

    public bool Expand(DiskRow row)
    {
        if (!row.CanExpand || row.IsExpanded) return false;
        if (row.IsFolder) _expanded.Add(row.Node.FullPath);
        else if (row.IsGroup) _expandedGroups.Add(row.Node.FullPath);
        else return false;
        Update();
        return true;
    }

    public bool Collapse(DiskRow row)
    {
        if (!row.IsExpanded) return false;
        if (row.IsFolder) _expanded.Remove(row.Node.FullPath);
        else if (row.IsGroup) _expandedGroups.Remove(row.Node.FullPath);
        Update();
        return true;
    }

    /// <summary>Wiersz nadrzędny w widoku (strzałka w lewo na zwiniętym wierszu).</summary>
    public DiskRow? ParentRow(DiskRow row)
    {
        DiskRow? r = row.Kind switch
        {
            DiskRowKind.Folder => row.IsViewRoot || row.Node.Parent == null ? null : _folderRows.GetValueOrDefault(row.Node.Parent),
            DiskRowKind.FileGroup => _folderRows.GetValueOrDefault(row.Node),
            _ => _groupRows.GetValueOrDefault(row.Node),
        };
        return r != null && Rows.Contains(r) ? r : null;
    }

    /// <summary>Rozwija drogę do folderu (w obrębie korzenia widoku) i zwraca jego wiersz.</summary>
    public DiskRow? Reveal(DiskNode node)
    {
        if (!IsInside(node, ScanRoot)) return null;
        if (!IsInside(node, ViewRoot)) ViewRoot = ScanRoot;
        for (var n = node.Parent; n != null; n = n.Parent)
        {
            _expanded.Add(n.FullPath);
            if (ReferenceEquals(n, ViewRoot)) break;
        }
        Update();
        return _folderRows.GetValueOrDefault(node);
    }

    /// <summary>Rozwija drogę do pliku (z grupą „[n plików]”) i zwraca jego wiersz.</summary>
    public DiskRow? Reveal(DiskFile file)
    {
        if (Reveal(file.Folder) == null) return null;
        _expanded.Add(file.Folder.FullPath);
        _expandedGroups.Add(file.Folder.FullPath);
        Update();
        return _fileRows.GetValueOrDefault(file);
    }

    public static bool IsInside(DiskNode node, DiskNode ancestor)
    {
        for (var n = node; n != null; n = n.Parent)
            if (ReferenceEquals(n, ancestor)) return true;
        return false;
    }

    /// <summary>
    /// Przelicza listę: kolejność według aktualnych rozmiarów, nowe i zniknięte foldery, a potem odświeża wartości.
    /// Małe zmiany idą jako przesunięcia/wstawienia (zaznaczenie i przewinięcie zostają), duże jako jeden Reset.
    /// </summary>
    public void Update()
    {
        if (!IsInside(ViewRoot, ScanRoot)) ViewRoot = ScanRoot; // korzeń widoku usunięty albo przeskanowany od nowa
        var target = new List<DiskRow>(Math.Max(16, Rows.Count));
        Flatten(ViewRoot, 0, target, isViewRoot: true);
        Sync(target);
        foreach (var r in Rows) r.Refresh();
    }

    void Flatten(DiskNode node, int depth, List<DiskRow> target, bool isViewRoot)
    {
        var row = Row(_folderRows, node, DiskRowKind.Folder, null);
        row.Depth = depth;
        row.IsViewRoot = isViewRoot;
        bool open = _expanded.Contains(node.FullPath) && row.CanExpand;
        row.IsExpanded = open;
        target.Add(row);
        if (!open) return;

        var children = node.Children;
        var files = node.FileList;
        long filesSize = node.FilesSize;
        // Dzieci i grupa plików razem, od największego (przy remisie po nazwie, żeby kolejność nie skakała).
        var items = new List<(long Size, string Name, DiskNode? Child)>(children.Count + 1);
        foreach (var c in children) items.Add((c.Size, c.Name, c));
        if (files.Count > 0) items.Add((filesSize, "", null));
        items.Sort((a, b) =>
        {
            int r = b.Size.CompareTo(a.Size);
            return r != 0 ? r : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        });

        foreach (var it in items)
        {
            if (it.Child != null)
            {
                Flatten(it.Child, depth + 1, target, isViewRoot: false);
                continue;
            }
            var group = Row(_groupRows, node, DiskRowKind.FileGroup, null);
            group.Depth = depth + 1;
            bool groupOpen = _expandedGroups.Contains(node.FullPath);
            group.IsExpanded = groupOpen;
            target.Add(group);
            if (!groupOpen) continue;
            foreach (var f in SortedFiles(node))
            {
                if (!_fileRows.TryGetValue(f, out var fr))
                    _fileRows[f] = fr = new DiskRow(DiskRowKind.File, node, f);
                fr.Depth = depth + 2;
                target.Add(fr);
            }
        }
    }

    DiskFile[] SortedFiles(DiskNode node)
    {
        var src = node.FileList;
        if (_sortedFiles.TryGetValue(node, out var cached) && ReferenceEquals(cached.Source, src)) return cached.Sorted;
        var sorted = src.OrderByDescending(f => f.Size).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _sortedFiles[node] = (src, sorted);
        return sorted;
    }

    static DiskRow Row(Dictionary<DiskNode, DiskRow> map, DiskNode node, DiskRowKind kind, DiskFile? file)
    {
        if (!map.TryGetValue(node, out var row)) map[node] = row = new DiskRow(kind, node, file);
        return row;
    }

    void Sync(List<DiskRow> target)
    {
        if (target.Count == Rows.Count)
        {
            bool same = true;
            for (int i = 0; i < target.Count && same; i++) same = ReferenceEquals(target[i], Rows[i]);
            if (same) return;
        }

        // Duże zmiany (rozwinięcie folderu z tysiącami pozycji, zmiana korzenia widoku): jeden Reset.
        var targetSet = new HashSet<DiskRow>(target);
        int removed = Rows.Count(r => !targetSet.Contains(r));
        int added = target.Count - (Rows.Count - removed);
        if (Rows.Count == 0 || target.Count > 4000 || removed + added > 300)
        {
            Rows.ReplaceAll(target);
            return;
        }

        for (int i = Rows.Count - 1; i >= 0; i--)
            if (!targetSet.Contains(Rows[i])) Rows.RemoveAt(i);
        for (int i = 0; i < target.Count; i++)
        {
            if (i < Rows.Count && ReferenceEquals(Rows[i], target[i])) continue;
            int j = -1;
            for (int k = i + 1; k < Rows.Count; k++)
                if (ReferenceEquals(Rows[k], target[i])) { j = k; break; }
            // Przesunięcie jako usuń + wstaw: zdarzenie Move nie każda lista obsługuje (DataGrid w Avalonii).
            if (j >= 0) Rows.RemoveAt(j);
            Rows.Insert(i, target[i]);
        }
    }

    /// <summary>Zapomina wiersze usuniętych elementów (po „Usuń do Kosza”).</summary>
    public void Forget(DiskNode node)
    {
        foreach (var n in DiskUsageScanner.Walk(node))
        {
            _folderRows.Remove(n);
            _groupRows.Remove(n);
            _expanded.Remove(n.FullPath);
            _expandedGroups.Remove(n.FullPath);
            _sortedFiles.Remove(n);
            foreach (var f in n.FileList) _fileRows.Remove(f);
        }
    }

    public void Forget(DiskFile file) => _fileRows.Remove(file);

    /// <summary>
    /// Przed ponownym skanowaniem gałęzi: zapomina wiersze jej zawartości (rozwinięcia po ścieżkach zostają)
    /// i przenosi korzeń widoku na tę gałąź, jeśli był głębiej.
    /// </summary>
    public void ForgetContents(DiskNode node)
    {
        foreach (var c in node.Children)
            foreach (var n in DiskUsageScanner.Walk(c))
            {
                _folderRows.Remove(n);
                _groupRows.Remove(n);
                _sortedFiles.Remove(n);
                foreach (var f in n.FileList) _fileRows.Remove(f);
            }
        foreach (var f in node.FileList) _fileRows.Remove(f);
        _sortedFiles.Remove(node);
        if (!ReferenceEquals(ViewRoot, node) && IsInside(ViewRoot, node)) ViewRoot = node;
    }
}
