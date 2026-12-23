using System.Text.RegularExpressions;

namespace Explorer3000.Services;

/// <summary>Zdalna lokalizacja rclone (nazwa bez dwukropka i typ z konfiguracji, np. drive, protondrive, crypt).</summary>
public sealed record RcloneRemote(string Name, string Type);

/// <summary>Folder synchronizowany przez <c>rclone bisync</c>: folder lokalny i zdalna lokalizacja po drugiej stronie.</summary>
public sealed record BisyncFolder(string LocalPath, string Remote);

/// <summary>
/// rclone w sekcji „Chmura” (decyzja D26): lista zdalnych lokalizacji z <c>rclone listremotes --long</c>, foldery
/// <c>bisync</c> z plików stanu w <c>~/.cache/rclone/bisync</c>. Konfiguracji rclone (z hasłami) nie czytamy -
/// wszystko przez sam program rclone.
/// </summary>
public static partial class Rclone
{
    [GeneratedRegex(@"^\s*(?<name>[^:\s][^:]*):\s+(?<type>\S+)\s*$")]
    private static partial Regex RemoteLine();

    /// <summary>Wyjście <c>rclone listremotes --long</c> („gdrive:   drive”). Wiersze bez typu też (stare rclone).</summary>
    public static List<RcloneRemote> ParseRemotes(string output)
    {
        var list = new List<RcloneRemote>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0) continue;
            var m = RemoteLine().Match(line);
            if (m.Success) list.Add(new RcloneRemote(m.Groups["name"].Value.Trim(), m.Groups["type"].Value));
            else if (line.Trim().EndsWith(':') && !line.Contains(' ')) list.Add(new RcloneRemote(line.Trim().TrimEnd(':'), ""));
        }
        return list;
    }

    /// <summary>Folder montowania zdalnej lokalizacji: <c>~/Chmura/&lt;nazwa&gt;</c> (znaki spoza nazwy pliku zamienione na „_”).</summary>
    public static string MountPoint(string home, string remote)
    {
        var safe = new string(remote.Select(c => c is '/' or '\0' ? '_' : c).ToArray());
        return Path.Combine(home, "Chmura", safe); // i18n: bez tłumaczenia (stała nazwa folderu, niezależna od języka)
    }

    /// <summary>Opis typu dla podpowiedzi (Google Drive, Proton Drive…); nieznany - sam typ.</summary>
    public static string TypeLabel(string type) => type switch
    {
        "drive" => "Google Drive",
        "protondrive" => "Proton Drive",
        "iclouddrive" => "iCloud Drive",
        "onedrive" => "OneDrive",
        "dropbox" => "Dropbox",
        "webdav" => "WebDAV",
        "s3" => "S3",
        "b2" => "Backblaze B2",
        "sftp" => "SFTP",
        "crypt" => L.T("zaszyfrowana (crypt)"),
        "googlephotos" => "Google Photos",
        _ => type,
    };

    // ---------------------------------------------------------- wysyłanie przed odłączeniem

    /// <summary>Nazwa zdalnej lokalizacji montowania rclone (<c>fuse.rclone</c>, źródło „nazwa:” albo „nazwa:folder”). Null = nie rclone.</summary>
    public static string? RemoteOfMount(MountLine m)
    {
        if (m.FsType != "fuse.rclone") return null;
        int colon = m.Source.IndexOf(':');
        return colon > 0 ? m.Source[..colon] : null;
    }

    [GeneratedRegex(@"""Dirty""\s*:\s*true")]
    private static partial Regex DirtyFlag();

    /// <summary>
    /// Pliki zapisane w zamontowanej chmurze, których rclone jeszcze nie wysłał (<c>"Dirty": true</c> w metadanych
    /// bufora VFS, <c>~/.cache/rclone/vfsMeta/&lt;nazwa&gt;</c>). Odłączenie w tej chwili zostawia je tylko na tym
    /// komputerze - wyślą się dopiero przy następnym podłączeniu. Brak folderu (inny <c>--cache-dir</c>, bez bufora) = 0.
    /// </summary>
    public static int PendingUploads(string vfsMetaDir)
    {
        if (!Directory.Exists(vfsMetaDir)) return 0;
        int count = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(vfsMetaDir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                try
                {
                    // Limit z zapasem: plik zapisywany w wielu miejscach (baza, obraz dysku) ma długą listę zakresów.
                    if (new FileInfo(file).Length < 16 * 1024 * 1024 && DirtyFlag().IsMatch(File.ReadAllText(file))) count++;
                }
                catch { }
            }
        }
        catch { }
        return count;
    }

    // ---------------------------------------------------------- bisync

    /// <summary>
    /// Nazwa ścieżki tak, jak rclone bisync zapisuje ją w nazwie pliku stanu: bez początkowego „/”, a „/”, „\”,
    /// „:”, spacje, „?” i „*” zamienione na „_” (np. <c>/home/u/Proton Sync</c> → <c>home_u_Proton_Sync</c>,
    /// <c>proton:Dokumenty</c> → <c>proton_Dokumenty</c>).
    /// </summary>
    public static string Canonical(string path)
    {
        var p = path.StartsWith('/') ? path[1..] : path;
        return Regex.Replace(p.TrimEnd('/'), @"[\s\\/:?*]", "_");
    }

    /// <summary>
    /// Foldery bisync z nazw plików stanu (<c>&lt;ścieżka1&gt;..&lt;ścieżka2&gt;.path1.lst</c>). Strona lokalna jest
    /// odtwarzana z dysku (nazwa jest niejednoznaczna: „_” to też „/”), strona zdalna - po nazwie zdalnej lokalizacji.
    /// Pary bez folderu lokalnego, który dziś istnieje, są pomijane.
    /// </summary>
    public static List<BisyncFolder> ParseBisync(IEnumerable<string> stateFileNames, IReadOnlyCollection<string> remotes,
        Func<string, IEnumerable<string>> listDirs)
    {
        var result = new List<BisyncFolder>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in stateFileNames)
        {
            var name = Path.GetFileName(file);
            const string suffix = ".path1.lst";
            if (!name.EndsWith(suffix, StringComparison.Ordinal)) continue;
            var session = name[..^suffix.Length];
            int sep = session.IndexOf("..", StringComparison.Ordinal);
            if (sep <= 0) continue;
            var sides = new[] { session[..sep], session[(sep + 2)..] };
            for (int i = 0; i < 2; i++)
            {
                var remote = remotes.OrderByDescending(r => r.Length)
                    .FirstOrDefault(r => sides[1 - i] == Canonical(r) || sides[1 - i].StartsWith(Canonical(r) + "_", StringComparison.Ordinal));
                if (remote == null) continue;
                if (ResolveLocal(sides[i], listDirs) is { } local && seen.Add(local))
                {
                    result.Add(new BisyncFolder(local, remote));
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>Odtwarza ścieżkę lokalną z nazwy kanonicznej, schodząc po folderach od „/”. Null = nie istnieje.</summary>
    public static string? ResolveLocal(string canonical, Func<string, IEnumerable<string>> listDirs)
    {
        string? Walk(string dir, string rest)
        {
            if (rest.Length == 0) return dir;
            IEnumerable<string> children;
            try { children = listDirs(dir).ToList(); }
            catch { return null; }
            foreach (var child in children)
            {
                var c = Canonical(child);
                if (rest == c) return Path.Combine(dir, child);
                if (rest.StartsWith(c + "_", StringComparison.Ordinal) && Walk(Path.Combine(dir, child), rest[(c.Length + 1)..]) is { } found)
                    return found;
            }
            return null;
        }
        return canonical.Length == 0 ? null : Walk("/", canonical);
    }
}
