using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>Nowe pliki w otwartym folderze, np. właśnie wklejone.</summary>
public partial class FilePane
{
    internal bool Shows(string folder) => !_resultsMode && PathUtil.SamePath(State.CurrentPath, folder);

    internal async void RefreshAndSelect(IReadOnlyCollection<string> paths)
    {
        var folder = State.CurrentPath;
        await LoadAsync();
        if (!Shows(folder)) return; // użytkownik przeszedł dalej w czasie wczytywania
        var wanted = paths.ToHashSet(PathUtil.Comparer);
        var items = _shown.Where(i => wanted.Contains(i.FullPath)).ToList();
        if (items.Count == 0) return;
        Files.SelectItems(items);
        Files.ScrollIntoView(items[0]);
        if (_thumbMode) Thumbs.ScrollIntoView(items[0]);
    }
}
