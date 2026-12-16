namespace Explorer3000.Services;

/// <summary>
/// Samoczynne odświeżanie paneli z folderem serwera. Folder lokalny zgłasza zmiany sam (obserwator systemu plików),
/// serwer nie - bez tego panel pokazywał stan sprzed synchronizacji z harmonogramu albo zmian z innego komputera.
/// Odświeżamy tylko przy otwartej sesji i bez trwającego przesyłania, więc odświeżenie w tle nigdy nie pyta
/// o hasło ani klucz i nie wchodzi w drogę kopiowaniu (FTP ma najwyżej dwie sesje na połączenie).
/// </summary>
public static class RemoteAutoRefresh
{
    /// <summary>Co ile odświeżać panele serwera, gdy okno programu jest aktywne.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>Czy panel z tym adresem można odświeżyć w tle (sesja otwarta, nic się nie przesyła).</summary>
    public static bool CanRefresh(string? path)
    {
        if (path == null || !RemotePath.IsRemote(path)) return false;
        try
        {
            return Remote.ConnectionFor(path) is { } c && Remote.IsConnected(c) && !Remote.IsBusy(c);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Obserwator historii synchronizacji: każde uruchomienie (w programie, z harmonogramu, z innego procesu)
    /// dopisuje wiersz do history.jsonl. <paramref name="changed"/> jest wołane najwyżej raz na pół sekundy,
    /// w wątku obserwatora - okno przenosi je do swojego wątku.
    /// </summary>
    public static IDisposable? WatchSyncHistory(Action changed)
    {
        try
        {
            var file = Sync.SyncHistory.HistoryFile;
            var dir = Path.GetDirectoryName(file)!;
            Directory.CreateDirectory(dir);
            var w = new FileSystemWatcher(dir, Path.GetFileName(file))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            };
            long last = 0;
            void Fire()
            {
                long now = Environment.TickCount64;
                if (now - Interlocked.Exchange(ref last, now) < 500) return;
                changed();
            }
            w.Changed += (_, _) => Fire();
            w.Created += (_, _) => Fire();
            w.Renamed += (_, _) => Fire();
            w.EnableRaisingEvents = true;
            return w;
        }
        catch
        {
            return null; // np. limit inotify - zostaje odświeżanie co 30 s i po powrocie do okna
        }
    }
}
