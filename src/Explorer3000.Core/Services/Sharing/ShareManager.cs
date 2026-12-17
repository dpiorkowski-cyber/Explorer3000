using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

public enum ShareState { Stopped, Starting, Running, Failed }

/// <summary>Stan jednego udostępnienia do pokazania w pasku bocznym i oknie.</summary>
public sealed record ShareStatus(ShareState State, int Connections, string? Error);

/// <summary>
/// Działające udostępnienia tego procesu. Wbudowane serwery żyją tylko razem z programem: <see cref="StopAllAsync"/>
/// przy zamykaniu. Hasła z <see cref="Secrets"/> (magazyn systemu - ustawia aplikacja przy starcie).
/// </summary>
public static class ShareManager
{
    sealed class Running
    {
        public FtpsShareServer? Ftps;
        public ShareState State;
        public string? Error;
        public readonly ShareLog Log = new();
    }

    static readonly Dictionary<string, Running> Items = new();
    static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Magazyn haseł udostępnień i hasła certyfikatu. Zawsze magazyn systemu, także przy haśle głównym bazy hostów
    /// (udostępnienie z „uruchamiaj razem z programem” musi wstać bez odblokowania bazy).</summary>
    public static ISecretStore? Secrets { get; set; }

    /// <summary>Zmiana stanu albo liczby połączeń (dowolny wątek).</summary>
    public static event Action<string>? Changed;

    public static ShareStatus Status(string id)
    {
        lock (Items)
        {
            if (!Items.TryGetValue(id, out var r)) return new ShareStatus(ShareState.Stopped, 0, null);
            return new ShareStatus(r.State, r.Ftps?.ActiveConnections ?? 0, r.Error);
        }
    }

    public static ShareLog Log(string id)
    {
        lock (Items) return Get(id).Log;
    }

    public static bool IsRunning(string id) => Status(id).State == ShareState.Running;

    /// <summary>Hasło logowania udostępnienia z magazynu (null - brak). Nie w wątku UI.</summary>
    public static string? Password(SharedFolder s)
    {
        try { return Secrets?.Get(s.SecretTarget); } catch { return null; }
    }

    public static void SetPassword(SharedFolder s, string password) =>
        (Secrets ?? throw new ShareException(L.T("Brak magazynu haseł w systemie."))).Set(s.SecretTarget, s.User, password);

    /// <summary>Usunięcie udostępnienia z listy: zatrzymuje i kasuje hasło.</summary>
    public static async Task ForgetAsync(SharedFolder s)
    {
        await StopAsync(s.Id).ConfigureAwait(false);
        try { Secrets?.Delete(s.SecretTarget); } catch { }
        lock (Items) Items.Remove(s.Id);
    }

    /// <summary>Uruchamia udostępnienie (po zmianie ustawień - od nowa). Błąd: stan <see cref="ShareState.Failed"/> i wyjątek.</summary>
    public static async Task StartAsync(SharedFolder share)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        Running r;
        try
        {
            lock (Items) r = Get(share.Id);
            if (r.Ftps != null) { await r.Ftps.StopAsync().ConfigureAwait(false); r.Ftps = null; }
            Set(share.Id, r, ShareState.Starting, null);
            try
            {
                switch (share.Protocol)
                {
                    case ShareProtocol.Ftps:
                        var password = share.Login == ShareLogin.Password ? Password(share) : null;
                        var cert = ShareCertificate.Get(Secrets);
                        var server = new FtpsShareServer(share, password, cert, r.Log);
                        await server.StartAsync().ConfigureAwait(false);
                        r.Ftps = server;
                        break;
                    default:
                        throw new ShareException(L.T("Ten rodzaj udostępnienia nie jest jeszcze dostępny."));
                }
                Set(share.Id, r, ShareState.Running, null);
            }
            catch (Exception ex)
            {
                r.Log.Add(ShareEventKind.Error, null, ex.Message);
                Set(share.Id, r, ShareState.Failed, ex.Message);
                throw;
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task StopAsync(string id)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Running? r;
            lock (Items) Items.TryGetValue(id, out r);
            if (r == null) return;
            if (r.Ftps != null) { await r.Ftps.StopAsync().ConfigureAwait(false); r.Ftps = null; }
            Set(id, r, ShareState.Stopped, null);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Przy zamykaniu programu.</summary>
    public static async Task StopAllAsync()
    {
        List<string> ids;
        lock (Items) ids = Items.Keys.ToList();
        foreach (var id in ids) await StopAsync(id).ConfigureAwait(false);
    }

    /// <summary>Przy starcie programu: udostępnienia z „uruchamiaj razem z Explorer3000”. Błędy w stanie i dzienniku, bez wyjątków.</summary>
    public static async Task StartAutoAsync(IEnumerable<SharedFolder> shares)
    {
        foreach (var s in shares.Where(s => s.AutoStart && s.Protocol != ShareProtocol.Smb).ToList())
        {
            try { await StartAsync(s).ConfigureAwait(false); } catch { }
        }
    }

    /// <summary>Gotowe adresy dla innych urządzeń, np. <c>ftps://192.168.1.10:2121</c>.</summary>
    public static IReadOnlyList<string> Addresses(SharedFolder s, IReadOnlyList<LanAddress>? lan = null)
    {
        lan ??= LanAddresses.Get();
        return s.Protocol switch
        {
            ShareProtocol.Ftps => lan.Select(a => $"ftps://{a.Address}:{s.EffectivePort}").ToList(),
            ShareProtocol.Https => lan.Select(a => $"https://{a.Address}:{s.EffectivePort}").ToList(),
            _ => new List<string>(),
        };
    }

    static Running Get(string id)
    {
        if (!Items.TryGetValue(id, out var r)) Items[id] = r = new Running();
        return r;
    }

    static void Set(string id, Running r, ShareState state, string? error)
    {
        r.State = state;
        r.Error = error;
        try { Changed?.Invoke(id); } catch { }
    }
}
