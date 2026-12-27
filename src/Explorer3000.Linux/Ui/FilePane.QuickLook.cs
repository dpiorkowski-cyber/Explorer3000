using Explorer3000.Models;

namespace Explorer3000.Linux.Ui;

public sealed partial class FilePane
{
    /// <summary>
    /// Zaznacza sąsiedni element listy (<paramref name="by"/> = −1 / 1; 0 = nic nie przesuwa) i zwraca zaznaczony.
    /// Na końcach listy zostaje, gdzie był. Null, gdy nie ma czego pokazać.
    /// </summary>
    public FileItem? StepSelection(int by)
    {
        if (ListIsStale || _shown.Count == 0) return null;
        var shown = _shown;
        var current = _grid.SelectedItem as FileItem;
        int at = current == null ? -1 : shown.IndexOf(current);
        if (at < 0) at = 0;
        var next = shown[Math.Clamp(at + by, 0, shown.Count - 1)];
        if (by != 0 || current == null || SelectedCount != 1)
        {
            SetSelection([next]);
            _grid.ScrollIntoView(next, null);
        }
        return next;
    }

    /// <summary>Enter w szybkim podglądzie.</summary>
    public void OpenSelection() => OpenSelected();
}
