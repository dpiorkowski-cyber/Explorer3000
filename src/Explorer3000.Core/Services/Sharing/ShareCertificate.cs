using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Certyfikat samopodpisany dla wbudowanych serwerów (FTPS, HTTPS), tworzony raz i trzymany w folderze ustawień
/// (<c>udostepnianie/certyfikat.pfx</c>). Hasło do pliku w magazynie systemu (gdy jest), plik tylko dla właściciela
/// (Linux 600; na Windows folder profilu użytkownika). Klienci porównują odcisk SHA256 pokazany w oknie.
/// </summary>
public static class ShareCertificate
{
    public const string SecretTarget = "explorer3000/share/certificate";
    static readonly object Gate = new();
    static X509Certificate2? _cached;

    public static string FolderPath => Path.Combine(ConfigService.Dir, "udostepnianie");
    public static string FilePath => Path.Combine(FolderPath, "certyfikat.pfx");

    /// <summary>Certyfikat z pliku albo nowy (brak, uszkodzony, wygasa w ciągu 30 dni). Nie w wątku UI (magazyn haseł).</summary>
    public static X509Certificate2 Get(ISecretStore? secrets)
    {
        lock (Gate)
        {
            if (_cached != null && _cached.NotAfter > DateTime.Now.AddDays(30)) return _cached;
            _cached = Load(secrets) ?? CreateAndSave(secrets);
            return _cached;
        }
    }

    /// <summary>Usuwa certyfikat - następne uruchomienie serwera utworzy nowy (klienci zobaczą nowy odcisk).</summary>
    public static void Reset(ISecretStore? secrets)
    {
        lock (Gate)
        {
            _cached = null;
            try { File.Delete(FilePath); } catch { }
            try { secrets?.Delete(SecretTarget); } catch { }
        }
    }

    /// <summary>Odcisk certyfikatu, którego używają działające serwery (null - jeszcze żaden nie startował).</summary>
    public static string? CurrentFingerprint
    {
        get { lock (Gate) return _cached == null ? null : Fingerprint(_cached); }
    }

    /// <summary>Odcisk SHA256 jak z <c>openssl x509 -fingerprint -sha256</c> (pary szesnastkowe z dwukropkami).</summary>
    public static string Fingerprint(X509Certificate2 cert) =>
        string.Join(":", cert.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2")));

    static X509Certificate2? Load(ISecretStore? secrets)
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            string? password = null;
            try { password = secrets?.Get(SecretTarget); } catch { }
            var cert = Open(File.ReadAllBytes(FilePath), password);
            if (!cert.HasPrivateKey || cert.NotAfter <= DateTime.Now.AddDays(30)) { cert.Dispose(); return null; }
            return cert;
        }
        catch
        {
            return null; // np. hasło zniknęło z magazynu - nowy certyfikat
        }
    }

    internal static X509Certificate2 Create()
    {
        using var rsa = RSA.Create(2048);
        string host = Environment.MachineName;
        var req = new CertificateRequest($"CN=Explorer3000 ({host})", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(host);
        san.AddDnsName(host + ".local");
        req.CertificateExtensions.Add(san.Build());
        return req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(5));
    }

    static X509Certificate2 CreateAndSave(ISecretStore? secrets)
    {
        using var fresh = Create();
        string? password = null;
        if (secrets != null)
        {
            try
            {
                password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
                secrets.Set(SecretTarget, "", password);
            }
            catch
            {
                password = null; // magazyn niedostępny - zostaje ochrona pliku
            }
        }
        var pfx = fresh.Export(X509ContentType.Pfx, password);
        Directory.CreateDirectory(FolderPath);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(FolderPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, pfx);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, FilePath, true);
        return Open(pfx, password);
    }

    /// <summary>
    /// Windows: klucz musi być w magazynie kluczy użytkownika (Schannel nie umie kluczy ulotnych), Linux: ulotny.
    /// </summary>
    static X509Certificate2 Open(byte[] pfx, string? password) =>
        new(pfx, password, OperatingSystem.IsWindows()
            ? X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable
            : X509KeyStorageFlags.EphemeralKeySet);
}
