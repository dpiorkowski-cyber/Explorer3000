using System.Diagnostics;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>
/// „Podłącz jako dysk” na Linuksie (D24): host WebDAV podłączony przez gvfs (<c>gio mount davs://</c>, jak „Połącz
/// z serwerem” w Nemo), widoczny w menedżerach plików i programach jako folder w /run/user/…/gvfs. Certyfikat
/// i hasło program sprawdza najpierw sam; gio dostaje to hasło przez standardowe wejście (nie w linii poleceń).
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
        // Certyfikat zaufany tylko w programie: gio zapyta, czy kontynuować - odpowiedź „1” (tak), bo odcisk
        // właśnie sprawdził program (PrepareAsync porównał go z zapamiętanym).
        bool askCert = info.PinnedCertificate != null;
        info.PinnedCertificate?.Dispose();
        var uri = GioUri(info);
        App.Ops.Status(L.T($"Podłączanie {c.DisplayName} jako dysku…"));
        var (ok, error) = await Task.Run(() => Mount(uri, askCert, info.Secret));
        if (!ok)
        {
            App.Ops.Warn(L.T($"Nie udało się podłączyć {uri}.") + (string.IsNullOrWhiteSpace(error) ? "" : "\n" + error.Trim()));
            return;
        }
        var local = await Task.Run(() => LocalPath(uri));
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

    static (bool Ok, string Error) Mount(string uri, bool answerCertificate, string? secret)
    {
        try
        {
            var psi = new ProcessStartInfo("gio")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("mount");
            psi.ArgumentList.Add(uri);
            using var p = Process.Start(psi)!;
            if (answerCertificate) p.StandardInput.WriteLine("1");
            if (secret != null) p.StandardInput.WriteLine(secret);
            p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(60_000))
            {
                try { p.Kill(); } catch { }
                return (false, L.T("gio nie odpowiedział w ciągu minuty."));
            }
            Task.WaitAll(err, output);
            bool ok = p.ExitCode == 0 || err.Result.Contains("already mounted", StringComparison.OrdinalIgnoreCase);
            return (ok, err.Result);
        }
        catch (Exception ex)
        {
            return (false, L.T($"Nie można uruchomić gio (pakiet gvfs).\n{ex.Message}"));
        }
    }

    /// <summary>Ścieżka w /run/user/…/gvfs (z <c>gio info</c>: „local path”) albo null.</summary>
    static string? LocalPath(string uri)
    {
        var info = Desktop.Capture("gio", "info", uri);
        var line = info?.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith("local path:", StringComparison.Ordinal));
        var path = line?[(line.IndexOf(':') + 1)..].Trim();
        return !string.IsNullOrEmpty(path) && Directory.Exists(path) ? path : null;
    }
}
