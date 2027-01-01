using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Linux.Services;

/// <summary>Punkt montowania widoczny w "Ten komputer" i na pasku bocznym.</summary>
/// <param name="Cloud">Dysk w chmurze zamontowany przez rclone (albo google-drive-ocamlfuse, onedriver) - trafia do „Chmura”.</param>
/// <param name="Source">Źródło z /proc/mounts, np. <c>gdrive:</c> (zdalny dysk rclone).</param>
/// <param name="Image">Plik, gdy to otwarty obraz dysku, a nie prawdziwy dysk.</param>
public sealed record MountInfo(string Name, string Root, string Type, long Free, long Total, bool Removable, bool Network = false, bool Cloud = false, string Source = "", string FsType = "",
    string? Image = null);

/// <summary>
/// Udział podłączony przez gvfs (menedżer plików Minta, <c>gio mount</c>): katalog w
/// <c>/run/user/&lt;uid&gt;/gvfs</c>, np. <c>smb-share:server=nas,share=dane</c>.
/// </summary>
public sealed record GvfsMount(string Name, string Path, string Uri)
{
    /// <summary>Konto w chmurze z „Kont online” (Google Drive, OneDrive) - trafia do „Chmura”, nie do „Sieć”.</summary>
    public bool Cloud => Uri.StartsWith("google-drive://", StringComparison.OrdinalIgnoreCase) ||
                         Uri.StartsWith("onedrive://", StringComparison.OrdinalIgnoreCase);
}

