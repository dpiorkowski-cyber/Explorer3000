using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Dane do podłączenia hosta WebDAV jako dysku systemowego (D24).</summary>
/// <param name="Url">Adres folderu startowego (https://host:port/ścieżka/).</param>
/// <param name="Secret">Hasło, które właśnie zadziałało w programie; null - logowanie anonimowe.</param>
/// <param name="PinnedCertificate">
/// Certyfikat serwera, któremu zaufano w programie (odcisk zgodny z zapamiętanym); null, gdy certyfikat jest zaufany
/// przez system albo połączenie to zwykłe HTTP.
/// </param>
public sealed record WebDavDriveInfo(RemoteConnection Connection, Uri Url, string? User, string? Secret, X509Certificate2? PinnedCertificate);

/// <summary>
/// „Podłącz jako dysk” (D24): dysk systemowy z hosta WebDAV - Linux <c>gio mount davs://</c>, Windows dysk sieciowy
/// (usługa WebClient). Najpierw łączy się klientem programu (sprawdzenie certyfikatu i hasła z pytaniem jak zwykle),
/// dopiero potem system dostaje te same dane.
/// </summary>
public static class WebDavDrive
{
    public static bool Supported(RemoteConnection c) => c.Protocol is RemoteProtocol.WebDav or RemoteProtocol.WebDavHttp;

    public static async Task<WebDavDriveInfo> PrepareAsync(RemoteConnection c, CancellationToken ct = default)
    {
        var start = string.IsNullOrWhiteSpace(c.StartPath) ? "/" : c.StartPath;
        await Remote.ListAsync(RemotePath.Format(c, start), ct).ConfigureAwait(false);
        bool anonymous = c.Auth == RemoteAuth.Anonymous;
        var secret = anonymous ? null : WebDavProvider.Instance.SecretOf(c) ?? Remote.Secrets?.Get(c.CredentialTarget);
        X509Certificate2? cert = null;
        if (c.Protocol == RemoteProtocol.WebDav && c.CertificateSha256 != null)
            cert = await FetchPinnedCertificateAsync(c, ct).ConfigureAwait(false);
        return new WebDavDriveInfo(c, WebDavProvider.UrlOf(c, start, collection: true), anonymous ? null : c.User, secret, cert);
    }

    /// <summary>Certyfikat serwera, tylko jeśli ma zapamiętany odcisk (inny - wyjątek, nic nie trafia do systemu).</summary>
    static async Task<X509Certificate2> FetchPinnedCertificateAsync(RemoteConnection c, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        await tcp.ConnectAsync(c.Host.Trim('[', ']'), c.Port, timeout.Token).ConfigureAwait(false);
        X509Certificate2? got = null;
        using var ssl = new SslStream(tcp.GetStream(), false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = c.Host.Trim('[', ']'),
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
            {
                if (cert != null) got = new X509Certificate2(cert);
                return cert != null;
            },
        }, timeout.Token).ConfigureAwait(false);
        if (got == null || !string.Equals(FtpProvider.Fingerprint(got), c.CertificateSha256, StringComparison.OrdinalIgnoreCase))
        {
            got?.Dispose();
            throw new InvalidOperationException(L.T($"Serwer {c.Host} pokazał teraz inny certyfikat niż ten, któremu zaufano - dysk nie zostanie podłączony."));
        }
        return got;
    }

    /// <summary>
    /// Certyfikat urzędu (CA): dodany do zaufanych głównych pozwala posiadaczowi jego klucza podpisać certyfikat
    /// dla dowolnej strony - Windows zaufałby mu też w przeglądarce. Okno musi to powiedzieć przed dodaniem.
    /// </summary>
    public static bool CanSignCertificates(X509Certificate2 cert) =>
        cert.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority);

    /// <summary>Czy certyfikat jest wystawiony na nazwę, pod którą łączy się host (Windows bez tego odmówi).</summary>
    public static bool MatchesHost(X509Certificate2 cert, string host)
    {
        try { return cert.MatchesHostname(host.Trim('[', ']')); }
        catch { return false; }
    }

    /// <summary>Nazwy z certyfikatu (SAN DNS), do wyjaśnień przy niezgodnej nazwie.</summary>
    public static IReadOnlyList<string> CertificateNames(X509Certificate2 cert)
    {
        var san = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        var names = san?.EnumerateDnsNames().ToList() ?? new List<string>();
        if (san != null) names.AddRange(san.EnumerateIPAddresses().Select(a => a.ToString()));
        return names;
    }
}
