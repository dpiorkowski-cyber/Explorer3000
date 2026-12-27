using System.Text;
using System.Text.Json;
using Explorer3000.Models;
using Explorer3000.Services.Sync;

namespace Explorer3000.Services;

/// <summary>Wersje z kopii restic, tylko z migawek zadania, które ten plik obejmuje.</summary>
static class ResticVersions
{
    /// <summary>Plik albo folder znaleziony w migawce.</summary>
    internal readonly record struct Match(string Snapshot, DateTime Modified, long Size, bool IsDirectory);

    public static IEnumerable<FileVersionSource> Sources(string path, IReadOnlyList<SyncJob> jobs)
    {
        foreach (var job in jobs)
        {
            if (job.Kind != SyncJobKind.Restic || job.Backup is not { } b || !b.Sources.Any(s => s.Length > 0 && PathUtil.IsSameOrInside(path, PathUtil.Normalize(s)))) continue;
            yield return new FileVersionSource(L.T($"kopia restic „{job.Name}”"), ct => Find(job, path, ct));
        }
    }

    static List<FileVersion> Find(SyncJob job, string path, CancellationToken ct)
    {
        var restic = ExternalTool.Exe("restic");
        var env = ResticBackup.Env(job);
        var only = new[] { "--tag", ResticBackup.Tag(job), "--json", "--no-lock" };
        var times = ResticBackup.ParseSnapshots(ExternalTool.Check(restic, ["snapshots", .. only], ct, env, timeout: TimeSpan.FromMinutes(10))).ToDictionary(s => s.Id, s => s.Time);
        var inside = InSnapshot(path);
        var output = ExternalTool.Check(restic, ["find", .. only, Pattern(inside)], ct, env, timeout: TimeSpan.FromMinutes(30), gentle: true);
        return Parse(output, inside).Where(m => times.ContainsKey(m.Snapshot)).Select(m =>
            new FileVersion(L.T($"kopia restic „{job.Name}”"), times[m.Snapshot], m.Modified, m.Size, m.IsDirectory)
            {
                Extract = (folder, stop) =>
                {
                    ExternalTool.Check(restic, ["restore", m.Snapshot, "--target", folder, "--include", Pattern(inside), "--no-lock"], stop, env, timeout: ResticBackup.StallLimit, gentle: true);
                    var restored = ResticRestoreCheck.Destination(folder, inside);
                    return PathUtil.Exists(restored) ? restored : throw new IOException(L.T("W wybranej kopii nie ma tego pliku."));
                },
            }).ToList();
    }

    /// <summary>Ścieżka w migawce: w Windows „/C/Users/x”.</summary>
    static string InSnapshot(string path) => OperatingSystem.IsWindows() ? "/" + path.Replace(":", "").Replace('\\', '/') : path;

    /// <summary>
    /// Restic bierze ścieżkę za wzorzec: znaki wzorca w nazwie mają znaczyć same siebie. W nawiasach, bo na Windows
    /// ukośnik wsteczny rozdziela foldery i nie działa jako znak ucieczki.
    /// </summary>
    internal static string Pattern(string path)
    {
        var s = new StringBuilder();
        foreach (var c in path)
        {
            if (c is '*' or '?' or '[') s.Append('[').Append(c).Append(']');
            else if (c == '\\') s.Append(@"\\");
            else s.Append(c);
        }
        return s.ToString();
    }

    /// <summary>Wynik <c>restic find --json</c>: dokładnie ta ścieżka, bez dowiązań.</summary>
    internal static List<Match> Parse(string json, string path)
    {
        var found = new List<Match>();
        using var doc = JsonDocument.Parse(json.Trim().Length == 0 ? "[]" : json);
        foreach (var hit in doc.RootElement.EnumerateArray())
        {
            if (!hit.TryGetProperty("snapshot", out var id) || !hit.TryGetProperty("matches", out var matches) || matches.ValueKind != JsonValueKind.Array) continue;
            foreach (var m in matches.EnumerateArray())
            {
                var type = m.GetProperty("type").GetString();
                if (m.GetProperty("path").GetString() != path || type is not ("file" or "dir")) continue;
                found.Add(new Match(id.GetString() ?? "", m.GetProperty("mtime").GetDateTime().ToLocalTime(),
                    m.TryGetProperty("size", out var size) ? size.GetInt64() : 0, type == "dir"));
            }
        }
        return found;
    }
}
