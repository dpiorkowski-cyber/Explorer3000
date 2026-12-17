using System.Net;
using System.Security.Cryptography.X509Certificates;
using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Android: zaślepka strony HTTPS (kompilowana tylko w celu net10.0-android, zamiast HttpsShareServer.cs). Kestrel
/// (ASP.NET Core) nie działa na Androidzie; serwer HTTPS dla telefonu to osobny krok (docs/HANDOFF-android.md).
/// Ten sam publiczny kształt, co prawdziwa klasa, żeby ShareManager i SharePage kompilowały się bez zmian.
/// </summary>
public sealed class HttpsShareServer : IAsyncDisposable
{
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
