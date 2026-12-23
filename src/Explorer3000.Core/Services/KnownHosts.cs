using System.Security.Cryptography;
using System.Text;

namespace Explorer3000.Services;

/// <summary>Wynik sprawdzenia klucza hosta w known_hosts.</summary>
public enum HostKeyVerdict
{
    /// <summary>known_hosts nie zna tego hosta (albo zna go tylko z kluczami innego typu).</summary>
    Unknown,

    /// <summary>Ten sam klucz jest zapisany dla tego hosta.</summary>
    Trusted,

    /// <summary>Dla hosta zapisano inny klucz tego samego typu: przeinstalowany serwer albo podsłuch.</summary>
    Changed,

    /// <summary>Klucz oznaczony <c>@revoked</c>: nigdy się z nim nie łączymy.</summary>
    Revoked,
}

/// <param name="Known">Odciski zapisanych kluczy tego hosta tego samego typu (do ostrzeżenia przy zmianie).</param>
/// <param name="File">Plik, z którego pochodzi werdykt (Trusted / Changed / Revoked).</param>
public sealed record KnownHostsResult(HostKeyVerdict Verdict, List<string> Known, string? File);

/// <summary>
/// known_hosts w formacie OpenSSH: nazwy jawne, zahaszowane (<c>|1|sól|hash</c>, HashKnownHosts), wzorce z * ? i !,
/// <c>[host]:port</c> dla portów innych niż 22, znaczniki <c>@revoked</c> (odrzucamy) i <c>@cert-authority</c>
/// (pomijamy - SSH.NET nie sprawdza certyfikatów hosta). Ten sam plik czyta ssh w terminalu i Dolphin.
/// </summary>
public static class KnownHosts
{
    /// <summary>Nazwa hosta w known_hosts: <c>HostKeyAlias</c>, inaczej <c>host</c> dla portu 22, <c>[host]:port</c> dla innych.</summary>
    public static string EntryName(string host, int port, string? hostKeyAlias = null)
    {
        if (!string.IsNullOrEmpty(hostKeyAlias)) return hostKeyAlias.ToLowerInvariant();
        host = host.Trim().ToLowerInvariant();
        if (host.Length > 2 && host[0] == '[' && host[^1] == ']') host = host[1..^1];
        return port == 22 ? host : $"[{host}]:{port}";
    }

    /// <summary>Sprawdza klucz (blob) hosta w plikach (kolejność: pliki użytkownika, potem systemowe).</summary>
    public static KnownHostsResult Check(IEnumerable<string> files, string name, byte[] blob)
    {
        var type = SshAgent.KeyTypeOf(blob);
        var known = new List<string>();
        var entries = files.SelectMany(f => Read(f).Select(e => (File: f, Entry: e)))
            .Where(x => x.Entry.Marker != "@cert-authority" && HostMatches(x.Entry.Hosts, name)).ToList();
        // Unieważnienie wygrywa bez względu na kolejność wierszy i plików (jak w ssh): stary wiersz hosta zwykle zostaje.
        foreach (var (file, e) in entries)
            if (e.Marker == "@revoked" && e.Blob.AsSpan().SequenceEqual(blob))
                return new KnownHostsResult(HostKeyVerdict.Revoked, known, file);
        string? changedFile = null;
        foreach (var (file, e) in entries.Where(x => x.Entry.Marker != "@revoked"))
        {
            if (e.Blob.AsSpan().SequenceEqual(blob)) return new KnownHostsResult(HostKeyVerdict.Trusted, known, file);
            if (SshAgent.KeyTypeOf(e.Blob) == type)
            {
                known.Add(SshKeys.Fingerprint(e.Blob));
                changedFile ??= file;
            }
        }
        return changedFile != null
            ? new KnownHostsResult(HostKeyVerdict.Changed, known, changedFile)
            : new KnownHostsResult(HostKeyVerdict.Unknown, known, null);
    }

