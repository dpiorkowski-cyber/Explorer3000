using System.Net;
using System.Security.Cryptography.X509Certificates;
using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Android: zaślepka strony HTTPS (kompilowana tylko w celu net10.0-android, zamiast HttpsShareServer.cs). Kestrel
/// (ASP.NET Core) nie działa na Androidzie; serwer HTTPS dla telefonu to osobny krok.
/// Ten sam publiczny kształt, co prawdziwa klasa, żeby ShareManager i SharePage kompilowały się bez zmian.
/// </summary>
public sealed class HttpsShareServer : IAsyncDisposable
{
    // Te same stałe co w HttpsShareServer.cs / HttpsShareServer.Dav.cs (adresy w ShareManager).
    public const string DavPrefix = "/dav";
    public const string CertificateAsset = "certyfikat.cer";

    // Kod dla telewizora (ShareManager.NewTvCode) - strona nigdy nie działa, więc kod nie ma czego otwierać.
    public TimeSpan TvCodeLifetime { get; set; } = TimeSpan.FromMinutes(10);
    public const int TvCodeMaxFailures = 10;
    public (string Code, DateTime UntilUtc) NewTvCode() =>
        throw new ShareException(L.T("Strona HTTPS nie jest jeszcze dostępna na Androidzie."));

    public static Func<string, int, byte[]?>? Thumbnailer { get; set; }

    public ShareLog Log { get; }
    public LoginGuard Guard { get; } = new();
    public string Key { get; } = SharePasswords.Generate(20);

    public HttpsShareServer(SharedFolder share, string? password, X509Certificate2 cert, ShareLog? log = null)
    {
        Log = log ?? new ShareLog();
    }

    public bool IsRunning => false;

    public int ActiveConnections => 0;

    public Task StartAsync(IPAddress? bind = null) =>
        throw new ShareException(L.T("Strona HTTPS nie jest jeszcze dostępna na Androidzie."));

    public Task StopAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    internal static (string Type, bool Inline) ContentType(string name) => ("application/octet-stream", false);
}
