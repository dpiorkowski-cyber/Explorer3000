using Avalonia.Threading;
using Explorer3000.Linux.Ui;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Podłącz jako dysk” na Linuksie (D24): host WebDAV podłączony przez gvfs (<c>gio mount davs://</c>, jak „Połącz
/// z serwerem” w Nemo), widoczny w menedżerach plików i programach jako folder w /run/user/…/gvfs. Certyfikat
/// i hasło program sprawdza najpierw sam; gio dostaje to hasło przez standardowe wejście (nie w linii poleceń),
/// a na jego pytanie o certyfikat odpowiada użytkownik.
/// </summary>
public static class WebDavDriveUi
{
    public static async Task MountAsync(RemoteConnection c, Action<string> navigate)
    {
        WebDavDriveInfo info;
        try
        {
            App.Ops.Status(L.T($"Łączenie z {c.DisplayName}…"));
            info = await WebDavDrive.PrepareAsync(c);
        }
        catch (RemoteCancelledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Ops.Warn(L.T($"Nie można połączyć z {c.Host}.\n{ex.Message}"));
            return;
        }
        // Certyfikat zaufany tylko w programie: system o nim nie wie i gio zapyta - odpowiada użytkownik (GioMount).
        var uri = GioUri(info);
        App.Ops.Status(L.T($"Podłączanie {c.DisplayName} jako dysku…"));
        GioResult result;
        using (info.PinnedCertificate)
            result = await Task.Run(() => GioMount.RunAsync(uri, info.Secret, info.PinnedCertificate,
                q => Dispatcher.UIThread.InvokeAsync(() => Dialogs.AskGio(App.Ops.Owner, c.Host, q))));
        if (result.Cancelled)
        {
            App.Ops.Status(L.T($"Dysk {c.DisplayName} nie został podłączony."));
            return;
        }
        // Komunikat „już podłączone” bywa po polsku, więc stan sprawdza „gio info”.
        if (!result.Ok && !await Task.Run(() => GioMount.IsMounted(uri)))
        {
            App.Ops.Warn(L.T($"Nie udało się podłączyć {uri}.") + (string.IsNullOrWhiteSpace(result.Error) ? "" : "\n" + result.Error));
            return;
        }
        var local = await Task.Run(() => GioMount.LocalPath(uri));
        App.Ops.Status(L.T($"Podłączono {c.DisplayName} jako dysk (gvfs). Odłączysz go w menedżerze plików albo: gio mount -u {uri}"));
        if (local != null) navigate(local);
    }

    /// <summary>davs://użytkownik@host:port/ścieżka/ - ścieżka zakodowana jak w adresie programu.</summary>
    internal static string GioUri(WebDavDriveInfo info)
    {
        var u = info.Url;
        var scheme = u.Scheme == Uri.UriSchemeHttps ? "davs" : "dav";
        var user = string.IsNullOrEmpty(info.User) ? "" : Uri.EscapeDataString(info.User) + "@";
        var host = u.HostNameType == UriHostNameType.IPv6 ? "[" + u.IdnHost + "]" : u.IdnHost;
        return $"{scheme}://{user}{host}:{u.Port}{u.AbsolutePath}";
    }
}
