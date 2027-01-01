namespace Explorer3000.Services;

/// <summary>Grupa pliku w Porządkach. Każdy plik jest w dokładnie jednej. Wartości zapisuje plan: nowe dopisuj na końcu.</summary>
public enum TidyGroup { Same, Junk, Media, Documents, Large, Other, SameHere, OldVideos }

/// <summary>SHA-256 bez napisu: przy setkach tysięcy plików cztery liczby zajmują pięć razy mniej.</summary>
public readonly record struct Sum256(ulong A, ulong B, ulong C, ulong D)
{
    public static Sum256? Parse(string hex)
    {
        if (hex.Length != 64) return null;
        Span<ulong> parts = stackalloc ulong[4];
        for (int i = 0; i < 4; i++)
            if (!ulong.TryParse(hex.AsSpan(i * 16, 16), System.Globalization.NumberStyles.AllowHexSpecifier, null, out parts[i])) return null;
        return new Sum256(parts[0], parts[1], parts[2], parts[3]);
    }

    public override string ToString() => $"{A:x16}{B:x16}{C:x16}{D:x16}";
}

/// <summary>Folder z porządkowanego miejsca: grupa każdego jego pliku i sumy razem z podfolderami.</summary>
public sealed class TidyFolder
{
    internal static readonly int GroupCount = Enum.GetValues<TidyGroup>().Length;

    internal TidyFolder(DiskNode node)
    {
        Node = node;
        Groups = new TidyGroup[node.FileList.Count];
    }

    public DiskNode Node { get; }
    /// <summary>Grupa pliku o tym samym numerze co w <see cref="DiskNode.FileList"/>.</summary>
    internal TidyGroup[] Groups { get; }
    internal Sum256?[]? Sums { get; set; }
    internal int[] Counts { get; } = new int[GroupCount];
    internal long[] Sizes { get; } = new long[GroupCount];
    /// <summary>Podfoldery, w których jest choć jeden plik.</summary>
    internal List<TidyFolder> Children { get; } = new();

    public int Count(TidyGroup g) => Counts[(int)g];
    public long Size(TidyGroup g) => Sizes[(int)g];
    /// <summary>Wszystko w tym folderze i pod nim należy do jednej grupy.</summary>
    internal bool IsWhole(TidyGroup g) => Counts[(int)g] == Counts.Sum();
}

/// <summary>Jeden plik z porządkowanego miejsca.</summary>
public readonly record struct TidyFile(TidyFolder Folder, int Index)
{
    public DiskFile File => Folder.Node.FileList[Index];
    public string Path => File.FullPath;
    public TidyGroup Group => Folder.Groups[Index];
    public Sum256? Sum => Folder.Sums?[Index];
}

/// <summary>
/// Wynik przeglądu: drzewo porządkowanego folderu, w którym każdy plik ma grupę, a przy plikach z kopią wiadomo, gdzie
/// ona leży. Dane tylko do odczytu, można ich używać z kilku wątków.
/// </summary>
public sealed class TidyIndex
{
    readonly Dictionary<Sum256, TidyCopies> _copies;
    readonly Dictionary<DiskNode, string> _notes;
    readonly Dictionary<DiskNode, TidyFolder> _folders;

    internal TidyIndex(TidyRequest request, DiskUsageScanner scanner, Dictionary<DiskNode, TidyFolder> folders, Dictionary<Sum256, TidyCopies> copies,
        Dictionary<DiskNode, string> notes)
    {
        Request = request;
        _folders = folders;
        _copies = copies;
        _notes = notes;
        Root = folders[scanner.Root];
        Denied = scanner.Root.DeniedInside;
    }

    /// <summary>Kolejność w oknie i w raporcie: najpierw to, co można odzyskać, potem to, czego nie warto stracić.</summary>
    public static readonly IReadOnlyList<TidyGroup> Order =
        [TidyGroup.Same, TidyGroup.SameHere, TidyGroup.Junk, TidyGroup.OldVideos, TidyGroup.Large, TidyGroup.Media, TidyGroup.Documents, TidyGroup.Other];

