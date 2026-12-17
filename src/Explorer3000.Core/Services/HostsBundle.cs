using System.Text.Json;
using System.Text.Json.Nodes;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Hasło z magazynu poświadczeń w paczce eksportu.</summary>
public sealed record BundleSecret(string Target, string User, string Secret);

/// <summary>Klucz SSH w paczce eksportu: nazwa pliku i treść (prywatny i publiczny).</summary>
public sealed record BundleKey(string FileName, string PrivateKey, string? PublicKey);

/// <summary>Zawartość paczki: baza hostów i (opcjonalnie) poświadczenia. Na dysk trafia tylko zaszyfrowana (<see cref="SecureBox"/>).</summary>
public sealed class HostsBundleContent
{
    public int Version { get; set; } = 1;
    public string App { get; set; } = "Explorer3000";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public HostsDatabase? Hosts { get; set; }
    public List<BundleSecret> Secrets { get; set; } = new();
    public List<BundleKey> Keys { get; set; } = new();

    /// <summary>
    /// Pełna kopia programu: config.json (obszary, synchronizacja, udostępnienia, ustawienia) albo null (starsze kopie).
    /// Hasła udostępnień są w <see cref="Secrets"/> (cele <c>explorer3000/share/…</c>). Starsze wersje programu pole pomijają.
    /// </summary>
    public JsonNode? Config { get; set; }
}

/// <summary>Co zrobić z hostem z importu, który już jest w bazie (to samo Id albo ten sam adres i nazwa).</summary>
public enum DuplicatePolicy { Skip, Replace, KeepBoth }

public sealed record MergeResult(int Added, int Replaced, int Skipped);

/// <summary>
/// Eksport, import i kopie zapasowe bazy hostów i poświadczeń.
/// Jawny eksport (JSON) zawiera tylko hosty - bez haseł i kluczy. Poświadczenia wychodzą wyłącznie w pliku
/// zaszyfrowanym hasłem (.e3kbak): kto go ma, a nie zna hasła, nie odczyta nic, łącznie z listą hostów.
/// </summary>
public static class HostsBundle
{
    public const string EncryptedExtension = ".e3kbak";
    public const string BackupPrefix = "explorer3000-hosty-";

    // ---------------------------------------------------------- jawny JSON (tylko hosty)

    /// <summary>Jawny JSON z samymi hostami. Pole z hasłami jest zawsze wycinane (nawet gdyby ktoś je podał).</summary>
    public static byte[] ExportHostsJson(HostsDatabase db)
    {
        var node = JsonSerializer.SerializeToNode(db, HostsStore.Json)!.AsObject();
        node.Remove(nameof(HostsDatabase.Secrets));
        return System.Text.Encoding.UTF8.GetBytes(node.ToJsonString(HostsStore.Json));
    }

    public static HostsDatabase ImportHostsJson(byte[] json)
    {
        try
        {
            var db = JsonSerializer.Deserialize<HostsDatabase>(json, HostsStore.Json) ?? throw new InvalidDataException(L.T("Pusty plik."));
            db.Secrets = null;
            return db;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(L.T($"To nie jest plik hostów Explorer3000: {ex.Message}"));
        }
    }

    // ---------------------------------------------------------- paczka zaszyfrowana

