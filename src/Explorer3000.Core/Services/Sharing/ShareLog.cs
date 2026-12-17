using System.Net;
using System.Security.Cryptography;

namespace Explorer3000.Services.Sharing;

public enum ShareEventKind { Started, Stopped, Connected, Disconnected, LoggedIn, LoginFailed, Blocked, Rejected, Transfer, Error }

/// <summary>Wpis dziennika udostępnienia (pokazywany w oknie „Dziennik połączeń”).</summary>
public sealed record ShareEvent(DateTime Time, ShareEventKind Kind, string? Client, string Text);

/// <summary>Dziennik w pamięci (ostatnie 500 wpisów) jednego udostępnienia. Bezpieczny wątkowo.</summary>
public sealed class ShareLog
{
    const int Max = 500;
    readonly LinkedList<ShareEvent> _items = new();

    public event Action<ShareEvent>? Added;

    public void Add(ShareEventKind kind, IPAddress? client, string text)
    {
        var e = new ShareEvent(DateTime.Now, kind, client?.ToString(), text);
        lock (_items)
        {
            _items.AddLast(e);
            if (_items.Count > Max) _items.RemoveFirst();
        }
        try { Added?.Invoke(e); } catch { }
    }

    public IReadOnlyList<ShareEvent> Items
    {
        get { lock (_items) return _items.ToList(); }
    }
}

/// <summary>
/// Ochrona przed zgadywaniem hasła: po złym haśle opóźnienie (rosnące, do 5 s), po 5 złych próbach w ciągu
/// 10 minut adres zablokowany na 15 minut. Jedno na udostępnienie.
/// </summary>
public sealed class LoginGuard
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan BlockTime = TimeSpan.FromMinutes(15);

    readonly Dictionary<IPAddress, (List<DateTime> Failures, DateTime BlockedUntil)> _state = new();
    readonly Func<DateTime> _now;

    public LoginGuard(Func<DateTime>? now = null) => _now = now ?? (() => DateTime.UtcNow);

    public bool IsBlocked(IPAddress ip)
    {
        lock (_state) return _state.TryGetValue(Norm(ip), out var s) && s.BlockedUntil > _now();
    }

    /// <summary>Zapisuje nieudaną próbę; zwraca opóźnienie odpowiedzi i czy adres został właśnie zablokowany.</summary>
    public (TimeSpan Delay, bool Blocked) Failed(IPAddress ip)
    {
        var now = _now();
        lock (_state)
        {
            ip = Norm(ip);
            if (!_state.TryGetValue(ip, out var s)) s = (new List<DateTime>(), DateTime.MinValue);
            s.Failures.RemoveAll(t => now - t > Window);
            s.Failures.Add(now);
            bool blocked = false;
            if (s.Failures.Count >= MaxFailures && s.BlockedUntil <= now)
            {
                s.BlockedUntil = now + BlockTime;
                s.Failures.Clear();
                blocked = true;
            }
            _state[ip] = s;
            int n = Math.Max(1, s.Failures.Count);
            return (TimeSpan.FromSeconds(Math.Min(5, n)), blocked);
        }
    }

    public void Succeeded(IPAddress ip)
    {
        lock (_state)
        {
            ip = Norm(ip);
            if (_state.TryGetValue(ip, out var s)) s.Failures.Clear();
        }
    }

    static IPAddress Norm(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
}

public static class SharePasswords
{
    // Bez znaków mylących na telefonie i telewizorze (0/O, 1/l/I) i bez znaków specjalnych (klawiatura pilota).
    const string Alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>Losowe hasło (domyślnie 16 znaków ≈ 93 bity) - wygodne do przepisania.</summary>
    public static string Generate(int length = 16)
    {
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }

    /// <summary>Porównanie w stałym czasie (bez zdradzania długości wspólnego początku).</summary>
    public static bool Matches(string? expected, string? given)
    {
        if (expected == null || given == null) return false;
        var a = System.Text.Encoding.UTF8.GetBytes(expected);
        var b = System.Text.Encoding.UTF8.GetBytes(given);
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(a), SHA256.HashData(b));
    }
}
