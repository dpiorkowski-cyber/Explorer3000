using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Zadanie „wrażliwe” (D32, brief: „dane wrażliwe do chmury tylko zaszyfrowane”): strona, na którą zadanie zapisuje,
/// nie może być remote rclone innym niż <c>crypt</c> - ani jako adres <c>rclone:</c>, ani jako folder zamontowany
/// przez rclone (źródło montowania). Dyski i serwery SFTP / FTP / WebDAV bez zmian.
/// </summary>
public static class SyncSensitive
{
    /// <summary>Strony, na które zadanie zapisuje: lustrzana i „Uaktualnij” - prawa, obustronna i scalanie - obie.</summary>
    public static IEnumerable<string> WrittenSides(SyncJob job, SyncPair pair) =>
        job.Mode is SyncMode.Mirror or SyncMode.Update ? new[] { pair.Right } : new[] { pair.Left, pair.Right };

    /// <param name="remotes">Zdalne rclone z typami (wołane tylko, gdy jest co sprawdzić).</param>
    /// <param name="mounts">Tablica montowań (Linux; na Windows pusta - montowania rclone nie da się tam rozpoznać).</param>
    public static string? Problem(SyncJob job, SyncPair pair, Func<IReadOnlyList<RcloneRemote>> remotes, Func<IReadOnlyList<MountLine>> mounts)
    {
        if (!job.Sensitive) return null;
        IReadOnlyList<RcloneRemote>? known = null;
        string? TypeOf(string remote) => (known ??= remotes()).FirstOrDefault(r => r.Name == remote)?.Type;

        foreach (var side in WrittenSides(job, pair))
        {
            var path = side?.Trim() ?? "";
            string? remote = null;
            if (RclonePath.IsRclone(path)) remote = RclonePath.Remote(path);
            // Liczy się to, gdzie pliki naprawdę trafią (folder może być dowiązaniem do zamontowanej chmury).
            else if (!SyncSide.IsServerPath(path) && path.Length > 0 && MountOf(FsEntry.RealPath(path), mounts()) is { } m) remote = Rclone.RemoteOfMount(m);
            if (remote == null) continue;
            var type = TypeOf(remote);
            if (type == "crypt") continue;
            return type == null
                ? L.T($"Zadanie wrażliwe: nie znaleziono remote rclone „{remote}” (folder {path}) - nie da się sprawdzić, czy jest zaszyfrowany. Para wstrzymana.")
                : L.T($"Zadanie wrażliwe: remote rclone „{remote}” ({Rclone.TypeLabel(type)}) nie szyfruje danych (folder {path}). Użyj remote typu crypt albo wyłącz „Dane wrażliwe”. Para wstrzymana.");
        }
        return null;
    }

    /// <summary>Najgłębsze montowanie zawierające ścieżkę.</summary>
    static MountLine? MountOf(string path, IReadOnlyList<MountLine> mounts) =>
        mounts.Where(m => PathUtil.IsSameOrInside(path, m.Root)).OrderByDescending(m => m.Root.Length).FirstOrDefault();
}