    /// <summary>
    /// Zbiera paczkę: kopia bazy, zapamiętane hasła wszystkich sposobów połączenia (i haseł do kluczy)
    /// oraz pliki kluczy użytych przez hosty. Klucze z <paramref name="extraKeys"/> dochodzą (np. wybrane w oknie kluczy).
    /// </summary>
    public static HostsBundleContent Collect(HostsDatabase db, ISecretStore? secrets, bool includeSecrets, IEnumerable<string>? extraKeys = null)
    {
        var copy = JsonSerializer.Deserialize<HostsDatabase>(ExportHostsJson(db), HostsStore.Json)!;
        var content = new HostsBundleContent { Hosts = copy };
        if (!includeSecrets) return content;

        var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // cel → użytkownik
        foreach (var h in db.Hosts)
        {
            foreach (var m in h.Methods) targets.TryAdd(h.SecretTarget(m), h.UserFor(m));
            if (h.KeySecretTarget is { } kt) targets.TryAdd(kt, h.User);
        }
        if (secrets != null)
        {
            foreach (var (target, user) in targets)
            {
                string? s = null;
                try { s = secrets.Get(target); } catch { }
                if (s != null) content.Secrets.Add(new BundleSecret(target, user, s));
            }
        }

        var keyPaths = db.Hosts.Select(h => h.KeyPath)
            .Concat(db.Connections.Select(c => c.Auth == RemoteAuth.Key ? c.KeyPath : null))
            .Concat(extraKeys ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var path in keyPaths)
        {
            var pub = File.Exists(path + ".pub") ? File.ReadAllText(path + ".pub") : null;
            content.Keys.Add(new BundleKey(Path.GetFileName(path!), File.ReadAllText(path!), pub));
        }
        return content;
    }

    public static byte[] Encrypt(HostsBundleContent content, string password) =>
        SecureBox.Encrypt(JsonSerializer.SerializeToUtf8Bytes(content, HostsStore.Json), password);

    public static byte[] Encrypt(HostsBundleContent content, SecureBox.Key key) =>
        SecureBox.Encrypt(JsonSerializer.SerializeToUtf8Bytes(content, HostsStore.Json), key);

    /// <summary>Odszyfrowuje paczkę. <see cref="WrongPasswordException"/> przy złym haśle albo uszkodzonym pliku.</summary>
    public static HostsBundleContent Decrypt(byte[] data, string password)
    {
        var plain = SecureBox.Decrypt(data, password);
        try
        {
            var c = JsonSerializer.Deserialize<HostsBundleContent>(plain, HostsStore.Json);
            if (c == null || c.App != "Explorer3000") throw new InvalidDataException(L.T("To nie jest kopia hostów Explorer3000."));
            if (c.Version > 1) throw new InvalidDataException(L.T("Kopię zapisała nowsza wersja Explorer3000. Zaktualizuj program."));
            if (c.Hosts != null) c.Hosts.Secrets = null;
            c.Secrets ??= new();
            c.Keys ??= new();
            return c;
        }
        finally
        {
            Array.Clear(plain);
        }
    }

    // ---------------------------------------------------------- import

