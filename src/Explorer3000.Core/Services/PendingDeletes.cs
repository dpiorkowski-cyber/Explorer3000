using System.Text;
using System.Text.Json;

namespace Explorer3000.Services;

/// <summary>
/// Elementy odłożone do „.e3000-kosz”, które jeszcze nie trafiły do Kosza (Windows). Lista przeżywa awarię programu:
/// kolejne usunięcia się dopisują, a wpis znika dopiero, gdy elementu nie ma już w folderze przejściowym.
/// </summary>
public sealed class PendingDeletes(string file, Func<string, bool>? driveAvailable = null)
{
    public sealed record Entry(string OriginalPath, string StagedPath);

    readonly object _lock = new();

    // Dysk niedostępny (zablokowany BitLocker, odłączony): elementu nie widać, ale nadal tam leży.
    readonly Func<string, bool> _driveAvailable = driveAvailable ?? (p => Directory.Exists(Path.GetPathRoot(p)));

    public List<Entry> Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(file)) return new();
                return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(file)) ?? new();
            }
            catch (JsonException)
            {
                try { SafeFile.CopyAside(file, "broken"); } catch { }
                return new();
            }
            catch (IOException) { return new(); }
        }
    }

    public void Add(IEnumerable<Entry> entries)
    {
        lock (_lock)
        {
            var added = entries.ToList();
            var all = Load().Where(e => !added.Any(a => a.StagedPath == e.StagedPath)).Concat(added).ToList();
            Save(all);
        }
    }

    /// <summary>Usuwa wpisy elementów, których w folderze przejściowym już nie ma.</summary>
    public void Prune()
    {
        lock (_lock)
        {
            var all = Load();
            var left = all.Where(e => PathUtil.Exists(e.StagedPath) || !_driveAvailable(e.StagedPath)).ToList();
            if (left.Count != all.Count) Save(left);
        }
    }

    void Save(List<Entry> entries)
    {
        if (entries.Count == 0) File.Delete(file);
        else SafeFile.Write(file, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entries)));
    }
}
