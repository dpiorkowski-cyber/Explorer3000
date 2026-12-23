namespace Explorer3000.Services;

/// <summary>Przyczyna błędu polecenia <c>tailscale file …</c> (rozpoznana w wyjściu błędów).</summary>
public enum TaildropProblem { Other, AccessDenied, NotRunning, NotConnected, NoStorage, UnknownTarget }

/// <summary>Urządzenie Tailscale, które może odebrać pliki (Taildrop).</summary>
public sealed record TaildropTarget(string Address, string Name, bool Online, string Detail);

/// <summary>
/// Taildrop (wysyłanie plików między urządzeniami w sieci Tailscale). Wyjście <c>tailscale file cp --targets</c>:
/// wiersz na urządzenie, <c>adres\tnazwa[\tstan]</c>, np. <c>100.101.1.2\ttelefon\toffline; last seen 2h ago</c>.
/// </summary>
public static class Taildrop
{
    public static List<TaildropTarget> ParseTargets(string output)
    {
        var list = new List<TaildropTarget>();
        foreach (var raw in output.Split('\n'))
        {
            var f = raw.TrimEnd('\r').Split('\t');
            if (f.Length < 2 || f[0].Trim().Length == 0 || f[1].Trim().Length == 0) continue;
            var detail = f.Length > 2 ? f[2].Trim() : "";
            bool online = detail.Length == 0 || !(detail.StartsWith("offline", StringComparison.OrdinalIgnoreCase) || detail.StartsWith("unknown", StringComparison.OrdinalIgnoreCase));
            list.Add(new TaildropTarget(f[0].Trim(), f[1].Trim(), online, detail));
        }
        return list.OrderByDescending(t => t.Online).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Przyczyna z wyjścia błędów tailscale (sprawdzone na tailscale 1.9x: brak usługi, usługa bez zalogowania,
    /// usługa bez folderu stanu, urządzenie spoza sieci).
    /// </summary>
    public static TaildropProblem Classify(string stderr)
    {
        if (IsAccessDenied(stderr)) return TaildropProblem.AccessDenied;
        bool Has(string s) => stderr.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("Failed to connect to local Tailscale daemon") || Has("tailscaled.service not running") || Has("tailscaled.sock: connect"))
            return TaildropProblem.NotRunning;
        if (Has("not connected to the tailnet") || Has("Logged out") || Has("NeedsLogin")) return TaildropProblem.NotConnected;
        if (Has("no storage directory") || Has("Taildrop disabled")) return TaildropProblem.NoStorage;
        if (Has("not in your Tailnet") || Has("unknown target")) return TaildropProblem.UnknownTarget;
        return TaildropProblem.Other;
    }

    /// <summary>Błąd uprawnień (użytkownik nie jest operatorem tailscaled) - wtedy podpowiedź z poleceniem.</summary>
    public static bool IsAccessDenied(string stderr) =>
        stderr.Contains("access denied", StringComparison.OrdinalIgnoreCase) || stderr.Contains("permission denied", StringComparison.OrdinalIgnoreCase)
        || stderr.Contains("--operator", StringComparison.Ordinal);
}
