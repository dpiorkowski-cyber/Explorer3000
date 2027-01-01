using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Explorer3000.Services;

/// <summary>Pozycja listy po lewej stronie okna Porządków: raport albo grupa.</summary>
public interface ITidyPage
{
    string Title { get; }
    string FilesText { get; }
    string DecidedText { get; }
}

/// <summary>Pierwsza pozycja listy: raport z propozycjami.</summary>
public sealed class TidyReportLine(TidyReport report) : ITidyPage
{
    public TidyReport Report => report;
    public string Title => L.T("Raport");
    public string FilesText => $"{report.Files:N0} {L.Pl(report.Files, "plik", "pliki", "plików")}, {Fmt.Size(report.Size)}";
    public string DecidedText => $"{report.Proposals.Count} {L.Pl(report.Proposals.Count, "propozycja", "propozycje", "propozycji")}";
}

/// <summary>Grupa na liście po lewej stronie okna Porządków.</summary>
public sealed class TidyGroupLine(TidyIndex index, TidyDecisions decisions, TidyGroup group) : INotifyPropertyChanged, ITidyPage
{
    public TidyGroup Group => group;
    public string Title => index.Title(group);
    public int Files => index.Root.Count(group);
    public string FilesText => $"{Files:N0} {L.Pl(Files, "plik", "pliki", "plików")}, {Fmt.Size(index.Root.Size(group))}";

    /// <summary>Ile z tej grupy ma już decyzję.</summary>
    public string DecidedText
    {
        get
        {
            var t = decisions.Totals(group);
            int decided = t.Keep + t.Work;
            return decided == 0 ? L.T("bez decyzji") : decided >= Files ? L.T("zdecydowane") : L.T($"zdecydowano o {decided:N0}");
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DecidedText)));
}

/// <summary>Wiersz drzewa w oknie Porządków: folder albo plik i decyzja, która go dotyczy.</summary>
public sealed class TidyLine : INotifyPropertyChanged
{
    const double IndentStep = 18;
    readonly TidyTree _tree;

    internal TidyLine(TidyTree tree, TidyRow row, TidyLine? parent) => (_tree, Row, Parent) = (tree, row, parent);

    public TidyRow Row { get; }
    public TidyLine? Parent { get; }
    public bool IsExpanded { get; internal set; }
    public bool CanExpand => !Row.IsFile;
    public bool IsFile => Row.IsFile;

    public string Glyph => CanExpand ? (IsExpanded ? "▾" : "▸") : "";
    public double Indent => Row.Depth * IndentStep;
    public string Name => Parent == null ? L.T("Wszystko w tej grupie") : Row.Name;
    public string NoteText => IsFile ? "" : Row.Note ?? "";
    public string SizeText => Fmt.Size(Row.Size);
    public string FilesText => Row.IsFile ? "" : Row.Files.ToString("N0");
    public string ModifiedText => Row.Modified == default ? "" : Row.Modified.ToString("dd.MM.yyyy");
    public string Tip => PathUtil.Printable(Row.FullPath);

    public TidyDecision? Decision => _tree.Decisions.Of(Row);
    /// <summary>Głębiej są inne decyzje niż ta.</summary>
    public bool IsMixed => _tree.Decisions.IsMixed(Row);

    public string DecisionText
    {
        get
        {
            var own = Describe(Decision);
            if (!IsMixed) return own;
            return own.Length == 0 ? L.T("część") : L.T($"{own}, część inaczej");
        }
    }

    internal static string Describe(TidyDecision? decision) => decision switch
    {
        null => "",
        { Action: TidyAction.Keep } => L.T("zostaw"),
        { Action: TidyAction.Delete } => L.T("do kwarantanny"),
        { Target: { } target } => "→ " + PathUtil.Printable(PathUtil.DisplayName(target)),
        _ => "",
    };

    /// <summary>Pole wyboru: null, gdy zaznaczona jest tylko część zawartości folderu.</summary>
    public bool? IsChecked => _tree.IsChecked(this);
    /// <summary>Nazwa pola wyboru dla czytnika ekranu.</summary>
    public string CheckName => L.T($"Zaznacz: {Name}");

    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

public sealed class TidyLineCollection : ObservableCollection<TidyLine>
{
    /// <summary>Jedno zdarzenie zamiast tysięcy, gdy w folderze jest dużo plików.</summary>
    internal void ReplaceAll(IEnumerable<TidyLine> lines)
    {
        Items.Clear();
        foreach (var l in lines) Items.Add(l);
        Changed();
    }