    /// <summary>
    /// Dopisuje klucz hosta (po zgodzie użytkownika). <paramref name="replace"/>: najpierw usuwa wiersze tego hosta z kluczem
    /// tego samego typu (zmieniony klucz), kopia w <c>known_hosts.old</c> jak przy <c>ssh-keygen -R</c>.
    /// </summary>
    public static void Add(string file, string name, byte[] blob, bool hash, bool replace = false)
    {
        var dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        // known_hosts bywa dowiązaniem (pliki konfiguracyjne w repozytorium): piszemy do celu, jak ssh.
        if (File.Exists(file) && File.ResolveLinkTarget(file, returnFinalTarget: true) is { } target) file = target.FullName;
        var type = SshAgent.KeyTypeOf(blob);
        var text = File.Exists(file) ? File.ReadAllText(file) : "";
        if (replace && text.Length > 0)
        {
            var kept = new List<string>();
            bool removed = false;
            foreach (var line in text.Split('\n'))
            {
                var e = ParseLine(line.TrimEnd('\r'));
                if (e != null && e.Marker == null && HostMatches(e.Hosts, name) && SshAgent.KeyTypeOf(e.Blob) == type)
                {
                    removed = true;
                    continue;
                }
                kept.Add(line);
            }
            if (removed)
            {
                File.Copy(file, file + ".old", overwrite: true);
                text = string.Join('\n', kept);
            }
        }
        if (text.Length > 0 && !text.EndsWith('\n')) text += "\n";
        text += $"{(hash ? HashName(name) : name)} {type} {Convert.ToBase64String(blob)}\n";
        var tmp = file + ".e3k-tmp";
        File.WriteAllText(tmp, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, file, overwrite: true);
    }

    /// <summary>Nazwa zahaszowana jak przy HashKnownHosts: <c>|1|base64(sól)|base64(HMAC-SHA1(sól, nazwa))</c>.</summary>
    public static string HashName(string name, byte[]? salt = null)
    {
        salt ??= RandomNumberGenerator.GetBytes(20);
        var mac = HMACSHA1.HashData(salt, Encoding.ASCII.GetBytes(name));
        return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(mac)}";
    }

    sealed record Entry(string? Marker, string Hosts, byte[] Blob);

    static IEnumerable<Entry> Read(string file)
    {
        string[] lines;
        try
        {
            if (!File.Exists(file)) yield break;
            lines = File.ReadAllLines(file);
        }
        catch
        {
            yield break;
        }
        foreach (var line in lines)
            if (ParseLine(line) is { } e) yield return e;
    }

    static Entry? ParseLine(string line)
    {
        var t = line.Trim();
        if (t.Length == 0 || t[0] == '#') return null;
        var parts = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        string? marker = null;
        if (parts[0].StartsWith('@'))
        {
            marker = parts[0].ToLowerInvariant();
            i = 1;
        }
        if (parts.Length < i + 3) return null;
        try
        {
            var blob = Convert.FromBase64String(parts[i + 2]);
            return SshAgent.KeyTypeOf(blob) == parts[i + 1] ? new Entry(marker, parts[i], blob) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Czy pole nazw (lista po przecinku albo nazwa zahaszowana) pasuje do nazwy; „!wzorzec” wyklucza.</summary>
    public static bool HostMatches(string hosts, string name)
    {
        if (hosts.StartsWith("|1|", StringComparison.Ordinal))
        {
            var p = hosts.Split('|');
            if (p.Length != 4) return false;
            try
            {
                var salt = Convert.FromBase64String(p[2]);
                return CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(p[3]), HMACSHA1.HashData(salt, Encoding.ASCII.GetBytes(name)));
            }
            catch
            {
                return false;
            }
        }
        bool matched = false;
        foreach (var raw in hosts.Split(','))
        {
            var pattern = raw.Trim().ToLowerInvariant();
            bool negate = pattern.StartsWith('!');
            if (negate) pattern = pattern[1..];
            if (!Wildcard(pattern, name)) continue;
            if (negate) return false;
            matched = true;
        }
        return matched;
    }

    static bool Wildcard(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t]))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
