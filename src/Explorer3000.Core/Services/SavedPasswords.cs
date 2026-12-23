using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>Gdzie leży zapamiętane hasło.</summary>
public enum SecretLocation
{
    /// <summary>Magazyn systemu: Menedżer poświadczeń Windows albo Secret Service (pęk kluczy).</summary>
    System,

    /// <summary>Zaszyfrowana baza hostów (hasło główne).</summary>
    Vault,
}

/// <summary>Do czego jest hasło.</summary>
public enum SavedPasswordKind { Files, Ssh, Rdp, Vnc, Web, Custom, Key, Backup, Other }

/// <summary>Część listy „Zapisane hasła”: hasła hostów, hasło kopii bazy, wpisy, których nie ma już żaden host.</summary>
public enum SavedPasswordSection { Hosts, Backup, Orphan }

/// <summary>Cel w magazynie, pod którym host (albo baza) może mieć hasło - z opisem do listy.</summary>
public sealed record SecretCandidate(
    string Target,
    SavedPasswordKind Kind,
    string KindName,
    string HostName,
    string Group,
    string User,
    SavedPasswordSection Section,
    string? HostId = null,
    string? MethodId = null);

/// <summary>Zapamiętane hasło na liście (bez samego hasła).</summary>
public sealed record SavedPassword(
    string Target,
    SavedPasswordKind Kind,
    string KindName,
    string HostName,
    string Group,
    string User,
    SavedPasswordSection Section,
    SecretLocation Location,
    string LocationName,
    string? HostId,
    string? MethodId)
{
    public bool IsOrphan => Section == SavedPasswordSection.Orphan;

    /// <summary>Jedna linia do potwierdzenia: „host - sposób (miejsce)”.</summary>
    public string Describe() => $"{HostName} - {KindName}{(User.Length > 0 ? ", " + User : "")} ({LocationName})";
}

/// <summary>Wynik sprawdzenia magazynów.</summary>
public sealed record SavedPasswordScan(
    IReadOnlyList<SavedPassword> Items,
    bool SystemChecked,
    bool SystemListed,
    string? SystemError);