    public TidyRequest Request { get; }
    public TidyFolder Root { get; }
    /// <summary>Od czego liczony jest wiek plików.</summary>
    public LastUse Use { get; internal init; } = new(new AccessTimeInfo(false, ""));
    /// <summary>Wszystkie porównywane miejsca leżą na innych dyskach niż porządkowany folder.</summary>
    public bool OtherDisk { get; internal init; }
    /// <summary>Foldery, których nie dało się przeczytać.</summary>
    public int Denied { get; }
    /// <summary>Pliki, których nie dało się przeczytać do porównania: traktowane tak, jakby nie miały kopii.</summary>
    public int Unreadable { get; internal init; }
    /// <summary>Ile sum wzięto z gotowych list i poprzednich przeglądów, a ile policzono teraz.</summary>
    public int KnownSums { get; internal init; }
    public int ComputedSums { get; internal init; }
    /// <summary>Gotowe listy, których wpisy nie pasowały do żadnego przeglądanego folderu.</summary>
    public IReadOnlyList<string> UnusedLists { get; internal init; } = [];

    /// <summary>Kopie pliku: najpierw te w porównywanych miejscach, potem w samym porządkowanym folderze (bez niego).</summary>
    public IReadOnlyList<string> CopiesOf(TidyFile file)
    {
        if (file.Sum is not { } sum || !_copies.TryGetValue(sum, out var found)) return [];
        return [.. found.Places.Select(p => p.Path), .. found.Here.Where(h => h != file).Select(h => h.Path)];
    }

    internal TidyCopies? FindCopies(TidyFile file) => file.Sum is { } sum ? _copies.GetValueOrDefault(sum) : null;

    /// <summary>Co to jest, przy rozpoznanych śmieciach, np. „system Windows”.</summary>
    public string? NoteOf(DiskNode node)
    {
        for (var n = node; n != null; n = n.Parent)
            if (_notes.TryGetValue(n, out var note)) return note;
        return null;
    }

    /// <summary>Rozpoznane śmieci według opisu, od największych. Luźne pliki (miniatury, niedokończone pobrania) mają opis null.</summary>
    public IReadOnlyList<(string? Note, int Files, long Size)> JunkByNote()
    {
        var sums = new Dictionary<string, (int Files, long Size)>();
        var stack = new Stack<TidyFolder>();
        stack.Push(Root);
        while (stack.TryPop(out var f))
        {
            if (f.Count(TidyGroup.Junk) == 0) continue;
            if (_notes.TryGetValue(f.Node, out var note)) Add(note, f.Count(TidyGroup.Junk), f.Size(TidyGroup.Junk));
            else
            {
                for (int i = 0; i < f.Groups.Length; i++)
                    if (f.Groups[i] == TidyGroup.Junk) Add(TidyJunk.NoteOf(f.Node.FileList[i]) ?? "", 1, f.Node.FileList[i].Size);
                foreach (var c in f.Children) stack.Push(c);
            }
        }
        return sums.OrderByDescending(s => s.Value.Size).ThenBy(s => s.Key, StringComparer.Ordinal).Select(s => (s.Key.Length == 0 ? null : s.Key, s.Value.Files, s.Value.Size)).ToList();

        void Add(string note, int files, long size) => sums[note] = sums.TryGetValue(note, out var was) ? (was.Files + files, was.Size + size) : (files, size);
    }