    internal void InsertAll(int at, IReadOnlyList<TidyLine> lines)
    {
        if (lines.Count > 200)
        {
            ((List<TidyLine>)Items).InsertRange(at, lines);
            Changed();
            return;
        }
        foreach (var l in lines) Insert(at++, l);
    }

    internal void RemoveAll(int at, int count)
    {
        if (count > 200)
        {
            ((List<TidyLine>)Items).RemoveRange(at, count);
            Changed();
            return;
        }
        for (int i = at + count - 1; i >= at; i--) RemoveAt(i);
    }

    void Changed()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}

/// <summary>
/// Stan okna Porządków: wybrana grupa i jej drzewo jako płaska lista wierszy. Rozwinięcia każdej grupy zostają, gdy
/// ogląda się inną. Wołać tylko z wątku okna.
/// </summary>
public sealed class TidyTree
{
    readonly Dictionary<TidyGroup, TidyLine> _roots = new();
    readonly Dictionary<TidyLine, List<TidyLine>> _children = new();

    public TidyTree(TidyIndex index, TidyDecisions decisions)
    {
        Index = index;
        Decisions = decisions;
        Groups = TidyIndex.Order.Where(g => index.Root.Count(g) > 0).Select(g => new TidyGroupLine(index, decisions, g)).ToList();
        if (Groups.Count > 0) Show(Groups[0].Group);
    }

    public TidyIndex Index { get; }
    public TidyDecisions Decisions { get; }
    /// <summary>Tylko te, w których coś jest.</summary>
    public IReadOnlyList<TidyGroupLine> Groups { get; }
    public TidyLineCollection Lines { get; } = new();
    public TidyGroup Current { get; private set; }

    public void Show(TidyGroup group)
    {
        Current = group;
        if (!_roots.TryGetValue(group, out var root))
        {
            _roots[group] = root = new TidyLine(this, new TidyRow(Index, group, Index.Root, -1, "", 0), null);
            // Jedyny folder na poziomie nie jest wyborem, więc od razu widać, co w nim jest.
            for (var open = root; open is { CanExpand: true }; open = Children(open) is [var only] ? only : null) open.IsExpanded = true;
        }
        var lines = new List<TidyLine>();
        Flatten(root, lines);
        Lines.ReplaceAll(lines);
    }

    List<TidyLine> Children(TidyLine line)
    {
        if (!_children.TryGetValue(line, out var found))
            _children[line] = found = Index.Rows(line.Row.Group, line.Row).Select(r => new TidyLine(this, r, line)).ToList();
        return found;
    }

    void Flatten(TidyLine line, List<TidyLine> into)
    {
        into.Add(line);
        if (!line.IsExpanded) return;
        foreach (var c in Children(line)) Flatten(c, into);
    }

    public void Toggle(TidyLine line)
    {
        if (line.IsExpanded) Collapse(line);
        else Expand(line);
    }

    public void Expand(TidyLine line)
    {
        int at = Lines.IndexOf(line);
        if (at < 0 || !line.CanExpand || line.IsExpanded) return;
        line.IsExpanded = true;
        var shown = new List<TidyLine>();
        Flatten(line, shown);
        Lines.InsertAll(at + 1, shown.GetRange(1, shown.Count - 1));
        line.Refresh();
    }

    public void Collapse(TidyLine line)
    {
        int at = Lines.IndexOf(line);
        if (at < 0 || !line.IsExpanded) return;
        int count = Below(at);
        line.IsExpanded = false;
        Lines.RemoveAll(at + 1, count);
        line.Refresh();
    }

    /// <summary>Ile widocznych wierszy jest pod tym wierszem.</summary>
    int Below(int at)
    {
        int end = at + 1;
        while (end < Lines.Count && Lines[end].Row.Depth > Lines[at].Row.Depth) end++;
        return end - at - 1;
    }

    /// <summary>Następny wiersz, o którym warto zdecydować: nie zawartość tego, bo jej decyzja już dotyczy. Null na końcu listy.</summary>
    public TidyLine? Next(TidyLine line)
    {
        int at = Lines.IndexOf(line);
        if (at < 0) return null;
        int next = at + 1 + Below(at);
        return next < Lines.Count ? Lines[next] : null;
    }

