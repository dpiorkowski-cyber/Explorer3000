using Avalonia.Controls;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Ui;

/// <summary>Zaznaczanie według reguły (wzorzec, ten sam typ, odwrócenie), jednakowo na liście i w miniaturach.</summary>
public sealed partial class FilePane
{
    /// <summary>Elementy widoczne na liście (po filtrze), z których wybiera zaznaczanie po wzorcu.</summary>
    internal IReadOnlyList<FileItem> ShownItems => ListIsStale ? Array.Empty<FileItem>() : _shown;

    internal bool IsSelected(FileItem item) => _grid.SelectedItems.Contains(item);

    void Select(Func<FileItem, bool> match, bool add)
    {
        var before = add ? SelectedFileItems.ToHashSet() : new HashSet<FileItem>();
        SetSelection(ShownItems.Where(i => before.Contains(i) || match(i)).ToList());
    }

    void InvertSelection()
    {
        var before = SelectedFileItems.ToHashSet();
        SetSelection(ShownItems.Where(i => !before.Contains(i)).ToList());
        TellSelection();
    }

    /// <summary>Dokłada pliki tych samych typów co zaznaczone; zaznaczony folder dokłada wszystkie foldery.</summary>
    void SelectSameType()
    {
        var types = SelectedFileItems.Select(i => SelectionRules.TypeOf(i.Name, i.IsDirectory)).ToHashSet();
        if (types.Count == 0)
        {
            App.Ops.Status(L.T("Zaznacz najpierw plik, którego typ cię interesuje"));
            return;
        }
        Select(i => types.Contains(SelectionRules.TypeOf(i.Name, i.IsDirectory)), add: false);
        TellSelection();
    }

    /// <summary>Okno z wzorcem. „Odznacz” zdejmuje zaznaczenie z pasujących, resztę zostawia.</summary>
    async void AskPattern(bool select)
    {
        if (ShownItems.Count == 0 || TopLevel.GetTopLevel(this) is not Window owner) return;
        var single = SingleSelected;
        var window = new SelectPatternWindow(this, SelectionRules.Suggest(single?.Name, single?.IsDirectory == true), select);
        await window.ShowDialog<bool>(owner);
        if (window.Result is { } result)
        {
            var before = SelectedFileItems.ToHashSet();
            SetSelection(ShownItems.Where(i => result.Unselect ? before.Contains(i) && !result.Matches(i) : result.Matches(i) || result.Keep && before.Contains(i)).ToList());
            TellSelection();
        }
        FocusList();
    }

    void TellSelection()
    {
        int count = SelectedCount;
        App.Ops.Status(count == 0 ? L.T("Nic nie jest zaznaczone") : L.T($"Zaznaczono: {Fmt.Count(count)}"));
    }

    bool _bulkSelection;

    /// <summary>
    /// Licznik, którym sama lista wstrzymuje zgłaszanie zmian przy Ctrl+A. Nie jest publiczny, a bez niego lista po każdym
    /// dołożonym pliku porównuje całe zaznaczenie ze starym: 5000 plików to 8 sekund. Gdy go zabraknie, działa, tylko wolno.
    /// </summary>
    static readonly System.Reflection.PropertyInfo? HoldSelection =
        typeof(DataGrid).GetProperty("NoSelectionChangeCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    void HoldGridSelection(int step)
    {
        if (HoldSelection?.GetValue(_grid) is int count) HoldSelection.SetValue(_grid, count + step);
    }

    /// <summary>
    /// Ustawia zaznaczenie naraz. Lista zgłasza zmianę po każdym elemencie, a miniatury i pasek stanu przepisywałyby wtedy
    /// całe zaznaczenie od nowa: przy kilku tysiącach plików to minuty zamiast ułamka sekundy.
    /// </summary>
    void SetSelection(List<FileItem> wanted)
    {
        if (ListIsStale) return;
        var keep = wanted.ToHashSet();
        var have = SelectedFileItems.ToHashSet();
        _bulkSelection = true;
        try
        {
            // Czyszczenie bez wstrzymywania: lista musi zapomnieć bieżący element, inaczej nie zaznaczy go ponownie.
            if (have.Any(i => !keep.Contains(i)))
            {
                _grid.SelectedItems.Clear();
                have.Clear();
            }
            HoldGridSelection(1);
            try
            {
                foreach (var item in wanted)
                    if (!have.Contains(item)) _grid.SelectedItems.Add(item);
            }
            finally { HoldGridSelection(-1); }
        }
        finally { _bulkSelection = false; }
        SyncThumbsFromList();
        InfoChanged?.Invoke(this);
    }
}