    /// <summary>
    /// Gdzie leżą kopie plików z wiersza: foldery, od tego, w którym jest ich najwięcej. Ta sama ścieżka wewnątrz folderu
    /// liczy się razem, więc kopia całego folderu to jedno miejsce, a nie tyle, ile jest podfolderów.
    /// </summary>
    public IReadOnlyList<TidyCopyPlace> CopyPlaces(TidyRow row, CancellationToken ct = default)
    {
        if (row.Group is not (TidyGroup.Same or TidyGroup.SameHere)) return [];
        var files = row.File is { } only ? [only] : Files(row.Folder, row.Group);
        var top = row.Folder.Node.FullPath;
        var found = new Dictionary<string, int>(PathUtil.Comparer);
        var once = new HashSet<string>(PathUtil.Comparer);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (FindCopies(file) is not { } copies) continue;
            once.Clear();
            // Kopia tylko tutaj: pokazujemy tę, która zostaje w swojej grupie.
            foreach (var path in row.Group == TidyGroup.SameHere ? copies.Here.Take(1).Select(h => h.Path) : copies.Places.Select(p => p.Path))
            {
                var place = BaseOf(path, file.Path, top);
                if (once.Add(place)) found[place] = found.GetValueOrDefault(place) + 1;
            }
        }
        return found.OrderByDescending(p => p.Value).ThenBy(p => p.Key, PathUtil.Comparer).Select(p => new TidyCopyPlace(p.Key, p.Value)).ToList();
    }

    /// <summary>„/archiwum/2016/lato/a.jpg” dla pliku „lato/a.jpg” z folderu to „/archiwum/2016”.</summary>
    static string BaseOf(string copy, string file, string top)
    {
        var at = Path.GetDirectoryName(copy) ?? copy;
        if (!string.Equals(Path.GetFileName(copy), Path.GetFileName(file), StringComparison.Ordinal)) return at;
        for (var own = Path.GetDirectoryName(file); own is { Length: > 0 } && own.Length > top.Length; own = Path.GetDirectoryName(own))
        {
            if (Path.GetDirectoryName(at) is not { } above || !string.Equals(Path.GetFileName(at), Path.GetFileName(own), StringComparison.Ordinal)) break;
            at = above;
        }
        return at;
    }

    internal TidyFolder? FolderOf(DiskNode node) => _folders.GetValueOrDefault(node);

    /// <summary>Folder po ścieżce względnej (jak w decyzjach); null, gdy go już nie ma.</summary>
    internal TidyFolder? Find(string relative)
    {
        var at = Root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            if ((at = at.Children.FirstOrDefault(c => string.Equals(c.Node.Name, part, StringComparison.Ordinal))) == null) return null;
        return at;
    }

    internal string Relative(DiskNode node) => ReferenceEquals(node, Root.Node) ? "" : Path.GetRelativePath(Root.Node.FullPath, node.FullPath);

    /// <summary>Pliki z grupy w folderze i pod nim.</summary>
    public static IEnumerable<TidyFile> Files(TidyFolder folder, TidyGroup group)
    {
        var stack = new Stack<TidyFolder>();
        stack.Push(folder);
        while (stack.TryPop(out var f))
        {
            for (int i = 0; i < f.Groups.Length; i++)
                if (f.Groups[i] == group) yield return new TidyFile(f, i);
            foreach (var c in f.Children)
                if (c.Count(group) > 0) stack.Push(c);
        }
    }

    // ------------------------------------------------------------------ wiersze okna

    /// <summary>
    /// Zawartość folderu w jednej grupie: podfoldery i pliki, od największych. Podfoldery, w których jest tylko jeden
    /// następny podfolder, są sklejone w jeden wiersz („Users/jan/Pictures”).
    /// </summary>
    public List<TidyRow> Rows(TidyGroup group, TidyRow? parent = null)
    {
        var folder = parent?.Folder ?? Root;
        int depth = parent == null ? 0 : parent.Depth + 1;
        var rows = new List<TidyRow>();
        foreach (var child in folder.Children)
        {
            if (child.Count(group) == 0) continue;
            var shown = child;
            var name = child.Node.Name;
            while (shown.Children.Count(c => c.Count(group) > 0) == 1 && !shown.Groups.Contains(group))
            {
                shown = shown.Children.First(c => c.Count(group) > 0);
                name = Path.Join(name, shown.Node.Name);
            }
            rows.Add(new TidyRow(this, group, shown, -1, name, depth));
        }
        for (int i = 0; i < folder.Groups.Length; i++)
            if (folder.Groups[i] == group) rows.Add(new TidyRow(this, group, folder, i, folder.Node.FileList[i].Name, depth));
        rows.Sort((a, b) => b.Size.CompareTo(a.Size) is var c and not 0 ? c : PathUtil.Comparer.Compare(a.Name, b.Name));
        return rows;
    }

    public string Title(TidyGroup g) => g switch
    {
        TidyGroup.Same => OtherDisk ? L.T("Kopia jest na drugim dysku") : L.T("Kopia jest w innym miejscu"),
        TidyGroup.SameHere => L.T("Powtórki w tym folderze"),
        TidyGroup.OldVideos => Use.ByOpening ? L.T("Filmy nieotwierane od 3 lat") : L.T("Filmy niezmieniane od 3 lat"),
        TidyGroup.Junk => L.T("Śmieci po systemie i budowaniu"),
        TidyGroup.Media => L.T("Zdjęcia, filmy i muzyka"),
        TidyGroup.Documents => L.T("Dokumenty"),
        TidyGroup.Large => L.T("Duże i stare"),
        _ => L.T("Pozostałe"),
    };

    /// <summary>Jedno zdanie pod tytułem grupy.</summary>
    public string Hint(TidyGroup g) => g switch
    {
        TidyGroup.Same => L.T($"Każdy z tych plików ma identyczną kopię w miejscu, z którym porównujesz: {PlacesText()}."),
        TidyGroup.SameHere => L.T("Te pliki powtarzają się w porządkowanym folderze i nie ma ich nigdzie indziej. Po jednym egzemplarzu każdego zostaje w innej grupie po lewej."),
        TidyGroup.Junk => L.T("Rozpoznane po nazwie i zawartości folderu: system, programy, pamięć podręczna, wyniki budowania. Nie porównywano ich z innymi miejscami."),
        TidyGroup.OldVideos => Use.Basis + " " + OnlyHere(),
        TidyGroup.Large => (Use.ByOpening ? L.T("Co najmniej 100 MB i nieotwierane od 2 lat. ") : L.T("Co najmniej 100 MB i niezmieniane od 2 lat. ")) + OnlyHere(),
        _ => OnlyHere(),
    };

    string PlacesText() => string.Join(", ", Request.Places.Select(PathUtil.Printable));

    internal string OnlyHere() => Request.Places.Count > 0
        ? L.T("Nie ma ich w żadnym z porównywanych miejsc.")
        : L.T("Nie porównywano ich z innymi miejscami.");
}

