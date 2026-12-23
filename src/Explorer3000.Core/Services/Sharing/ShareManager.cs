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
        public HttpsShareServer? Https;
        public ShareState State;
        public string? Error;
        public readonly ShareLog Log = new();
    }

    static readonly Dictionary<string, Running> Items = new();
    static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Magazyn haseł udostępnień i hasła certyfikatu - ten sam co dla hostów (<see cref="Remote.Secrets"/>): przy haśle
    /// głównym zaszyfrowana baza (decyzja właściciela 2026-12-17: hasła w jednym miejscu, pełny eksport). Zablokowana baza
    /// przy starcie udostępnienia = prośba o odblokowanie; anulowanie = udostępnienie nie startuje.
    /// </summary>
    public static ISecretStore? Secrets { get; set; }

    /// <summary>Odblokowuje bazę haseł, gdy trzeba (okno hasła głównego). Nie w wątku UI. Anulowane = <see cref="ShareException"/>.</summary>
    static void EnsureUnlocked()
    {
        if (Secrets is VaultSecretStore v && !v.EnsureUnlocked())
            throw new ShareException(L.T("Baza haseł jest zablokowana - odblokuj ją, żeby uruchomić udostępnienie."));
    }

    /// <summary>Jak <see cref="EnsureUnlocked"/> - dla serwera jednorazowych linków (hasło certyfikatu w bazie).</summary>
    internal static void EnsureUnlockedForLinks() => EnsureUnlocked();

    /// <summary>
    /// Sprawdzenie systemu przed startem wbudowanego serwera (Windows: sieć z profilem „Publiczna”) - komunikat
    /// błędu albo null. Wołane poza wątkiem UI.
    /// </summary>
    public static Func<string?>? NetworkCheck { get; set; }

    /// <summary>Udziały systemowe SMB (ustawia aplikacja; null = niedostępne na tej platformie).</summary>
    public static ISystemShares? System { get; set; }

    /// <summary>Zmiana stanu albo liczby połączeń (dowolny wątek).</summary>
    public static event Action<string>? Changed;

    public static ShareStatus Status(string id)
    {
        lock (Items)
        {
            if (!Items.TryGetValue(id, out var r)) return new ShareStatus(ShareState.Stopped, 0, null);
            return new ShareStatus(r.State, r.Ftps?.ActiveConnections ?? r.Https?.ActiveConnections ?? 0, r.Error);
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

    /// <summary>Zapis hasła udostępnienia (przy haśle głównym do bazy - może poprosić o odblokowanie). Nie w wątku UI.</summary>
    public static void SetPassword(SharedFolder s, string password)
    {
        EnsureUnlocked();
        (Secrets ?? throw new ShareException(L.T("Brak magazynu haseł w systemie."))).Set(s.SecretTarget, s.User, password);
    }

    /// <summary>Zapamiętane hasło Samby bieżącego konta (null - brak). Nie w wątku UI.</summary>
    public static string? SambaPassword()
    {
        try { return Secrets?.Get(SmbNames.CurrentSambaPasswordTarget); } catch { return null; }
    }

    /// <summary>Zapamiętanie hasła Samby (przy haśle głównym może poprosić o odblokowanie). Nie w wątku UI.</summary>
    public static void SetSambaPassword(string password)
    {
        EnsureUnlocked();
        (Secrets ?? throw new ShareException(L.T("Brak magazynu haseł w systemie."))).Set(SmbNames.CurrentSambaPasswordTarget, Environment.UserName, password);
    }

    /// <summary>Usunięcie udostępnienia z listy: zatrzymuje (SMB: usuwa udział z systemu) i kasuje hasło.</summary>
    public static async Task ForgetAsync(SharedFolder s)
    {
        await StopAsync(s).ConfigureAwait(false);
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
            await StopServers(r).ConfigureAwait(false);
            Set(share.Id, r, ShareState.Starting, null);
            try
            {
                switch (share.Protocol)
                {
                    case ShareProtocol.Ftps:
                        // Poza wątkiem UI: odblokowanie bazy pokazuje okno i na nie czeka.
                        var (password, cert) = await Task.Run(() =>
                        {
                            if (NetworkCheck?.Invoke() is { } refused) throw new ShareException(refused);
                            EnsureUnlocked();
                            return (share.Login == ShareLogin.Password ? Password(share) : null, ShareCertificate.Get(Secrets));
                        }).ConfigureAwait(false);
                        var server = new FtpsShareServer(share, password, cert, r.Log);
                        await server.StartAsync().ConfigureAwait(false);
                        r.Ftps = server;
                        break;
                    case ShareProtocol.Https:
                        var (webPassword, webCert) = await Task.Run(() =>
                        {
                            if (NetworkCheck?.Invoke() is { } refused) throw new ShareException(refused);
                            EnsureUnlocked();
                            return (share.Login == ShareLogin.Password ? Password(share) : null, ShareCertificate.Get(Secrets));
                        }).ConfigureAwait(false);
                        var web = new HttpsShareServer(share, webPassword, webCert, r.Log);
                        await web.StartAsync().ConfigureAwait(false);
                        r.Https = web;
                        break;
                    case ShareProtocol.Smb when System is { } sys:
                        // Udział systemowy: okno administratora (Windows) albo net usershare (Linux), poza wątkiem UI.
                        await Task.Run(() =>
                        {
                            if (NetworkCheck?.Invoke() is { } refusedSmb) throw new ShareException(refusedSmb);
                            sys.Start(share);
                        }).ConfigureAwait(false);
                        r.Log.Add(ShareEventKind.Started, null, L.T("Udział SMB utworzony."));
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
            await StopServers(r).ConfigureAwait(false);
            Set(id, r, ShareState.Stopped, null);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Zatrzymanie z okna: wbudowany serwer kończy się, udział SMB jest usuwany z systemu (może zapytać
    /// o administratora). Błąd SMB = wyjątek, stan bez zmian.
    /// </summary>
    public static async Task StopAsync(SharedFolder share)
    {
        if (share.Protocol == ShareProtocol.Smb && System is { } sys)
        {
            await Task.Run(() => sys.Stop(share)).ConfigureAwait(false);
            Running r;
            lock (Items) r = Get(share.Id);
            r.Log.Add(ShareEventKind.Stopped, null, L.T("Udział SMB usunięty."));
            Set(share.Id, r, ShareState.Stopped, null);
            return;
        }
        await StopAsync(share.Id).ConfigureAwait(false);
    }

    /// <summary>
    /// Stan udziałów SMB z systemu (działają też bez programu - np. utworzone w poprzedniej sesji). Przy starcie
    /// programu i po otwarciu szczegółów; poza wątkiem UI.
    /// </summary>
    public static async Task RefreshSystemAsync(IEnumerable<SharedFolder> shares)
    {
        if (System is not { } sys) return;
        foreach (var s in shares.Where(x => x.Protocol == ShareProtocol.Smb).ToList())
        {
            bool on;
            try { on = await Task.Run(() => sys.IsActive(s)).ConfigureAwait(false); }
            catch { continue; }
            Running r;
            lock (Items) r = Get(s.Id);
            if (r.State == ShareState.Starting) continue;
            if (on && r.State != ShareState.Running) Set(s.Id, r, ShareState.Running, null);
            else if (!on && r.State == ShareState.Running) Set(s.Id, r, ShareState.Stopped, null);
        }
    }

    /// <summary>Przy zamykaniu programu (udziały SMB zostają - należą do systemu).</summary>
    public static async Task StopAllAsync()
    {
        List<string> ids;
        lock (Items) ids = Items.Keys.ToList();
        foreach (var id in ids) await StopAsync(id).ConfigureAwait(false);
    }

    /// <summary>
    /// Przy starcie programu: udostępnienia z „uruchamiaj razem z Explorer3000”. Błędy w stanie i dzienniku, bez wyjątków.
    /// Przy zablokowanej bazie haseł pierwsze udostępnienie poprosi o odblokowanie; po anulowaniu reszta nie pyta
    /// drugi raz (<see cref="VaultSecretStore"/> pamięta anulowanie przez 3 s), tylko zapisuje powód.
    /// </summary>
    public static async Task StartAutoAsync(IEnumerable<SharedFolder> shares)
    {
        var list = shares.Where(s => s.AutoStart && s.Protocol != ShareProtocol.Smb).ToList();
        if (list.Count == 0) return;
        // Jedno pytanie o hasło główne dla wszystkich; anulowane = każde udostępnienie dostaje powód w stanie.
        string? locked = null;
        try { await Task.Run(EnsureUnlocked).ConfigureAwait(false); }
        catch (ShareException ex) { locked = ex.Message; }
        foreach (var s in list)
        {
            if (locked != null)
            {
                Running r;
                lock (Items) r = Get(s.Id);
                r.Log.Add(ShareEventKind.Error, null, locked);
                Set(s.Id, r, ShareState.Failed, locked);
                continue;
            }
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
            ShareProtocol.Smb when System is { } sys => sys.Addresses(s, lan),
            _ => new List<string>(),
        };
    }

    /// <summary>
    /// Adres do kodu QR strony HTTPS: przy logowaniu hasłem z kluczem (logowanie bez wpisywania hasła, ważny do
    /// zatrzymania). Null - strona nie działa albo komputer nie ma adresu w sieci lokalnej.
    /// </summary>
    public static string? QrAddress(SharedFolder s, IReadOnlyList<LanAddress>? lan = null)
    {
        string? key;
        lock (Items)
        {
            if (!Items.TryGetValue(s.Id, out var r) || r.Https is not { IsRunning: true } web) return null;
            key = s.Login == ShareLogin.Password ? web.Key : null;
        }
        var first = (lan ?? LanAddresses.Get()).FirstOrDefault();
        if (first == null) return null;
        return $"https://{first.Address}:{s.EffectivePort}/" + (key != null ? "?k=" + key : "");
    }

    /// <summary>
    /// Adresy WebDAV działającej strony HTTPS: <c>https://192.168.1.10:8443/dav</c> (Windows „Mapuj dysk sieciowy”,
    /// macOS, aplikacje) i <c>davs://192.168.1.10:8443/dav</c> (Linux: Nemo, Nautilus, Dolphin).
    /// </summary>
    public static (IReadOnlyList<string> Https, IReadOnlyList<string> Davs) DavAddresses(SharedFolder s, IReadOnlyList<LanAddress>? lan = null)
    {
        if (s.Protocol != ShareProtocol.Https) return (Array.Empty<string>(), Array.Empty<string>());
        lan ??= LanAddresses.Get();
        return (lan.Select(a => $"https://{a.Address}:{s.EffectivePort}{HttpsShareServer.DavPrefix}").ToList(),
                lan.Select(a => $"davs://{a.Address}:{s.EffectivePort}{HttpsShareServer.DavPrefix}").ToList());
    }

    /// <summary>
    /// Adres dla „Mapuj dysk sieciowy” w Windows: nazwa komputera, nie IP - certyfikat zna tylko nazwę (Windows sprawdza
    /// ją po zaufaniu certyfikatowi). Komputer z Linuksem: nazwa „.local” (mDNS - Windows 10/11 ją rozpoznaje).
    /// </summary>
    public static string DavWindowsAddress(SharedFolder s) =>
        $"https://{Environment.MachineName}{(OperatingSystem.IsWindows() ? "" : ".local")}:{s.EffectivePort}{HttpsShareServer.DavPrefix}";

    /// <summary>Adres certyfikatu do zainstalowania na komputerze, który podłącza dysk (Windows).</summary>
    public static string CertificateAddress(SharedFolder s) =>
        $"https://{Environment.MachineName}{(OperatingSystem.IsWindows() ? "" : ".local")}:{s.EffectivePort}/_/{HttpsShareServer.CertificateAsset}";

    /// <summary>
    /// Nowy kod logowania dla telewizora (6 cyfr, 10 minut, jednorazowy) działającej strony HTTPS z hasłem; null - nie działa.
    /// </summary>
    public static (string Code, DateTime UntilUtc)? NewTvCode(SharedFolder s)
    {
        HttpsShareServer? web;
        lock (Items) web = Items.TryGetValue(s.Id, out var r) ? r.Https : null;
        if (web is not { IsRunning: true } || s.Login != ShareLogin.Password) return null;
        return web.NewTvCode();
    }

    static async Task StopServers(Running r)
    {
        if (r.Ftps != null) { await r.Ftps.StopAsync().ConfigureAwait(false); r.Ftps = null; }
        if (r.Https != null) { await r.Https.StopAsync().ConfigureAwait(false); r.Https = null; }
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
