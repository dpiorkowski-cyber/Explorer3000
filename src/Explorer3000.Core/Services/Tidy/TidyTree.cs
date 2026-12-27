using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Explorer3000.Services;

/// <summary>Grupa na liście po lewej stronie okna Porządków.</summary>
public sealed class TidyGroupLine(TidyIndex index, TidyDecisions decisions, TidyGroup group) : INotifyPropertyChanged
{
    public TidyGroup Group => group;
    public string Title => TidyIndex.Title(group);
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
    public string NoteText => ShownHint is { Reason.Length: > 0 } hint ? hint.Reason : IsFile ? "" : Row.Note ?? "";
    public string SizeText => Fmt.Size(Row.Size);
    public string FilesText => Row.IsFile ? "" : Row.Files.ToString("N0");
    public string ModifiedText => Row.Modified == default ? "" : Row.Modified.ToString("dd.MM.yyyy");
    public string Tip => PathUtil.Printable(Row.FullPath);

    public TidyDecision? Decision => _tree.Decisions.Of(Row);
    /// <summary>Podpowiedź modelu, dopóki nie ma decyzji.</summary>
    public TidyHint? ShownHint => Decision == null && !IsMixed ? _tree.HintOf(Row) : null;
    public bool IsHint => ShownHint != null;
    /// <summary>Głębiej są inne decyzje niż ta.</summary>
    public bool IsMixed => _tree.Decisions.IsMixed(Row);

    public string DecisionText
    {
        get
        {
            if (ShownHint is { } hint) return hint.Action switch
            {
                TidyAction.Keep => L.T("model: zostaw"),
                TidyAction.Delete => L.T("model: usuń?"),
                _ => hint.Target == null ? L.T("model: przenieś?") : L.T($"model: → {PathUtil.Printable(PathUtil.DisplayName(hint.Target))}?"),
            };
            var own = Decision switch
            {
                null => "",
                { Action: TidyAction.Keep } => L.T("zostaw"),
                { Action: TidyAction.Delete } => L.T("usuń"),
                { Target: { } target } => "→ " + PathUtil.Printable(PathUtil.DisplayName(target)),
                _ => "",
            };
            if (!IsMixed) return own;
            return own.Length == 0 ? L.T("część") : L.T($"{own}, część inaczej");
        }
    }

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
        Groups = Enum.GetValues<TidyGroup>().Where(g => index.Root.Count(g) > 0).Select(g => new TidyGroupLine(index, decisions, g)).ToList();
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

    // ------------------------------------------------------------------ podpowiedzi modelu

    readonly Dictionary<(TidyGroup, string), TidyHint> _hints = new();

    public TidyHint? HintOf(TidyRow row) => _hints.GetValueOrDefault((row.Group, row.Key));
    public bool HasHints => Lines.Any(l => l.ShownHint != null);

    /// <summary>O co pytać model: widoczne wiersze bez decyzji, a z kilku zaznaczonych tylko one. Rozwinięty folder zastępuje jego zawartość.</summary>
    public IReadOnlyList<TidyLine> Undecided(IReadOnlyCollection<TidyLine> selected, int max)
    {
        IEnumerable<TidyLine> lines = selected.Count > 1 ? Lines.Where(selected.Contains) : Lines;
        return lines.Where(l => l is { Parent: not null, IsExpanded: false, Decision: null, IsMixed: false } && HintOf(l.Row) == null).Take(max).ToList();
    }

    public void SetHint(TidyLine line, TidyHint hint)
    {
        _hints[(line.Row.Group, line.Row.Key)] = hint;
        line.Refresh();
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