/// <summary>Folder, w którym leżą kopie, i ile plików z wiersza ma tam swoją.</summary>
public sealed record TidyCopyPlace(string Path, int Files)
{
    public string Text => L.T($"{PathUtil.Printable(Path)} ({Files:N0} {L.Pl(Files, "plik", "pliki", "plików")})");
}

/// <summary>Wiersz okna: folder (z całą zawartością z tej grupy) albo jeden plik.</summary>
public sealed class TidyRow(TidyIndex index, TidyGroup group, TidyFolder folder, int file, string name, int depth)
{
    public TidyGroup Group => group;
    public TidyFolder Folder => folder;
    public int Depth => depth;
    public string Name => PathUtil.Printable(name);
    public bool IsFile => file >= 0;
    public TidyFile? File => IsFile ? new TidyFile(folder, file) : null;
    public int Files => IsFile ? 1 : folder.Count(group);
    public long Size => IsFile ? folder.Node.FileList[file].Size : folder.Size(group);
    public string FullPath => IsFile ? folder.Node.FileList[file].FullPath : folder.Node.FullPath;
    public DateTime Modified => IsFile ? folder.Node.FileList[file].Modified : default;
    public string? Note => group != TidyGroup.Junk ? null : index.NoteOf(folder.Node) ?? (IsFile ? TidyJunk.NoteOf(folder.Node.FileList[file]) : null);
    /// <summary>Ścieżka względna; folder kończy się separatorem (w decyzjach folder i plik to różne rzeczy).</summary>
    public string Key => IsFile ? Path.Join(index.Relative(folder.Node), folder.Node.FileList[file].Name) : index.Relative(folder.Node) + Path.DirectorySeparatorChar;
}

/// <summary>Plik o tej samej treści w miejscu, z którym porównujemy.</summary>
public sealed record TidyPlaceFile(string Path, long Size, long ModifiedTicks)
{
    /// <summary>Kopia wciąż jest i nikt jej od przeglądu nie zmienił.</summary>
    public bool StillThere() => FileStamp.Of(Path) is { } now && now.Size == Size && now.Modified == ModifiedTicks;
}

/// <summary>Wszystkie znane kopie jednej treści.</summary>
internal sealed class TidyCopies
{
    public List<TidyPlaceFile> Places { get; } = new();
    public List<TidyFile> Here { get; } = new();
}
