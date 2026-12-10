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
}
