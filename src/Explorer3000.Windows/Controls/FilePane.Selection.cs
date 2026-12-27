using System.Windows;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>Zaznaczanie według reguły (wzorzec, ten sam typ, odwrócenie). Miniatury idą za listą.</summary>
public partial class FilePane
{
    /// <summary>Elementy widoczne na liście (po filtrze), z których wybiera zaznaczanie po wzorcu.</summary>
    internal IReadOnlyList<FileItem> ShownItems => ListIsStale ? Array.Empty<FileItem>() : _shown;

    void SetSelection(IEnumerable<FileItem> wanted)
    {
        if (ListIsStale) return;
        Files.SelectItems(wanted.ToList());
    }

    void Select(Func<FileItem, bool> match, bool add)
    {
        var before = add ? SelectedFileItems.ToHashSet() : new HashSet<FileItem>();
        SetSelection(ShownItems.Where(i => before.Contains(i) || match(i)));
    }

    void InvertSelection()
    {
        var before = SelectedFileItems.ToHashSet();
        SetSelection(ShownItems.Where(i => !before.Contains(i)));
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
    void AskPattern(bool select)
    {
        if (ShownItems.Count == 0 || Window.GetWindow(this) is not { } owner) return;
        var single = SingleSelected;
        var window = new SelectPatternDialog(this, SelectionRules.Suggest(single?.Name, single?.IsDirectory == true), select) { Owner = owner };
        window.ShowDialog();
        if (window.Result is { } result)
        {
            var before = SelectedFileItems.ToHashSet();
            SetSelection(ShownItems.Where(i => result.Unselect ? before.Contains(i) && !result.Matches(i) : result.Matches(i) || result.Keep && before.Contains(i)));
            TellSelection();
        }
        FocusList();
    }

    void TellSelection()
    {
        int count = Files.SelectedItems.Count;
        App.Ops.Status(count == 0 ? L.T("Nic nie jest zaznaczone") : L.T($"Zaznaczono: {Fmt.Count(count)}"));
    }

    /// <summary>
    /// Zaznacza sąsiedni element listy (<paramref name="by"/> = −1 / 1; 0 = nic nie przesuwa) i zwraca zaznaczony.
    /// Na końcach listy zostaje, gdzie był. Null, gdy nie ma czego pokazać.
    /// </summary>
    public FileItem? StepSelection(int by)
    {
        // Kolejność z ekranu (po sortowaniu w nagłówku), nie z wczytania.
        var shown = Files.Items.OfType<FileItem>().ToList();
        if (ListIsStale || shown.Count == 0) return null;
        var current = Files.SelectedItem as FileItem;
        int at = current == null ? -1 : shown.IndexOf(current);
        var next = shown[Math.Clamp(Math.Max(0, at) + by, 0, shown.Count - 1)];
        if (by != 0 || current == null || Files.SelectedItems.Count != 1)
        {
            SetSelection([next]);
            Files.ScrollIntoView(next);
        }
        return next;
    }
}