public static class Gvfs
{
    public static string Root => Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? $"/run/user/{Uid()}", "gvfs");

    /// <summary>Ścieżka leży w gvfs (zdalna - nie sprawdzamy jej na wątku okna).</summary>
    public static bool Contains(string path) => path.StartsWith(Root + "/", StringComparison.Ordinal);

    /// <summary>Udział, w którym leży ścieżka, jest podłączony (sprawdza tylko lokalny katalog gvfs, bez łączenia z serwerem).</summary>
    public static bool IsMounted(string path)
    {
        if (!Contains(path)) return false;
        var id = path[(Root.Length + 1)..].Split('/')[0];
        try { return Directory.EnumerateDirectories(Root).Any(d => Path.GetFileName(d) == id); }
        catch { return false; }
    }

    /// <summary>Podłączone udziały gvfs. Samo listowanie katalogu gvfs nie łączy z serwerami.</summary>
    public static List<GvfsMount> List()
    {
        var list = new List<GvfsMount>();
        try
        {
            if (!Directory.Exists(Root)) return list;
            foreach (var dir in Directory.EnumerateDirectories(Root))
            {
                var id = Path.GetFileName(dir);
                var (name, uri) = Describe(id);
                list.Add(new GvfsMount(name, dir, uri));
            }
        }
        catch { }
        return list.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary><c>smb-share:server=nas,share=dane</c> → („dane (nas)”, <c>smb://nas/dane</c>).</summary>
    public static (string Name, string Uri) Describe(string id)
    {
        int colon = id.IndexOf(':');
        if (colon < 0) return (id, "");
        var scheme = id[..colon];
        var props = id[(colon + 1)..].Split(',')
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        props.TryGetValue("server", out var server);
        props.TryGetValue("host", out var host);
        props.TryGetValue("share", out var share);
        props.TryGetValue("user", out var user);
        host ??= server ?? "";
        // Konta online: google-drive:host=example.com,user=jan → „Google Drive (jan@example.com)”.
        if (scheme is "google-drive" or "onedrive")
        {
            var account = user != null ? $"{user}@{host}" : host;
            return ($"{(scheme == "google-drive" ? "Google Drive" : "OneDrive")} ({account})", $"{scheme}://{account}");
        }
        var proto = scheme switch { "smb-share" or "smb-server" => "smb", "dav" => "dav", _ => scheme };
        var uri = $"{proto}://{(user != null ? user + "@" : "")}{host}{(share != null ? "/" + share : "")}";
        var name = share != null ? $"{share} ({host})" : $"{host} ({proto.ToUpperInvariant()})";
        return (name, uri);
    }

    /// <summary>
    /// Podłącza adres (<c>smb://serwer/udział</c>) przez <c>gio mount</c>. Gdy podano użytkownika, odpowiedzi
    /// na pytania gio (użytkownik, domena, hasło) idą przez wejście; bez użytkownika - logowanie anonimowe
    /// albo hasło zapamiętane w pęku kluczy. Null = podłączono, inaczej komunikat gio.
    /// </summary>
    public static async Task<string?> MountAsync(string uri, string? user, string? domain, string? password)
    {
        try
        {
            // smb://jan@serwer/udział: gio nie pyta wtedy o użytkownika, więc odpowiedzi na wejściu by się przesunęły
            // (domena = nazwa, hasło = WORKGROUP). Nazwa z adresu idzie do pytań, adres jest bez niej.
            int scheme = uri.IndexOf("://", StringComparison.Ordinal);
            if (scheme > 0)
            {
                var rest = uri[(scheme + 3)..];
                int slash = rest.IndexOf('/');
                var authority = slash < 0 ? rest : rest[..slash];
                int at = authority.LastIndexOf('@');
                if (at > 0)
                {
                    var fromUri = Uri.UnescapeDataString(authority[..at].Split(':')[0]);
                    if (string.IsNullOrEmpty(user)) user = fromUri;
                    uri = uri[..(scheme + 3)] + rest[(at + 1)..];
                }
            }
            var psi = new System.Diagnostics.ProcessStartInfo("gio")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("mount");
            if (string.IsNullOrEmpty(user)) psi.ArgumentList.Add("--anonymous");
            psi.ArgumentList.Add(uri);
            using var p = System.Diagnostics.Process.Start(psi)!;
            if (!string.IsNullOrEmpty(user))
            {
                await p.StandardInput.WriteLineAsync(user);
                await p.StandardInput.WriteLineAsync(domain ?? "WORKGROUP");
                await p.StandardInput.WriteLineAsync(password ?? "");
            }
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var err = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            await outTask;
            if (p.ExitCode == 0 || err.Contains("already mounted", StringComparison.OrdinalIgnoreCase)) return null;
            // Serwer odrzucił dane: gio pyta drugi raz, wejście już zamknięte - kończy się bez opisu (kod 2).
            if (err.Trim().Length == 0)
                return string.IsNullOrEmpty(user)
                    ? L.T("Serwer wymaga logowania - podaj użytkownika i hasło.")
                    : L.T("Serwer odrzucił użytkownika albo hasło. Udział Windows: konto Windows tamtego komputera (przy koncie Microsoft adres e-mail i hasło konta, nie PIN) albo osobne konto do udziałów z Explorer3000 (szczegóły udziału na Windows pokazują je i kopiują). Po 10 złych próbach Windows blokuje konto na ok. 10 minut - wtedy nie wchodzi nawet dobre hasło.");
            var msg = err.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? L.T($"Program gio zgłosił błąd i nie podał przyczyny (kod {p.ExitCode}). Spróbuj jeszcze raz.");
            return msg.Replace("gio: ", "");
        }
        catch (Exception ex)
        {
            return L.T($"Nie udało się uruchomić gio (pakiet gvfs): {ex.Message}");
        }
    }

    /// <summary><c>smb://[użytkownik@]serwer/udział/…</c> → (<c>smb://[użytkownik@]serwer/</c>, „udział”); bez udziału null.</summary>
    public static (string Server, string Share)? SplitShare(string uri)
    {
        if (!uri.StartsWith("smb://", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = uri[6..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        string share;
        try { share = Uri.UnescapeDataString(parts[1]); }
        catch { share = parts[1]; }
        return ("smb://" + parts[0] + "/", share);
    }

    /// <summary>
    /// Udziały serwera SMB (bez ukrytych <c>…$</c>): podłączenie samego serwera (gość, pęk kluczy albo podane
    /// konto) i <c>gio list</c>. Null - serwer nie pokazał listy (np. Windows bez zalogowania).
    /// </summary>
    public static async Task<List<string>?> SharesAsync(string serverUri, string? user, string? password)
    {
        bool wasMounted = PathFor(serverUri) != null;
        try { return await ListSharesAsync(serverUri, user, password); }
        finally
        {
            // Serwer podłączony tylko po listę - bez śladu wśród podłączeń.
            if (!wasMounted)
                // Odłączanie może dopisywać dane na serwer - dłuższy limit niż dla zapytań.
                await Task.Run(() => ProcessCapture.Run("gio", ["mount", "-u", ForGio(serverUri)], TimeSpan.FromMinutes(2)));
        }
    }

    static async Task<List<string>?> ListSharesAsync(string serverUri, string? user, string? password)
    {
        bool mounted = string.IsNullOrEmpty(user)
            ? await TryMountQuietAsync(serverUri)
            : await MountAsync(serverUri, user, null, password) == null;
        if (!mounted) return null;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("gio")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("list");
            psi.ArgumentList.Add(ForGio(serverUri));
            using var p = System.Diagnostics.Process.Start(psi)!;
            var err = p.StandardError.ReadToEndAsync();
            var output = await p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(20_000))
            {
                try { p.Kill(); } catch { }
                return null;
            }
            await err;
            if (p.ExitCode != 0) return null;
            return output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.EndsWith('$'))
                .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Podłączenie bez pytań: hasło zapamiętane w pęku kluczy (np. przez Nemo) albo udział dostępny dla gościa.
    /// Gdy gio zapyta o użytkownika, wejście jest zamknięte i podłączenie się nie udaje - wtedy okno logowania.
    /// </summary>
    public static async Task<bool> TryMountQuietAsync(string uri)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("gio")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("mount");
            psi.ArgumentList.Add(ForGio(uri));
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(20_000))
            {
                try { p.Kill(); } catch { }
                return false;
            }
            await Task.WhenAll(err, output);
            return p.ExitCode == 0 || err.Result.Contains("already mounted", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Adres dla gio: nazwy ze spacjami i polskimi znakami zakodowane (już zakodowany adres bez zmian).</summary>
    public static string ForGio(string uri)
    {
        int s = uri.IndexOf("://", StringComparison.Ordinal);
        if (s < 0 || uri.Contains('%')) return uri;
        var rest = uri[(s + 3)..];
        var parts = rest.Split('/');
        for (int i = 1; i < parts.Length; i++) parts[i] = Uri.EscapeDataString(parts[i]);
        return uri[..(s + 3)] + string.Join('/', parts);
    }

    static readonly System.Text.RegularExpressions.Regex SmbShareDir =
        new(@"/gvfs/smb-share:[^/'""\s]+", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Błąd operacji na udziale SMB z gvfs, który wygląda na zerwaną sesję (np. hasło zmienione na serwerze - Windows zamyka
    /// sesje, a gvfs przy każdej operacji łączy się ponownie STARYM hasłem, aż Windows zablokuje konto po 10 złych próbach).
    /// Sprawdza katalog główny udziału; gdy i on nie odpowiada, odłącza udział (koniec prób) i zwraca zrozumiały opis.
    /// Null = to nie to (np. niedozwolona nazwa pliku na udziale Windows też daje „Invalid argument”) - pokaż zwykły błąd.
    /// </summary>
    public static async Task<string?> ExplainStaleShareAsync(string message, string? path = null)
    {
        // Windows jako serwer: „Invalid argument”, Samba: „Permission denied” (.NET: „Access … is denied”).
        string[] signs = ["Invalid argument", "Input/output error", "Permission denied", "is denied", "Connection"];
        if (!signs.Any(x => message.Contains(x, StringComparison.OrdinalIgnoreCase))) return null;
        var m = SmbShareDir.Match(path ?? "");
        if (!m.Success) m = SmbShareDir.Match(message);
        if (!m.Success) return null;
        var root = Root + m.Value["/gvfs".Length..];
        var probe = Task.Run(() => Directory.EnumerateFileSystemEntries(root).Take(1).Count());
        try
        {
            if (await Task.WhenAny(probe, Task.Delay(8000)) == probe && probe.Status == TaskStatus.RanToCompletion) return null;
        }
        catch { }
        await UnmountAsync(root);
        string Part(string key)
        {
            var x = System.Text.RegularExpressions.Regex.Match(m.Value, key + "=([^,]+)");
            return x.Success ? Uri.UnescapeDataString(x.Groups[1].Value) : "?";
        }
        return L.T($"Udział {Part("share")} na {Part("server")} przestał przyjmować połączenie - zwykle po zmianie hasła na serwerze albo zamknięciu sesji.\n\nUdział odłączono, żeby kolejne próby starym hasłem nie zablokowały konta (Windows blokuje je na ok. 10 minut po 10 złych próbach). Otwórz udział ponownie i wpisz aktualne hasło.");
    }

    /// <summary>Odłącza udział gvfs (<c>gio mount -u</c>). Null = gotowe.</summary>
    public static async Task<string?> UnmountAsync(string path)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("gio") { RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add("mount");
            psi.ArgumentList.Add("-u");
            psi.ArgumentList.Add(path);
            using var p = System.Diagnostics.Process.Start(psi)!;
            var err = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? null : err.Trim().Replace("gio: ", "");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Katalog gvfs dla podłączonego adresu (po <see cref="MountAsync"/>), null gdy nie znaleziono.</summary>
    public static string? PathFor(string uri)
    {
        var want = WithoutUser(uri);
        return List().FirstOrDefault(m => WithoutUser(m.Uri).Equals(want, StringComparison.OrdinalIgnoreCase))?.Path;
    }

    /// <summary>Folder w katalogu gvfs → adres udziału SMB i ścieżka w nim, także gdy udział jest odłączony; null - to nie SMB.</summary>
    public static (string Share, string Sub)? ShareOf(string path)
    {
        if (!Contains(path)) return null;
        var parts = path[(Root.Length + 1)..].TrimEnd('/').Split('/', 2);
        if (!parts[0].StartsWith("smb-share:", StringComparison.Ordinal)) return null;
        var uri = Describe(parts[0]).Uri;
        return uri.Count(c => c == '/') < 3 ? null : (uri, parts.Length > 1 ? parts[1] : "");
    }

    /// <summary><c>smb://jan@nas/dane/</c> → <c>smb://nas/dane</c> (do porównań).</summary>
    public static string WithoutUser(string uri)
    {
        int s = uri.IndexOf("://", StringComparison.Ordinal);
        if (s < 0) return uri.TrimEnd('/');
        var rest = uri[(s + 3)..];
        int at = rest.IndexOf('@');
        int slash = rest.IndexOf('/');
        if (at >= 0 && (slash < 0 || at < slash)) rest = rest[(at + 1)..];
        return (uri[..(s + 3)] + rest).TrimEnd('/');
    }

    [System.Runtime.InteropServices.DllImport("libc")]
    static extern uint getuid();

    internal static uint Uid()
    {
        try { return getuid(); } catch { return 1000; }
    }
}

public static class Mounts
{
    static readonly HashSet<string> IgnoredFs = new(StringComparer.OrdinalIgnoreCase)
    {
        "proc", "sysfs", "tmpfs", "devtmpfs", "devpts", "cgroup", "cgroup2", "pstore", "bpf", "securityfs",
        "debugfs", "tracefs", "configfs", "fusectl", "mqueue", "hugetlbfs", "squashfs", "overlay", "autofs",
        "binfmt_misc", "efivarfs", "nsfs", "ramfs", "rpc_pipefs", "fuse.portal", "fuse.gvfsd-fuse", "nsfs",
    };

    static readonly string[] IgnoredPrefixes = { "/proc", "/sys", "/dev", "/snap", "/boot", "/var/lib/docker", "/var/snap" };

    /// <summary>Systemy plików dysków w chmurze (FUSE): rclone, google-drive-ocamlfuse, onedriver.</summary>
    static readonly HashSet<string> CloudFs = new(StringComparer.OrdinalIgnoreCase)
    {
        "fuse.rclone", "rclone", "fuse.google-drive-ocamlfuse", "fuse.onedriver",
    };

    sealed record Space(bool Ready, long Free, long Total);

    static readonly HungRead<Space> Remote = new();

    static Space Measure(string root)
    {
        var d = new DriveInfo(root);
        if (!d.IsReady) return new Space(false, 0, 0);
        long free = 0, total = 0;
        try
        {
            free = d.AvailableFreeSpace;
            total = d.TotalSize;
        }
        catch { }
        return new Space(true, free, total);
    }

    public static List<MountInfo> List()
    {
        var list = new List<MountInfo>();
        var table = MountTable.Read();
        var entries = new Dictionary<string, MountLine>(StringComparer.Ordinal);
        foreach (var e in table) entries[e.Root] = e; // ostatni wpis wygrywa (montowanie na wierzchu)
        // Ten sam dysk w kilku miejscach (podwolumeny btrfs: /home, /root, /var/log…) - tylko najpłytszy punkt.
        var duplicates = MountTable.Duplicates(table);
        // Udziały i chmury pytane naraz: cztery wolne po kolei wstrzymałyby listę na 8 s, a z nią dysk podłączony przed chwilą.
        var remote = entries.Values.Where(e => MountTable.IsNetwork(e.FsType) && !IgnoredFs.Contains(e.FsType)).ToDictionary(e => e.Root, e =>
            Task.Factory.StartNew(() => Remote.TryRead(e.Root, () => Measure(e.Root), out var s) ? s : null,
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default), StringComparer.Ordinal);
        foreach (var entry in entries.Values)
        {
            try
            {
                var root = entry.Root;
                var format = entry.FsType;
                if (duplicates.Contains(root)) continue;
                // Najpierw to, co da się odrzucić bez pytania dysku.
                if (IgnoredFs.Contains(format)) continue;
                if (IgnoredPrefixes.Any(p => root == p || root.StartsWith(p + "/"))) continue;
                if ((root == "/run" || root.StartsWith("/run/")) && !root.StartsWith("/run/media/")) continue;
                if (root is "/tmp" or "/var/tmp" or "/dev/shm") continue;
                // Udział, który nie odpowiada, wypada z listy - reszta dysków pokazuje się normalnie.
                var space = remote.TryGetValue(root, out var asked) ? asked.Result : Measure(root);
                if (space is not { Ready: true }) continue;
                bool cloud = CloudFs.Contains(format);
                // Chmura bez limitu (np. Proton przez rclone) zgłasza rozmiar 0 - i tak ją pokazujemy.
                if (space.Total <= 0 && !cloud) continue;

                bool removable = !cloud && (root.StartsWith("/media/") || root.StartsWith("/run/media/"));
                bool network = !cloud && MountTable.IsNetwork(format);
                var image = network || cloud || root == "/" ? null : DiskImages.FileOf(entry.Source);
                string type = root == "/" ? "System" : image != null ? L.T("Obraz dysku") : cloud ? L.T("Chmura") : removable ? L.T("Dysk wymienny") : network ? L.T("Udział sieciowy") : L.T("Dysk lokalny");
                string folder = Path.GetFileName(root.TrimEnd('/'));
                string name = root == "/" ? "System (/)" : cloud ? folder
                    : image != null ? DiskImages.MountedName(folder, entry.IsReadOnly) : $"{folder} ({root})";
                list.Add(new MountInfo(name, root, type, space.Free, space.Total, removable, network, cloud, entry.Source, format, image));
            }
            catch
            {
                // punkt montowania niedostępny
            }
        }
        return list.OrderBy(m => m.Root == "/" ? 0 : m.Removable ? 2 : 1).ThenBy(m => m.Root, StringComparer.Ordinal).ToList();
    }

    /// <summary>Punkt montowania, na którym leży ścieżka (najdłuższy pasujący).</summary>
    public static string MountRootOf(string path)
    {
        try
        {
            return MountTable.Roots()
                .Where(r => r == "/" || path == r.TrimEnd('/') || path.StartsWith(r.TrimEnd('/') + "/", StringComparison.Ordinal))
                .OrderByDescending(r => r.Length)
                .FirstOrDefault() ?? "/";
        }
        catch
        {
            return "/";
        }
    }
}

/// <summary>Rozszerzone atrybuty plików (xattr) przez libc.</summary>
public static class XAttr
{
    [DllImport("libc", SetLastError = true)]
    static extern nint getxattr(string path, string name, byte[]? value, nint size);

    [DllImport("libc", SetLastError = true)]
    static extern nint listxattr(string path, byte[]? list, nint size);

    [DllImport("libc", SetLastError = true)]
    static extern int removexattr(string path, string name);

    public static string? Get(string path, string name)
    {
        try
        {
            var n = getxattr(path, name, null, 0);
            if (n <= 0) return null;
            var buf = new byte[n];
            n = getxattr(path, name, buf, n);
            return n > 0 ? Encoding.UTF8.GetString(buf, 0, (int)n).TrimEnd('\0') : null;
        }
        catch
        {
            return null;
        }
    }

    public static List<string> Names(string path)
    {
        var result = new List<string>();
        try
        {
            var n = listxattr(path, null, 0);
            if (n <= 0) return result;
            var buf = new byte[n];
            n = listxattr(path, buf, n);
            if (n <= 0) return result;
            result.AddRange(Encoding.UTF8.GetString(buf, 0, (int)n).Split('\0', StringSplitOptions.RemoveEmptyEntries));
        }
        catch { }
        return result;
    }

    public static bool Remove(string path, string name)
    {
        try { return removexattr(path, name) == 0; }
        catch { return false; }
    }
}

/// <summary>
/// Analiza na Linuxie. Odpowiednik Mark-of-the-Web: atrybuty user.xdg.origin.url / user.xdg.referrer.url,
/// które przeglądarki (Chrome, Firefox) ustawiają na pobranych plikach. Kolumna "ADS" pokazuje liczbę xattr.
/// </summary>
public sealed class LinuxInspector : IFileInspector
{
    public AnalysisResult Quick(string path) => new()
    {
        HostUrl = XAttr.Get(path, "user.xdg.origin.url"),
        ReferrerUrl = XAttr.Get(path, "user.xdg.referrer.url"),
        AdsCount = XAttr.Names(path).Count,
        Signable = false,
    };

    public bool IsSignable(string path) => false;

    public SignatureInfo VerifySignature(string path) => new("", null, false, false, false, new List<string>(), 0);
}

/// <summary>Integracja z pulpitem: otwieranie plików, terminal, systemowy menedżer plików.</summary>
public static class Desktop
{
    public static string? Which(string exe)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static bool Run(string program, IEnumerable<string> args, string? workingDirectory = null)
    {
        try
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (workingDirectory != null && Directory.Exists(workingDirectory)) psi.WorkingDirectory = workingDirectory;
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Otwiera plik domyślnym programem (xdg-open).</summary>
    public static bool Open(string path) => Run("xdg-open", new[] { path });

    public static void OpenUrl(string url) => Run("xdg-open", new[] { url });

    /// <summary>
    /// Terminal: pierwszy znaleziony w kolejności <see cref="ScriptLaunch.TerminalOrder"/> (wybrany w ustawieniach,
    /// w KDE konsole, potem <see cref="SshCommand.LinuxTerminals"/>). x-terminal-emulator jest rozpoznawany po pliku,
    /// na który wskazuje (na Mincie gnome-terminal.wrapper → gnome-terminal), żeby użyć właściwej składni.
    /// </summary>
    public static (string Program, string Kind)? Terminal()
    {
        foreach (var t in ScriptLaunch.TerminalOrder(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"), App.Config?.PreferredTerminal))
        {
            var path = Which(t);
            if (path == null) continue;
            if (t != "x-terminal-emulator") return (path, t);
            try
            {
                var target = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true);
                if (target != null && SshCommand.KnownTerminal(Path.GetFileName(target.FullName)) is { } known && Which(known) is { } real)
                    return (real, known);
            }
            catch { }
            return (path, t);
        }
        return null;
    }

    public static string? TerminalName => Terminal()?.Kind;

    /// <summary>Terminale z listy znane w tym systemie (do wyboru w ustawieniach).</summary>
    public static List<string> InstalledTerminals() =>
        SshCommand.LinuxTerminals.Skip(1).Where(t => Which(t) != null).ToList();

    /// <summary>
    /// Czy da się uruchomić proces we własnej jednostce systemd użytkownika (systemd-run i działający menedżer
    /// użytkownika). Bez tego zostaje samo setsid.
    /// </summary>
    static bool UserSystemd
    {
        get
        {
            if (Which("systemd-run") == null) return false;
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return !string.IsNullOrEmpty(runtime) && File.Exists(Path.Combine(runtime, "systemd", "private"));
        }
    }

    /// <summary>
    /// Uruchamia program niezależnie od Explorer3000 (<see cref="ScriptLaunch.Detached"/>): własna jednostka systemd
    /// (gdy jest), nowa sesja, stdin z /dev/null, wyjście do <paramref name="log"/> albo /dev/null. Zamknięcie
    /// Explorer3000 (i terminala, z którego ruszył) nie zamyka takiego procesu. Zwrócony proces to sam program
    /// (wszystkie pośrednie robią exec). <paramref name="unit"/> - nazwa jednostki, gdy użyto systemd.
    /// </summary>
    public static Process StartDetached(IReadOnlyList<string> command, string? workingDirectory, string? log, string unitHint, out string? unit)
    {
        bool systemd = UserSystemd;
        int version = systemd ? SystemdVersion.Current.Get() : 0;
        unit = systemd && ScriptLaunch.FitsUnit(command, version) ? ScriptLaunch.UnitName(unitHint, Guid.NewGuid().ToString("N")[..8]) : null;
        var argv = ScriptLaunch.Detached(command, unit, log, version);
        var psi = new ProcessStartInfo(argv[0]) { UseShellExecute = false };
        foreach (var a in argv.Skip(1)) psi.ArgumentList.Add(a);
        if (workingDirectory != null && Directory.Exists(workingDirectory)) psi.WorkingDirectory = workingDirectory;
        return Process.Start(psi) ?? throw new InvalidOperationException(argv[0]);
    }

    /// <summary>Jak <see cref="StartDetached"/>, bez śledzenia; false = nie wystartował.</summary>
    public static bool RunDetached(IReadOnlyList<string> command, string? workingDirectory, string unitHint)
    {
        try
        {
            using var p = StartDetached(command, workingDirectory, null, unitHint, out _);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Otwiera terminal w folderze. Zwraca null albo powód, dla którego się nie udało (do pokazania).</summary>
    public static string? OpenTerminal(string dir)
    {
        if (Terminal() is not { } t) return L.T("Nie znaleziono programu terminala (np. gnome-terminal, xterm).");
        // Terminal startuje w tym folderze: bez prawa wejścia (x) proces w ogóle by nie ruszył.
        if (!CanEnter(dir)) return L.T($"Brak uprawnień do folderu:\n{dir}");
        try
        {
            using var p = StartDetached([t.Program], dir, null, t.Kind, out _);
            return null;
        }
        catch (Exception ex)
        {
            return L.T($"Nie udało się uruchomić terminala ({t.Kind}):\n{ex.Message}");
        }
    }

    /// <summary>Czy bieżący użytkownik może wejść do folderu (prawo x, jak <c>cd</c>).</summary>
    public static bool CanEnter(string dir)
    {
        try { return access(dir, 1 /* X_OK */) == 0; }
        catch { return Directory.Exists(dir); }
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    static extern int access(string path, int mode);

    /// <summary>
    /// Uruchamia polecenie (program i argumenty, bez powłoki) w nowym oknie terminala, niezależnym od Explorer3000.
    /// Z <paramref name="pause"/> okno po zakończeniu pokazuje kod wyjścia i czeka na Enter
    /// (z <paramref name="pauseOnlyOnError"/> tylko po błędzie). Zwraca null albo powód, dla którego się nie udało.
    /// </summary>
    public static string? RunInTerminal(IReadOnlyList<string> command, string dir, string title, bool pause = true, bool pauseOnlyOnError = false)
    {
        if (Terminal() is not { } t) return L.T("Nie znaleziono programu terminala (np. gnome-terminal, xterm).");
        var inner = pause ? ScriptLaunch.WithPauseAtEnd(command, pauseOnlyOnError) : command.ToList();
        var argv = new List<string> { t.Program };
        argv.AddRange(SshCommand.TerminalArgs(t.Kind, title, inner));
        try
        {
            using var p = StartDetached(argv, dir, null, t.Kind, out _);
            return null;
        }
        catch (Exception ex)
        {
            return L.T($"Nie udało się uruchomić terminala ({t.Kind}):\n{ex.Message}");
        }
    }

    static readonly string[] FileManagers = { "nemo", "nautilus", "dolphin", "thunar", "caja", "pcmanfm" };

    /// <summary>Systemowy menedżer plików (nie przez xdg-open, bo ten mógłby wskazywać na nas).</summary>
    public static bool OpenInSystemFileManager(string path)
    {
        var fm = FileManagers.FirstOrDefault(f => Which(f) != null);
        return fm != null && Run(fm, new[] { path });
    }

    /// <summary>
    /// Wyjście krótkiego polecenia, także zakończonego błędem; null, gdy się nie uruchomiło, nie skończyło w 15 s albo
    /// wyjścia nie dało się doczytać do końca. Do odczytu przed zapisem lepsze <see cref="Require"/>.
    /// </summary>
    public static string? Capture(string program, params string[] args) =>
        ProcessCapture.Run(program, args, TimeSpan.FromSeconds(15)) is { Complete: true } result ? result.Output.Trim() : null;

    /// <summary>Całe wyjście udanego polecenia, inaczej wyjątek (<see cref="ProcessCapture.Require"/>).</summary>
    public static string Require(string program, params string[] args) =>
        ProcessCapture.Require(program, args, TimeSpan.FromSeconds(15)).Trim();

    /// <summary>Uprawnienia w stylu ls: rwxr-xr-x.</summary>
    public static string Permissions(string path)
    {
        if (OperatingSystem.IsWindows()) return "";
        try
        {
            return PermissionRepair.Text(File.GetUnixFileMode(path));
        }
        catch
        {
            return "";
        }
    }
}

/// <summary>Wyszukiwanie po całym dysku przez plocate/locate (odpowiednik Everything).</summary>
public static class Locate
{
    public static string? Tool => Desktop.Which("plocate") ?? Desktop.Which("locate");

    /// <summary>Tworzy spis plików od razu, bez czekania na nocne zadanie systemu.</summary>
    public const string UpdateCommand = "sudo updatedb";

    /// <summary>Program jest, ale system nie zrobił jeszcze spisu plików.</summary>
    public sealed class NoDatabaseException(string message) : Exception(message);

    public static async Task<List<string>> SearchAsync(string text, int limit, CancellationToken ct)
    {
        var tool = Tool ?? throw new InvalidOperationException(L.T($"Brak plocate/locate. Zainstaluj: {SystemPackages.Hint(SystemPackages.Plocate)}"));
        var psi = new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["LANGUAGE"] = "en"; // błąd rozpoznajemy po tekście
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add("-l");
        psi.ArgumentList.Add(limit.ToString());
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(text);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(L.T($"Nie udało się uruchomić {tool}"));
        await using var reg = ct.Register(() =>
        {
            try { p.Kill(); } catch { }
        });
        var result = new List<string>();
        string? line;
        while ((line = await p.StandardOutput.ReadLineAsync(ct)) != null)
        {
            if (line.Length > 0) result.Add(line);
            if (result.Count >= limit) break;
        }
        // Brak wyników i błąd kończą się tym samym kodem, różni je tylko tekst błędu.
        if (result.Count == 0 && (await p.StandardError.ReadToEndAsync(ct)).Trim() is { Length: > 0 } error)
            throw error.Contains("No such file", StringComparison.Ordinal) ? new NoDatabaseException(error) : new InvalidOperationException(error);
        return result;
    }
}

/// <summary>Explorer3000 jako domyślny menedżer plików (xdg-mime, typ inode/directory).</summary>
public static class DefaultFileManager
{
    const string DesktopFile = "explorer3000.desktop";
    const string Mime = "inode/directory";

    /// <summary>Plik .desktop domyślnego menedżera; pusty: brak, null: nie udało się odczytać.</summary>
    public static string? CurrentDefault => Desktop.Capture("xdg-mime", "query", "default", Mime);

    public static bool IsEnabled => IsOurs(CurrentDefault);

    public static bool IsOurs(string? desktopFile) => string.Equals(desktopFile, DesktopFile, StringComparison.OrdinalIgnoreCase);

    public static void Enable(AppConfig cfg)
    {
        // Bez odczytu nie zmieniamy: przy wyłączaniu nie byłoby wiadomo, do czego wrócić.
        var current = CurrentDefault ?? throw new InvalidOperationException(L.T("Nie udało się odczytać obecnego domyślnego menedżera plików (xdg-mime). Spróbuj ponownie."));
        if (!string.IsNullOrEmpty(current) && !current.Equals(DesktopFile, StringComparison.OrdinalIgnoreCase))
            cfg.PreviousFileManager = current;
        EnsureDesktopEntry();
        MimeAssociations.SetSystemDefault(Mime, DesktopFile);
        TryActivationFile(FileManagerBus.EnsureActivationFile);
    }

    /// <summary>Plik aktywacji „Pokaż w folderze” (D-Bus): błąd zapisu nie blokuje ustawienia domyślnego menedżera.</summary>
    static void TryActivationFile(Action action)
    {
        try { action(); }
        catch (Exception ex) { ErrorLog.Write(ex, "FileManager1.service"); }
    }

    public static void Disable(AppConfig cfg)
    {
        var target = cfg.PreviousFileManager;
        if (string.IsNullOrEmpty(target) || target.Equals(DesktopFile, StringComparison.OrdinalIgnoreCase))
            target = new[] { "nemo.desktop", "org.gnome.Nautilus.desktop", "org.kde.dolphin.desktop", "thunar.desktop", "caja-folder-handler.desktop", "pcmanfm.desktop" }
                .FirstOrDefault(DesktopEntryExists) ?? "nemo.desktop";
        // Poprzednio domyślny mógł zostać odinstalowany - ważne, że to już nie my.
        MimeAssociations.SetSystemDefault(Mime, target, took: now => !now.Equals(DesktopFile, StringComparison.OrdinalIgnoreCase));
        TryActivationFile(FileManagerBus.RemoveActivationFile);
    }

    static bool DesktopEntryExists(string name)
    {
        var dirs = new[]
        {
            "/usr/share/applications", "/usr/local/share/applications",
            Path.Combine(KnownPaths.Profile, ".local/share/applications"),
        };
        return dirs.Any(d => File.Exists(Path.Combine(d, name)));
    }

    /// <summary>Pakiet .deb/AUR instaluje plik .desktop; przy wersji przenośnej tworzymy go w ~/.local.</summary>
    internal static void EnsureDesktopEntry()
    {
        if (DesktopEntryExists(DesktopFile)) return;
        var exe = Environment.ProcessPath ?? "explorer3000";
        var dir = Path.Combine(KnownPaths.Profile, ".local/share/applications");
        Directory.CreateDirectory(dir);
        var icon = Path.Combine(AppContext.BaseDirectory, "explorer3000.png");
        var comment = L.T("Eksplorator plików z obszarami roboczymi");
        // StartupNotify=false: gdy program już działa, drugi proces tylko pokazuje okno, a ikona przy myszy skakałaby dalej.
        // i18n: bez tłumaczenia - plik .desktop (klucze techniczne), tłumaczony jest tylko Comment
        File.WriteAllText(Path.Combine(dir, DesktopFile), $"""
            [Desktop Entry]
            Type=Application
            Name=Explorer3000
            Comment={comment}
            Exec={ExecQuoting.DesktopExec(exe)} %U
            Icon={icon}
            Terminal=false
            StartupNotify=false
            Categories=System;FileTools;FileManager;Utility;
            MimeType=inode/directory;
            """);
        Desktop.Capture("update-desktop-database", dir);
    }
}
