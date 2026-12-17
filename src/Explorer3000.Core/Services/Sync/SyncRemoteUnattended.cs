using Explorer3000.Models;

namespace Explorer3000.Services.Sync;

/// <summary>
/// Połączenia z serwerami dla synchronizacji z harmonogramu (bez okna): połączenia z bazy hostów i z konfiguracji,
/// hasła z magazynu systemu (albo z bazy hostów, gdy jest odblokowana - z harmonogramu nie jest, bo hasła głównego
/// nie ma kto podać). Bez pytań: niezaufany klucz serwera, niezaufany certyfikat albo brak zapamiętanego hasła
/// kończą się błędem z wyjaśnieniem, a para jest wstrzymana (decyzja właściciela z 2026-12-14).
/// </summary>
public static class SyncRemoteUnattended
{
    /// <summary>Czy zadanie ma parę z serwerem (tylko wtedy warto ładować bazę hostów).</summary>
    public static bool Needs(SyncJob job) =>
        job.Pairs.Any(p => RemotePath.IsRemote(p.Left?.Trim()) || RemotePath.IsRemote(p.Right?.Trim()));

    public static void Install(AppConfig cfg, ISecretStore system)
    {
        HostsStore? hosts = null;
        try { hosts = HostsStore.Load(); }
        catch { } // uszkodzona baza: zostają połączenia z konfiguracji

        Remote.Secrets = hosts is { IsEncrypted: true } ? new VaultSecretStore(hosts, system) : system;
        Remote.Connections = () =>
        {
            var list = new List<RemoteConnection>(hosts?.Connections ?? Array.Empty<RemoteConnection>());
            list.AddRange(cfg.RemoteConnections.Where(c => list.All(x => x.Id != c.Id)));
            if (list.Count == 0 && hosts is { IsLocked: true })
                throw new InvalidOperationException(L.T("Baza hostów jest zablokowana hasłem głównym - synchronizacja z harmonogramu nie ma dostępu do połączeń z serwerami."));
            return list;
        };
        Remote.ConnectionChanged = null;
        Remote.ConfirmHostKey = q => throw new InvalidOperationException(
            L.T($"Klucz serwera {q.Connection.Host} nie jest jeszcze zaufany. Połącz się z nim raz z panelu i potwierdź klucz."));
        Remote.ConfirmCertificate = q => throw new InvalidOperationException(
            L.T($"Certyfikat serwera {q.Connection.Host} nie jest jeszcze zaufany. Połącz się z nim raz z panelu i potwierdź certyfikat."));
        Remote.AskSecret = q => throw new InvalidOperationException(q.Error != null
            ? L.T($"Serwer {q.Connection.Host} odrzucił zapamiętane hasło. Połącz się z nim z panelu i zapisz nowe hasło.")
            : L.T($"Brak zapamiętanego hasła do {q.Connection.Host}. Połącz się z nim raz z panelu i zapamiętaj hasło."));
    }
}
