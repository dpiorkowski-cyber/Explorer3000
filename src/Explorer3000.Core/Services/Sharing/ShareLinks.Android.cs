using System.Net;
using Explorer3000.Models;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Android: zaślepka jednorazowych linków (kompilowana tylko w celu net10.0-android, zamiast ShareLinks.cs). Serwer
/// linków to Kestrel, którego na Androidzie nie ma - tak jak strona HTTPS (<see cref="HttpsShareServer"/>). Ten sam
/// publiczny kształt, żeby reszta Core (HostsVault, ShareEdit) kompilowała się bez zmian; linków na telefonie nie ma.
/// </summary>
public static class ShareLinks
{
    public const int DefaultPort = 8444;

    static List<ShareLink> _links = new();
    static int _port = DefaultPort;

    public static ShareLog Log { get; } = new();

#pragma warning disable CS0067 // zdarzenie z publicznego kształtu - na Androidzie nigdy nie zachodzi
    public static event Action? Changed;
#pragma warning restore CS0067

    public static int Port => _port;

    public static void Install(List<ShareLink> links, int port)
    {
        _links = links;
        _port = port is >= 1024 and <= 65535 ? port : DefaultPort;
    }

    public static IReadOnlyList<ShareLink> Active => _links.Where(l => l.IsActive(DateTime.UtcNow)).ToList();

    public static bool IsRunning => false;

    public static bool CanLink(string? path) => false;

    public static string? Url(ShareLink l, IReadOnlyList<LanAddress>? lan = null) => null;

    public static Task<ShareLink> CreateAsync(string path, TimeSpan valid, int maxDownloads, IPAddress? bind = null) =>
        throw new ShareException(L.T("Strona HTTPS nie jest jeszcze dostępna na Androidzie."));

    public static void Revoke(string id) => _links.RemoveAll(l => l.Id == id);

    public static bool Prune() => false;

    public static Task SecretsCleanup { get; private set; } = Task.CompletedTask;

    public static bool LoadSecrets(bool unlock = false) => false;

    public static (string Text, bool Locked)? CopyUnavailable(ShareLink l, IReadOnlyList<LanAddress>? lan = null) => null;

    public static Task StartIfNeededAsync() => Task.CompletedTask;

    public static Task StopAsync() => Task.CompletedTask;
}