    // ------------------------------------------------------------------ pola wyboru

    /// <summary>Zaznaczone wiersze: folder obejmuje wszystko pod sobą, więc nic pod nim nie ma tu osobnego wpisu.</summary>
    readonly HashSet<TidyLine> _checked = new();

    /// <summary>Zaznaczone w oglądanej grupie.</summary>
    public IReadOnlyList<TidyLine> Checked => _checked.Where(l => l.Row.Group == Current).ToList();

    internal bool? IsChecked(TidyLine line)
    {
        if (_checked.Count == 0) return false;
        for (var l = line; l != null; l = l.Parent)
            if (_checked.Contains(l)) return true;
        return _checked.Any(c => IsUnder(c, line)) ? null : false;
    }

    static bool IsUnder(TidyLine line, TidyLine folder)
    {
        for (var l = line.Parent; l != null; l = l.Parent)
            if (l == folder) return true;
        return false;
    }

    /// <summary>Zaznacza albo odznacza wiersz razem z zawartością. Folder z kompletem zaznaczonych sam staje się zaznaczony.</summary>
    public void Check(IEnumerable<TidyLine> lines, bool on)
    {
        foreach (var line in lines)
        {
            if (IsChecked(line) == on) continue;
            _checked.RemoveWhere(c => IsUnder(c, line));
            if (on)
            {
                var full = line;
                _checked.Add(full);
                while (full.Parent is { } above && Children(above).All(_checked.Contains))
                {
                    foreach (var c in Children(above)) _checked.Remove(c);
                    _checked.Add(full = above);
                }
                continue;
            }
            if (_checked.Remove(line)) continue;
            // Zaznaczony jest folder wyżej: zostaje zaznaczone wszystko obok tego wiersza.
            var path = new List<TidyLine> { line };
            while (!_checked.Contains(path[^1])) path.Add(path[^1].Parent!);
            _checked.Remove(path[^1]);
            for (int i = path.Count - 1; i > 0; i--)
                foreach (var c in Children(path[i]))
                    if (c != path[i - 1]) _checked.Add(c);
        }
        foreach (var l in Lines) l.Refresh();
    }

    public void Uncheck()
    {
        if (_checked.RemoveWhere(l => l.Row.Group == Current) == 0) return;
        foreach (var l in Lines) l.Refresh();
    }

    /// <summary>Czego dotyczy decyzja: pól wyboru, a gdy żadne nie jest zaznaczone, podświetlonych wierszy.</summary>
    public IReadOnlyList<TidyLine> Subject(IReadOnlyList<TidyLine> highlighted) => Checked is { Count: > 0 } marked ? marked : highlighted;

    static string Amount(IReadOnlyList<TidyLine> lines)
    {
        int files = lines.Sum(l => l.Row.Files);
        return $"{files:N0} {L.Pl(files, "plik", "pliki", "plików")}, {Fmt.Size(lines.Sum(l => l.Row.Size))}";
    }

    /// <summary>Jedno zdanie obok przycisków decyzji, zanim się je kliknie.</summary>
    public string SubjectText(IReadOnlyList<TidyLine> highlighted)
    {
        if (Checked is { Count: > 0 } marked) return L.T($"Decyzja obejmie to, co zaznaczone: {Amount(marked)}");
        return highlighted.Count == 0
            ? L.T("Zaznacz pola po lewej albo podświetl wiersz")
            // Podświetlony folder razem z czymś, co jest w nim: liczy się raz.
            : L.T($"Decyzja obejmie to, co podświetlone: {Amount([.. highlighted.Where(l => !highlighted.Any(f => IsUnder(l, f)))])}");
    }

    /// <summary>Null cofa decyzję o wierszu i o wszystkim pod nim.</summary>
    public void Decide(IEnumerable<TidyLine> lines, TidyDecision? decision)
    {
        foreach (var line in lines)
        {
            Decisions.Set(line.Row, decision);
            // „Bez decyzji” pod folderem, który ją ma, znaczy „zostaw”: inaczej nic by się nie zmieniło.
            if (decision == null && Decisions.Of(line.Row) is { Action: not TidyAction.Keep }) Decisions.Set(line.Row, new TidyDecision(TidyAction.Keep));
        }
        foreach (var l in Lines) l.Refresh();
        foreach (var g in Groups) g.Refresh();
    }
}
