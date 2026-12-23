using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>
/// Kosz systemu tylko tam, gdzie naprawdę jest. Windows na dysku sieciowym i wymiennym „do Kosza bez pytania”
/// usuwa trwale i zgłasza sukces - takie elementy nie trafiają do kosza systemu, tylko są zgłaszane jako odmowa,
/// więc synchronizacja przenosi je do swojego kosza w folderze pary (<see cref="SyncBin"/>).
/// </summary>
public sealed class BinOnlyTrash(ISyncTrash system, Func<string, bool> hasBin) : ISyncTrash
{
    public IReadOnlyDictionary<string, string> Recycle(IReadOnlyList<string> paths)
    {
        var errors = new Dictionary<string, string>();
        var withBin = new List<string>();
        foreach (var path in paths)
        {
            if (hasBin(path)) withBin.Add(path);
            else if (PathUtil.Exists(path)) errors[path] = L.T("ten dysk nie ma Kosza");
        }
        if (withBin.Count > 0)
            foreach (var (path, error) in system.Recycle(withBin))
                errors[path] = error;
        return errors;
    }
}
