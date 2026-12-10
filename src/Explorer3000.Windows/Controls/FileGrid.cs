using System.Collections;
using System.Windows.Controls;

namespace Explorer3000.Controls;

/// <summary>DataGrid z hurtowym ustawianiem zaznaczenia (jedno zdarzenie zamiast jednego na element).</summary>
public sealed class FileGrid : DataGrid
{
    public FileGrid()
    {
        // Ten sam wygląd co zwykły DataGrid (styl WPF-UI jest przypisany do typu DataGrid).
        SetResourceReference(StyleProperty, typeof(DataGrid));
    }

    public void SelectItems(IEnumerable items)
    {
        BeginUpdateSelectedItems();
        try
        {
            SelectedItems.Clear();
            foreach (var item in items) SelectedItems.Add(item);
        }
        finally
        {
            EndUpdateSelectedItems();
        }
    }

    /// <summary>Ustawia zaznaczenie na <paramref name="desired"/>, zmieniając tylko różnice (szybkie przy częstych zmianach).</summary>
    public void SetSelection(ISet<object> desired)
    {
        var current = SelectedItems.Cast<object>().ToList();
        if (current.Count == desired.Count && current.All(desired.Contains)) return;
        BeginUpdateSelectedItems();
        try
        {
            foreach (var item in current)
                if (!desired.Contains(item)) SelectedItems.Remove(item);
            var now = new HashSet<object>(SelectedItems.Cast<object>());
            foreach (var item in desired)
                if (!now.Contains(item)) SelectedItems.Add(item);
        }
        finally
        {
            EndUpdateSelectedItems();
        }
    }
}