    static bool SameHost(HostEntry a, HostEntry b) =>
        a.Id == b.Id || string.Equals(a.Address, b.Address, StringComparison.OrdinalIgnoreCase)
                     && string.Equals(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Hosty z importu, które już są w bazie (do pytania użytkownika przed scaleniem).</summary>
    public static List<HostEntry> Duplicates(HostsDatabase target, HostsDatabase incoming) =>
        incoming.Hosts.Where(i => target.Hosts.Any(t => SameHost(t, i))).ToList();

    /// <summary>Dokłada hosty z importu. Przy „zachowaj oba” importowany dostaje nowe Id (także jego połączenia plikowe).</summary>
    public static MergeResult Merge(HostsDatabase target, HostsDatabase incoming, DuplicatePolicy policy)
    {
        int added = 0, replaced = 0, skipped = 0;
        foreach (var src in incoming.Hosts)
        {
            var h = src.Clone();
            int existing = target.Hosts.FindIndex(t => SameHost(t, h));
            if (existing >= 0)
            {
                switch (policy)
                {
                    case DuplicatePolicy.Skip:
                        skipped++;
                        continue;
                    case DuplicatePolicy.Replace:
                        target.Hosts[existing] = h;
                        replaced++;
                        continue;
                    default:
                        h.Id = Guid.NewGuid().ToString("N");
                        foreach (var m in h.Methods)
                        {
                            m.Id = Guid.NewGuid().ToString("N");
                            if (m.Connection != null) m.Connection.Id = Guid.NewGuid().ToString("N");
                        }
                        if (!h.Name.EndsWith(" (import)", StringComparison.Ordinal)) h.Name = h.DisplayName + " (import)";
                        break;
                }
            }
            // Połączenie plikowe z Id, które już jest w bazie (inny host): nowe Id, żeby pula sesji ich nie myliła.
            foreach (var m in h.Methods)
                if (m.Connection != null && target.Connections.Any(c => c.Id == m.Connection.Id))
                    m.Connection.Id = Guid.NewGuid().ToString("N");
            target.Hosts.Add(h);
            added++;
        }
        foreach (var g in incoming.GroupOrder.Concat(target.Hosts.Select(x => x.Group)))
            if (!string.IsNullOrWhiteSpace(g) && !target.GroupOrder.Contains(g)) target.GroupOrder.Add(g);
        return new MergeResult(added, replaced, skipped);
    }

    /// <summary>Zapisuje hasła z paczki do magazynu systemu (istniejące nadpisuje). Zwraca liczbę zapisanych.</summary>
    public static int RestoreSecrets(HostsBundleContent content, ISecretStore store) => RestoreSecrets(content, store, overwrite: true);

    /// <summary>
    /// Cele haseł, które należą do hostów z paczki (sposoby połączenia, połączenia plikowe, hasło do klucza).
    /// Tylko te wolno odtworzyć: obca paczka nie może nadpisać innych wpisów magazynu (np. hasła kopii albo cudzych połączeń).
    /// </summary>
    public static HashSet<string> TargetsOf(HostsDatabase? db)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in db?.Hosts ?? new List<HostEntry>())
        {
            foreach (var m in h.Methods)
            {
                set.Add(h.SecretTarget(m));
                if (m.Connection != null) set.Add(m.Connection.CredentialTarget);
            }
            if (h.KeySecretTarget is { } kt) set.Add(kt);
        }
        return set;
    }

    /// <summary>
    /// Zapisuje hasła z paczki do magazynu (przy haśle głównym: do zaszyfrowanej bazy przez <see cref="VaultSecretStore"/>).
    /// <paramref name="overwrite"/> = false: hasło, które już jest w magazynie, zostaje (import „pomiń” / „zachowaj oba”).
    /// </summary>
    /// <param name="allowedTargets">Cele, które wolno zapisać; null = <see cref="TargetsOf"/> hostów z paczki. Reszta jest pomijana.</param>
    public static int RestoreSecrets(HostsBundleContent content, ISecretStore store, bool overwrite, IReadOnlySet<string>? allowedTargets = null)
    {
        var allowed = allowedTargets ?? TargetsOf(content.Hosts);
        int n = 0;
        foreach (var s in content.Secrets)
        {
            if (string.IsNullOrEmpty(s.Target) || !allowed.Contains(s.Target)) continue;
            try
            {
                if (!overwrite && store.Get(s.Target) != null) continue;
                store.Set(s.Target, s.User, s.Secret);
                n++;
            }
            catch
            {
                // np. brak secret-tool na Linuksie - reszta importu działa, hasło zapyta przy połączeniu
            }
        }
        return n;
    }

    /// <summary>
    /// Zapisuje klucze z paczki do folderu (zwykle ~/.ssh). Istniejący plik o tej samej treści jest pomijany;
    /// o innej treści - <paramref name="overwrite"/> decyduje, a przy „nie” klucz trafia pod nową nazwą.
    /// Na Linuksie prawa 600 (prywatny) i 644 (publiczny); na Windows prawa ustawia aplikacja.
    /// Zwraca pary (nazwa z paczki → zapisana ścieżka), żeby poprawić KeyPath w hostach.
    /// </summary>
    /// <summary>Klucze z paczki, które nadpisałyby inny plik w folderze (ta sama nazwa, inna treść) - do pytania przed importem.</summary>
    public static List<string> KeyConflicts(HostsBundleContent content, string folder)
    {
        var list = new List<string>();
        foreach (var k in content.Keys)
        {
            var name = Path.GetFileName(k.FileName);
            if (string.IsNullOrWhiteSpace(name)) continue;
            var path = Path.Combine(folder, name);
            try
            {
                if (File.Exists(path) && File.ReadAllText(path) != k.PrivateKey) list.Add(path);
            }
            catch
            {
                list.Add(path);
            }
        }
        return list;
    }

    public static Dictionary<string, string> RestoreKeys(HostsBundleContent content, string folder, Func<string, bool> overwrite)
    {
        var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
        }
        foreach (var k in content.Keys)
        {
            var name = Path.GetFileName(k.FileName); // bez ścieżek z paczki (../)
            if (string.IsNullOrWhiteSpace(name)) continue;
            var path = Path.Combine(folder, name);
            if (File.Exists(path))
            {
                if (File.ReadAllText(path) == k.PrivateKey)
                {
                    written[k.FileName] = path;
                    continue;
                }
                if (!overwrite(path))
                {
                    for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name}-import{(i == 2 ? "" : i.ToString())}");
                }
            }
            File.WriteAllText(path, k.PrivateKey);
            // Tylko dla właściciela: Linux 600, Windows ACL bez dziedziczenia (tego wymaga OpenSSH dla Windows).
            try { SshKeys.RestrictPermissions(path); } catch { }
            if (k.PublicKey != null) File.WriteAllText(path + ".pub", k.PublicKey);
            written[k.FileName] = path;
        }
        return written;
    }

    /// <summary>
    /// Po imporcie kluczy: hasła do kluczy (cel „Explorer3000/key/ścieżka”) idą za nową ścieżką klucza,
    /// np. kopia z Windows przywracana na Linuksie. Wołać przed <see cref="RestoreSecrets(HostsBundleContent, ISecretStore, bool)"/>.
    /// </summary>
    public static void RemapSecretTargets(HostsBundleContent content, IReadOnlyDictionary<string, string> written)
    {
        const string prefix = "explorer3000/key/";
        for (int i = 0; i < content.Secrets.Count; i++)
        {
            var s = content.Secrets[i];
            if (!s.Target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var oldPath = s.Target[prefix.Length..];
            var name = oldPath[(oldPath.LastIndexOf('/') + 1)..];
            var match = written.FirstOrDefault(kv => string.Equals(Path.GetFileName(kv.Key), name, StringComparison.OrdinalIgnoreCase));
            if (match.Value == null) continue;
            var target = new HostEntry { KeyPath = match.Value }.KeySecretTarget!;
            content.Secrets[i] = s with { Target = target };
        }
    }

    /// <summary>Po imporcie kluczy: hosty i połączenia wskazujące klucz o tej nazwie dostają nową ścieżkę.</summary>
    public static void RemapKeyPaths(HostsDatabase db, IReadOnlyDictionary<string, string> written)
    {
        string? Map(string? p) => p != null && written.TryGetValue(Path.GetFileName(p), out var n) ? n : p;
        foreach (var h in db.Hosts)
        {
            h.KeyPath = Map(h.KeyPath);
            foreach (var m in h.Methods)
                if (m.Connection != null) m.Connection.KeyPath = Map(m.Connection.KeyPath);
        }
    }

    // ---------------------------------------------------------- kopie zapasowe

    /// <summary>
    /// Zapisuje kopię zaszyfrowaną do folderu (nazwa z datą) i zostawia <paramref name="keep"/> najnowszych.
    /// Folder kopii można potem synchronizować (konfigurator Synchronizacji) na NAS albo do chmury.
    /// </summary>
    public static string WriteBackup(string folder, HostsBundleContent content, string password, int keep = 10)
    {
        Directory.CreateDirectory(folder);
        var name = BackupPrefix + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + EncryptedExtension;
        var path = Path.Combine(folder, name);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Encrypt(content, password));
        File.Move(tmp, path, overwrite: true);
        foreach (var old in ListBackups(folder).Skip(Math.Max(1, keep)))
        {
            try { File.Delete(old); } catch { }
        }
        return path;
    }

    /// <summary>Kopie w folderze, od najnowszej.</summary>
    public static List<string> ListBackups(string folder)
    {
        if (!Directory.Exists(folder)) return new List<string>();
        return Directory.EnumerateFiles(folder, BackupPrefix + "*" + EncryptedExtension)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .ToList();
    }
}