/// <summary>Wynik „Zapomnij zaznaczone”: usunięte i te, które zostały (np. brak secret-tool, zablokowana baza).</summary>
public sealed record SavedPasswordForget(IReadOnlyList<SavedPassword> Removed, IReadOnlyList<(SavedPassword Item, string Error)> Failed)
{
    /// <summary>Cele usuniętych haseł - do rozłączenia połączeń, które trzymają hasło w pamięci.</summary>
    public HashSet<string> RemovedTargets => Removed.Select(r => r.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Lista „Zapisane hasła” w oknie „Baza hostów”: które cele hostów mają zapamiętane hasło, gdzie ono leży,
/// wpisy programu bez hosta i zapominanie wielu naraz. Same hasła nie są tu nigdy odczytywane do listy:
/// baza hostów sprawdza klucze słownika, a magazyn systemu <see cref="ISecretStore.Exists"/> / <see cref="ISecretStore.List"/>.
/// </summary>
public static class SavedPasswords
{
    /// <summary>Opis miejsca dla haseł w zaszyfrowanej bazie.</summary>
    public static string VaultPlace => L.T("baza hostów (hasło główne)");

    /// <summary>Wpisy programu w magazynach zaczynają się od „Explorer3000/” (cele są zwykle małymi literami).</summary>
    public const string Prefix = "explorer3000/";

    /// <remarks>Hasła udostępnionych folderów (<see cref="SharedFolder.SecretPrefix"/>) nie należą do hostów - pokazuje je okno udostępniania, nie ta lista.</remarks>
    public static bool IsOwnTarget(string? target) => target != null && target.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
        && !target.StartsWith(SharedFolder.SecretPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>„1 hasło”, „3 hasła”, „5 haseł”, „22 hasła”.</summary>
    public static string CountText(int n) =>
        $"{n} {L.Pl(n, "hasło", "hasła", "haseł")}";

    /// <summary>
    /// Hasła hostów pogrupowane po hoście (licznik przy nazwie w oknie „Zapisane hasła”); kolejność jak na liście.
    /// Wpisy bez Id hosta (połączenia z ustawień) grupują się po nazwie.
    /// </summary>
    public static List<(string HostName, string Group, List<SavedPassword> Items)> ByHost(IEnumerable<SavedPassword> items) =>
        items.GroupBy(i => i.HostId ?? "name:" + i.HostName, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().HostName, g.First().Group, g.ToList()))
            .ToList();

    /// <summary>Adres z celu („jan@10.0.0.5:3389”) - odróżnia dwa sposoby tego samego rodzaju (np. SFTP na 22 i na 2222); null dla klucza i kopii.</summary>
    public static string? AddressOf(SavedPassword p) =>
        p.Kind is SavedPasswordKind.Key or SavedPasswordKind.Backup ? null : DescribeTarget(p.Target).Name is { Length: > 0 } a ? a : null;

    /// <summary>
    /// Wszystkie cele, pod którymi baza może mieć hasła: sposoby połączenia hostów, hasła kluczy prywatnych,
    /// połączenia z config.json sprzed przeniesienia do bazy (<paramref name="extra"/>) i hasło kopii zapasowych.
    /// Ten sam cel w kilku hostach (np. duplikat) to jeden wpis z nazwami wszystkich hostów. Wołać w wątku UI (czyta bazę).
    /// </summary>
    public static List<SecretCandidate> Candidates(HostsDatabase db, IEnumerable<RemoteConnection>? extra = null)
    {
        var raw = new List<SecretCandidate>();
        foreach (var h in db.Hosts)
        {
            var group = HostsTree.NormalizeGroup(h.Group);
            foreach (var m in h.Methods)
            {
                if (m.Kind == HostMethodKind.Files)
                {
                    if (m.Connection is not { } c || c.Auth is RemoteAuth.Anonymous or RemoteAuth.Agent) continue; // agent: hasła zna tylko agent
                    var name = MethodLabel(L.T($"Pliki ({c.ProtocolName})"), m) + (c.Auth == RemoteAuth.Key ? L.T(", hasło do klucza") : "");
                    raw.Add(new SecretCandidate(c.CredentialTarget, SavedPasswordKind.Files, name, h.DisplayName, group, c.User,
                        SavedPasswordSection.Hosts, h.Id, m.Id));
                }
                else
                {
                    raw.Add(new SecretCandidate(h.SecretTarget(m), KindOf(m.Kind), MethodLabel(HostMethod.KindName(m.Kind), m),
                        h.DisplayName, group, h.UserFor(m), SavedPasswordSection.Hosts, h.Id, m.Id));
                }
            }
            if (h.KeySecretTarget is { } kt)
                raw.Add(new SecretCandidate(kt, SavedPasswordKind.Key, L.T($"Hasło do klucza prywatnego ({KeyName(h.KeyPath!)})"),
                    h.DisplayName, group, h.User, SavedPasswordSection.Hosts, h.Id));
        }
        foreach (var c in extra ?? Array.Empty<RemoteConnection>())
        {
            if (c.Auth is RemoteAuth.Anonymous or RemoteAuth.Agent) continue;
            raw.Add(new SecretCandidate(c.CredentialTarget, SavedPasswordKind.Files,
                c.Auth == RemoteAuth.Key ? L.T($"Pliki ({c.ProtocolName}), hasło do klucza, połączenie z ustawień") : L.T($"Pliki ({c.ProtocolName}), połączenie z ustawień"),
                c.DisplayName, "", c.User, SavedPasswordSection.Hosts));
        }
        raw.Add(new SecretCandidate(HostsVault.BackupSecretTarget, SavedPasswordKind.Backup, L.T("Hasło kopii zapasowych bazy"),
            L.T("Baza hostów"), "", "", SavedPasswordSection.Backup));

        // Jeden wpis na cel; nazwy hostów, które go dzielą, razem.
        return raw.GroupBy(c => c.Target, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First();
                var names = g.Select(c => c.HostName).Distinct(StringComparer.CurrentCulture).ToList();
                return names.Count > 1 ? first with { HostName = string.Join(", ", names) } : first;
            })
            .ToList();
    }

    static string MethodLabel(string kindName, HostMethod m) =>
        // L.T(nazwa): metoda nazwana polską nazwą rodzaju (np. „Terminal SSH”) to nadal nazwa domyślna w wersji angielskiej
        !string.IsNullOrWhiteSpace(m.Name) && !string.Equals(m.Name.Trim(), kindName, StringComparison.CurrentCultureIgnoreCase)
            && !string.Equals(L.T(m.Name.Trim()), kindName, StringComparison.CurrentCultureIgnoreCase)
            ? L.T($"{kindName} „{m.Name.Trim()}”")
            : kindName;

    static string KeyName(string path)
    {
        var name = path.Replace('\\', '/');
        int i = name.LastIndexOf('/');
        return i >= 0 ? name[(i + 1)..] : name;
    }

    static SavedPasswordKind KindOf(HostMethodKind kind) => kind switch
    {
        HostMethodKind.Files => SavedPasswordKind.Files,
        HostMethodKind.Ssh => SavedPasswordKind.Ssh,
        HostMethodKind.Rdp => SavedPasswordKind.Rdp,
        HostMethodKind.Vnc => SavedPasswordKind.Vnc,
        HostMethodKind.Web => SavedPasswordKind.Web,
        _ => SavedPasswordKind.Custom,
    };

    /// <summary>Opis wpisu bez hosta z samego celu, np. „explorer3000/rdp/jan@10.0.0.5:3389”.</summary>
    public static (SavedPasswordKind Kind, string KindName, string Name) DescribeTarget(string target)
    {
        if (string.Equals(target, HostsVault.BackupSecretTarget, StringComparison.OrdinalIgnoreCase))
            return (SavedPasswordKind.Backup, L.T("Hasło kopii zapasowych bazy"), L.T("Baza hostów"));
        var rest = IsOwnTarget(target) ? target[Prefix.Length..] : target;
        int slash = rest.IndexOf('/');
        var kind = slash > 0 ? rest[..slash].ToLowerInvariant() : "";
        var name = slash > 0 ? rest[(slash + 1)..] : rest;
        return kind switch
        {
            "sftp" => (SavedPasswordKind.Files, L.T("Pliki (SFTP)"), name),
            "ftp" => (SavedPasswordKind.Files, L.T("Pliki (FTP)"), name),
            "ftps" => (SavedPasswordKind.Files, L.T("Pliki (FTPS)"), name),
            "webdav" => (SavedPasswordKind.Files, L.T("Pliki (WebDAV)"), name),
            "webdavhttp" => (SavedPasswordKind.Files, L.T("Pliki (WebDAV, HTTP)"), name),
            "ssh" => (SavedPasswordKind.Ssh, HostMethod.KindName(HostMethodKind.Ssh), name),
            "rdp" => (SavedPasswordKind.Rdp, HostMethod.KindName(HostMethodKind.Rdp), name),
            "vnc" => (SavedPasswordKind.Vnc, HostMethod.KindName(HostMethodKind.Vnc), name),
            "web" => (SavedPasswordKind.Web, HostMethod.KindName(HostMethodKind.Web), name),
            "custom" => (SavedPasswordKind.Custom, HostMethod.KindName(HostMethodKind.Custom), name),
            "key" => (SavedPasswordKind.Key, L.T("Hasło do klucza prywatnego"), name),
            _ => (SavedPasswordKind.Other, L.T("Inne hasło programu"), rest),
        };
    }

    /// <summary>
    /// Sprawdza, które cele mają hasło: przy haśle głównym klucze słownika bazy, w magazynie systemu
    /// <see cref="ISecretStore.List"/> (gdy umie - wtedy też wpisy bez hosta) i <see cref="ISecretStore.Exists"/> dla celów hostów.
    /// Przy haśle głównym magazyn systemu też jest sprawdzany (resztki sprzed hasła głównego).
    /// Zablokowana baza: lista pusta (okno pokazuje wtedy prośbę o odblokowanie). Nie w wątku UI (secret-tool, D-Bus).
    /// </summary>
    /// <param name="system">Magazyn systemu albo null (np. brak secret-tool) - wtedy tylko baza.</param>
    /// <param name="systemPlace">Opis magazynu systemu, np. „Menedżer poświadczeń Windows”.</param>
    public static SavedPasswordScan Scan(IReadOnlyList<SecretCandidate> candidates, HostsStore hosts, ISecretStore? system, string systemPlace)
    {
        var known = new Dictionary<string, SecretCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates) known.TryAdd(c.Target, c);
        var items = new List<SavedPassword>();
        if (hosts.IsLocked) return new SavedPasswordScan(items, false, false, null);

        if (hosts.IsEncrypted)
            foreach (var t in hosts.SecretTargets.Where(t => !t.StartsWith(SharedFolder.SecretPrefix, StringComparison.OrdinalIgnoreCase)))
                items.Add(Make(t, known, SecretLocation.Vault, VaultPlace, hosts.SecretUser(t)));

        bool listed = false;
        string? error = null;
        if (system != null)
        {
            var found = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (system.List() is { } list)
                {
                    listed = true;
                    foreach (var e in list)
                        if (IsOwnTarget(e.Target)) found.TryAdd(e.Target, e.User);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            try
            {
                // Także przy udanej liście: cele hostów sprawdzone wprost (lista mogła czegoś nie objąć, np. zablokowany pęk kluczy).
                foreach (var c in known.Values)
                    if (!found.ContainsKey(c.Target) && system.Exists(c.Target)) found[c.Target] = null;
            }
            catch (Exception ex)
            {
                error ??= ex.Message;
            }
            foreach (var (t, user) in found) items.Add(Make(t, known, SecretLocation.System, systemPlace, user));
        }

        var sorted = items
            .OrderBy(i => i.Section)
            .ThenBy(i => i.Group.Length == 0 ? 1 : 0)
            .ThenBy(i => i.Group, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.HostName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.KindName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.Location)
            .ToList();
        return new SavedPasswordScan(sorted, system != null, listed, error);
    }

    static SavedPassword Make(string target, Dictionary<string, SecretCandidate> known, SecretLocation location, string place, string? storedUser)
    {
        if (known.TryGetValue(target, out var c))
            return new SavedPassword(c.Target, c.Kind, c.KindName, c.HostName, c.Group,
                c.User.Length > 0 ? c.User : storedUser ?? "", c.Section, location, place, c.HostId, c.MethodId);
        var (kind, kindName, name) = DescribeTarget(target);
        return new SavedPassword(target, kind, kindName, name, "", storedUser ?? "", SavedPasswordSection.Orphan, location, place, null, null);
    }

    /// <summary>
    /// Zapomina zaznaczone hasła: z bazy (przy haśle głównym) albo z magazynu systemu, potem sprawdza, czy naprawdę
    /// zniknęły. <paramref name="also"/> robi resztę po stronie aplikacji (np. Windows: poświadczenie TERMSRV/host dla RDP).
    /// Nie w wątku UI.
    /// </summary>
    public static SavedPasswordForget Forget(HostsStore hosts, ISecretStore? system, IEnumerable<SavedPassword> items, Action<SavedPassword>? also = null)
    {
        var removed = new List<SavedPassword>();
        var failed = new List<(SavedPassword, string)>();
        foreach (var item in items)
        {
            try
            {
                bool still;
                if (item.Location == SecretLocation.Vault)
                {
                    if (hosts.IsLocked) throw new InvalidOperationException(L.T("Baza hostów jest zablokowana."));
                    hosts.DeleteSecret(item.Target);
                    also?.Invoke(item);
                    still = hosts.HasSecret(item.Target);
                }
                else
                {
                    if (system == null) throw new InvalidOperationException(L.T("Magazyn haseł systemu jest niedostępny."));
                    system.Delete(item.Target);
                    also?.Invoke(item);
                    still = system.Exists(item.Target);
                }
                if (still) failed.Add((item, L.T("hasło nadal jest w magazynie")));
                else removed.Add(item);
            }
            catch (Exception ex)
            {
                failed.Add((item, ex.Message));
            }
        }
        return new SavedPasswordForget(removed, failed);
    }

    /// <summary>Połączenia plikowe, które biorą hasło (albo hasło do klucza) spod tych celów - do rozłączenia po zapomnieniu.</summary>
    public static List<RemoteConnection> ConnectionsUsing(IEnumerable<RemoteConnection> connections, IReadOnlySet<string> targets) =>
        connections.Where(c => targets.Contains(c.CredentialTarget)).DistinctBy(c => c.Id).ToList();

    /// <summary>Tekst potwierdzenia: lista wpisów (najwyżej <paramref name="max"/>) i co się stanie.</summary>
    public static string ConfirmText(IReadOnlyList<SavedPassword> items, int max = 15)
    {
        var lines = items.Take(max).Select(i => "• " + i.Describe()).ToList();
        if (items.Count > max) lines.Add(L.T($"• i {items.Count - max} więcej"));
        var head = items.Count == 1 ? L.T("Zapomnieć zapisane hasło?") : L.T($"Zapomnieć zapisane hasła ({items.Count})?");
        return head + "\n\n" + string.Join("\n", lines) +
               "\n\n" + L.T("Połączenia z serwerami, które używają tych haseł, zostaną rozłączone. Przy następnym połączeniu program zapyta o hasło.");
    }
}
