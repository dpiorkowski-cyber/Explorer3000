using System.Net;
using System.Net.Sockets;
using Explorer3000.Services;

namespace Explorer3000.Core.Tests;

/// <summary>Magazyn haseł w pamięci (jak w odzyskanych programach testowych): opcjonalnie z listą wpisów.</summary>
sealed class MemSecretStore(bool listable = true, bool ownExists = true) : ISecretStore
{
    public readonly Dictionary<string, (string User, string Secret)> Data = new(StringComparer.OrdinalIgnoreCase);
    public int GetCalls;
    public bool ThrowOnList, IgnoreDelete;
    public int Count { get { lock (Data) return Data.Count; } }

    public string? Get(string target) { lock (Data) { GetCalls++; return Data.TryGetValue(target, out var v) ? v.Secret : null; } }
    public void Set(string target, string user, string secret) { lock (Data) Data[target] = (user, secret); }
    public void Delete(string target) { lock (Data) if (!IgnoreDelete) Data.Remove(target); }
    public bool Exists(string target) { lock (Data) return ownExists ? Data.ContainsKey(target) : Get(target) != null; }

    public IReadOnlyList<SecretEntry>? List()
    {
        if (ThrowOnList) throw new InvalidOperationException("lista niedostępna");
        lock (Data) return listable ? Data.Select(kv => new SecretEntry(kv.Key, kv.Value.User)).ToList() : null;
    }
}

static class TestPorts
{
    /// <summary>Wolny port na 127.0.0.1 (zamiast stałych portów z odzyskanych programów).</summary>
    public static int Free()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
