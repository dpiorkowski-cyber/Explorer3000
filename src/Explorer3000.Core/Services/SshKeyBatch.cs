using System.Net.Sockets;
using Explorer3000.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Explorer3000.Services;

/// <summary>
/// Host na liście „Zainstaluj na serwerach”: połączenie, przez które klucz trafi do authorized_keys.
/// Pliki SFTP hosta (zapisane połączenie, jego zaufany klucz serwera i hasło z magazynu) albo - gdy host ma sam
/// terminal SSH - jednorazowe połączenie SFTP na porcie SSH z adresem, użytkownikiem i kluczem hosta (bez zapisu w bazie).
/// </summary>
public sealed class SshKeyTarget
{
    public required HostEntry Host { get; init; }

    /// <summary>Sposób: pliki SFTP albo terminal SSH.</summary>
    public required HostMethod Method { get; init; }

    public required RemoteConnection Connection { get; init; }

    public string HostId => Host.Id;

    /// <summary>Jednorazowe połączenie (host z samym terminalem SSH): nie ma go w bazie ani w puli sesji.</summary>
    public bool OneOff => Method.Kind == HostMethodKind.Ssh;

    /// <summary>„użytkownik@adres:port”.</summary>
    public string Address => $"{Connection.User}@{Connection.Host}:{Connection.Port}";

    /// <summary>Do tabeli: port tylko wtedy, gdy jest inny niż zwykle.</summary>
    public string ShortAddress => $"{Connection.User}@{Connection.Host}" + (Connection.Port == 22 ? "" : ":" + Connection.Port);

    /// <summary>Jak program loguje się teraz: „hasło”, „klucz id_rsa” albo „automatycznie”.</summary>
    public string Login => Connection.Auth switch
    {
        RemoteAuth.Key or RemoteAuth.Auto when !string.IsNullOrEmpty(Connection.KeyPath) => L.T($"klucz {Path.GetFileName(Connection.KeyPath)}"),
        RemoteAuth.Auto => L.T("automatycznie"),
        _ => L.T("hasło"),
    };

    /// <summary>Dymek wiersza: pełny adres, droga, którą trafi klucz, i notatki hosta.</summary>
    public string Details => Address + "\n" + (OneOff ? L.T("Klucz trafi przez terminal SSH (jedno połączenie SFTP na tym samym porcie).") : L.T("Klucz trafi przez pliki SFTP.")) +
                             (Connection.Auth == RemoteAuth.Auto ? "\n" + L.T("Logowanie automatyczne: najpierw klucze, a gdy żaden nie pasuje, hasło.") : "") +
                             (Host.Notes.Length > 0 ? "\n" + Host.Notes : "");

    /// <summary>
    /// Host jako cel instalacji: pierwsze pliki SFTP, a bez nich pierwszy terminal SSH. Null = host nie ma ani jednego
    /// (np. same FTP, RDP) - nie ma go na liście.
    /// </summary>
    public static SshKeyTarget? For(HostEntry h)
    {
        var files = HostEdit.FileMethods(h).FirstOrDefault(x => x.Connection.Protocol == RemoteProtocol.Sftp);
        if (files.Connection != null) return new SshKeyTarget { Host = h, Method = files.Method, Connection = files.Connection };
        var ssh = h.Methods.FirstOrDefault(m => m.Kind == HostMethodKind.Ssh);
        if (ssh == null || string.IsNullOrWhiteSpace(h.Address)) return null;
        return new SshKeyTarget { Host = h, Method = ssh, Connection = OneOffConnection(h, ssh) };
    }

    /// <summary>
    /// Jednorazowe połączenie SFTP dla terminala SSH: adres hosta, port i użytkownik sposobu, klucz hosta (gdy plik
    /// istnieje, inaczej hasło), zaufany klucz serwera zapamiętany w sposobie SSH. Nie trafia do bazy.
    /// </summary>
    public static RemoteConnection OneOffConnection(HostEntry h, HostMethod ssh)
    {
        var key = !string.IsNullOrEmpty(h.KeyPath) && File.Exists(h.KeyPath) ? h.KeyPath : null;
        return new RemoteConnection
        {
            Id = "ssh-" + ssh.Id,
            Name = h.DisplayName,
            Protocol = RemoteProtocol.Sftp,
            Host = h.Address.Trim(),
            Port = h.PortFor(ssh),
            User = h.UserFor(ssh),
            Auth = key != null ? RemoteAuth.Key : RemoteAuth.Password,
            KeyPath = key,
            HostKeyAlgorithm = ssh.HostKeyAlgorithm,
            HostKeySha256 = ssh.HostKeySha256,
        };
    }
}

/// <summary>
/// Wybór hostów w oknie „Zainstaluj na serwerach”: drzewo grup (jak w pasku, z tym samym szukaniem) tylko z hostami,
/// na które da się zainstalować klucz, i zaznaczenie z polem wyboru grupy (zaznacza / odznacza jej widoczne hosty,
/// stan pośredni = część zaznaczona).
/// </summary>
public sealed class SshKeyPicker
{
    readonly HostsDatabase _db;
    readonly Dictionary<string, SshKeyTarget> _targets = new();

    /// <summary>Id zaznaczonych hostów (przetrwa zmianę filtra).</summary>
    public HashSet<string> Selected { get; } = new();

    public SshKeyPicker(HostsDatabase db)
    {
        _db = db;
        foreach (var h in db.Hosts)
            if (SshKeyTarget.For(h) is { } t) _targets[h.Id] = t;
    }

    public int Count => _targets.Count;

    public SshKeyTarget? TargetOf(string hostId) => _targets.GetValueOrDefault(hostId);

    /// <summary>Drzewo z filtrem (<see cref="HostsTree.Matches"/>): bez hostów spoza listy i bez pustych grup.</summary>
    public HostGroupNode Tree(string? filter)
    {
        var root = HostsTree.Build(_db, filter);
        Prune(root);
        return root;
    }

    void Prune(HostGroupNode n)
    {
        n.Hosts.RemoveAll(h => !_targets.ContainsKey(h.Id));
        foreach (var g in n.Groups) Prune(g);
        n.Groups.RemoveAll(g => g.Total == 0);
    }

    /// <summary>Hosty węzła razem z podgrupami (w kolejności wyświetlania: najpierw podgrupy, potem hosty).</summary>
    public static IEnumerable<HostEntry> HostsIn(HostGroupNode n) => n.Groups.SelectMany(HostsIn).Concat(n.Hosts);

    /// <summary>Pole wyboru grupy: true = wszystkie, false = żaden, null = część.</summary>
    public bool? State(HostGroupNode n)
    {
        int all = 0, on = 0;
        foreach (var h in HostsIn(n))
        {
            all++;
            if (Selected.Contains(h.Id)) on++;
        }
        return on == 0 ? false : on == all ? true : null;
    }

    public bool IsSelected(string hostId) => Selected.Contains(hostId);

    public void Set(string hostId, bool on)
    {
        if (!_targets.ContainsKey(hostId)) return;
        if (on) Selected.Add(hostId);
        else Selected.Remove(hostId);
    }

    public void Set(HostGroupNode n, bool on)
    {
        foreach (var h in HostsIn(n)) Set(h.Id, on);
    }

    /// <summary>Klik w pole grupy: wszystkie zaznaczone → odznacz, inaczej (żaden albo część) → zaznacz wszystkie.</summary>
    public void Toggle(HostGroupNode n) => Set(n, State(n) != true);

    /// <summary>Zaznaczone hosty w kolejności drzewa bez filtra (tak instalujemy).</summary>
    public List<SshKeyTarget> SelectedTargets() =>
        HostsIn(Tree(null)).Where(h => Selected.Contains(h.Id)).Select(h => _targets[h.Id]).ToList();
}

public enum SshKeyInstallState { Waiting, Running, Added, AlreadyPresent, Failed, Skipped, Cancelled }

/// <summary>Wynik instalacji na jednym hoście.</summary>
public sealed class SshKeyInstallItem(SshKeyTarget target)
{
    public SshKeyTarget Target { get; } = target;
    public SshKeyInstallState State { get; internal set; }

    /// <summary>Opis błędu albo uwaga (np. klucz hosta odrzucony, zalogowano hasłem).</summary>
    public string? Message { get; internal set; }

    /// <summary>Błąd w dwóch słowach, do kolumny tabeli („złe hasło”, „nie odpowiada”).</summary>
    public string? Reason { get; internal set; }

    /// <summary>Jednorazowe połączenie: użytkownik zaufał kluczowi serwera - do zapisania w sposobie SSH (<see cref="SshKeyBatch.StoreHostKey"/>).</summary>
    public bool HostKeyLearned { get; internal set; }

    /// <summary>Klucz jest na serwerze (dopisany albo już był) - można przełączyć hosta na logowanie nim.</summary>
    public bool Succeeded => State is SshKeyInstallState.Added or SshKeyInstallState.AlreadyPresent;

    public string StateText => State switch
    {
        SshKeyInstallState.Waiting => L.T("czeka"),
        SshKeyInstallState.Running => L.T("wgrywam…"),
        SshKeyInstallState.Added => L.T("wgrany"),
        SshKeyInstallState.AlreadyPresent => L.T("już był"),
        SshKeyInstallState.Skipped => L.T("pominięty"),
        SshKeyInstallState.Cancelled => L.T("przerwano"),
        _ => Reason ?? L.T("błąd"),
    };
}

/// <summary>
/// „Loguj się kluczem”: zawsze jest jeden następny krok. Najpierw klucz trafia na zaznaczone serwery, potem te, na których
/// już jest, przełącza się na logowanie nim. Wyniki zostają do zamknięcia okna, więc ponowienie nieudanych nie gubi udanych.
/// </summary>
public sealed class SshKeySteps(SshKeyPicker picker, string keyPath)
{
    readonly Dictionary<string, SshKeyInstallItem> _results = new();

    public SshKeyPicker Picker { get; private set; } = picker;

    public SshKeyInstallItem? ResultOf(string hostId) => _results.GetValueOrDefault(hostId);

    /// <summary>Lista od nowa z bazy (po przełączeniu hosty logują się inaczej); zaznaczenie i wyniki zostają.</summary>
    public void Reload(HostsDatabase db)
    {
        var fresh = new SshKeyPicker(db);
        foreach (var id in Picker.Selected) fresh.Set(id, true);
        Picker = fresh;
    }

    /// <summary>Wyniki tej partii zastępują poprzednie wyniki tych samych serwerów.</summary>
    public void Start(SshKeyBatch batch)
    {
        foreach (var item in batch.Items) _results[item.Target.HostId] = item;
    }

    List<SshKeyTarget> Selected(Func<SshKeyInstallItem?, bool> which) => Picker.SelectedTargets().Where(t => which(ResultOf(t.HostId))).ToList();

    /// <summary>Zaznaczone, na których się nie udało albo które pominięto.</summary>
    public List<SshKeyTarget> Failed => Selected(r => r is { Succeeded: false });

    /// <summary>Krok 1: zaznaczone, których jeszcze nie próbowano, a gdy takich nie ma i nie ma czego przełączyć, nieudane.</summary>
    public List<SshKeyTarget> ToUpload => Selected(r => r == null) is { Count: > 0 } fresh ? fresh : Ready.Count > 0 ? [] : Failed;

    /// <summary>Krok 2: klucz już tam jest, a program loguje się jeszcze inaczej.</summary>
    public List<SshKeyTarget> ToSwitch => ToUpload.Count > 0 ? [] : Ready;

    List<SshKeyTarget> Ready => Selected(r => r is { Succeeded: true }).Where(t => !Uses(t)).ToList();

    /// <summary>Zaznaczone, które nie logują się jeszcze tym kluczem („Przełącz bez wgrywania”).</summary>
    public List<SshKeyTarget> NotUsing => Picker.SelectedTargets().Where(t => !Uses(t)).ToList();

    bool Uses(SshKeyTarget t) => t.Connection.Auth is RemoteAuth.Key or RemoteAuth.Auto && SshKeyBatch.SamePath(t.Connection.KeyPath, keyPath);

    public static string UploadText(int n) => n == 0 ? L.T("Wgraj klucz na serwery") : L.T($"Wgraj klucz na {n} {L.Pl(n, "serwer", "serwery", "serwerów")}");
    public static string SwitchText(int n) => L.T($"Przełącz {n} {L.Pl(n, "serwer", "serwery", "serwerów")} na klucz");

    /// <summary>Zdanie obok przycisku: co zrobi.</summary>
    public string Hint(bool encryptedKey) => ToSwitch.Count == 0 ? L.T("Krok 1 z 2: klucz trafi na zaznaczone serwery.")
        : encryptedKey ? L.T("Krok 2 z 2: serwery zapytają o hasło do klucza.") : L.T("Krok 2 z 2: od teraz te serwery nie zapytają o hasło.");

    /// <summary>Wynik partii jednym zdaniem i czy wszystko się udało.</summary>
    public static (string Text, bool Ok) Summary(IReadOnlyCollection<SshKeyInstallItem> items)
    {
        int done = items.Count(i => i.Succeeded), failed = items.Count(i => i.State == SshKeyInstallState.Failed), rest = items.Count - done - failed;
        var text = L.T($"Klucz jest na {done} z {items.Count} serwerów.");
        if (failed > 0) text += " " + L.T($"Błędy: {failed}.");
        if (rest > 0) text += " " + L.T($"Pominięte: {rest}.");
        if (failed > 0) text += " " + L.T("Powód widać w kolumnie „Klucz”, dokładniej po najechaniu.");
        return (text, done == items.Count);
    }
}

/// <summary>Przełączenie hostów na klucz albo na hasło: połączenia do rozłączenia i wpisy magazynu haseł do usunięcia.</summary>
public sealed record SshKeySwitchResult(int Hosts, List<RemoteConnection> Changed, List<string> SecretTargets);

/// <summary>
/// Instalacja klucza publicznego na wielu hostach po kolei (jeden naraz) z wynikiem przy każdym i przerwaniem.
/// Hasło pytane osobno dla każdego hosta; odpowiedź z „to samo dla pozostałych” zostaje tylko w pamięci tej partii
/// (osobno hasło konta i hasło do każdego pliku klucza) i jest próbowana przed pytaniem na kolejnych hostach.
/// </summary>
public sealed class SshKeyBatch
{
    readonly SshKeys.PublicKey _key;
    readonly Func<SecretQuestion, SecretAnswer?>? _ask;
    readonly Dictionary<string, string> _shared = new();

    public IReadOnlyList<SshKeyInstallItem> Items { get; }

    /// <summary>Folder .ssh na serwerze; null = ~/.ssh (testy podają inny).</summary>
    public string? SshFolder { get; init; }

    /// <param name="ask">Pytanie o hasło (z wątku łączenia); null = <see cref="Remote.AskSecret"/>.</param>
    public SshKeyBatch(IEnumerable<SshKeyTarget> targets, SshKeys.PublicKey key, Func<SecretQuestion, SecretAnswer?>? ask = null)
    {
        _key = key;
        _ask = ask;
        Items = targets.Select(t => new SshKeyInstallItem(t)).ToList();
    }

    /// <summary>
    /// Instaluje po kolei. Przerwanie: bieżący host kończy się czysto (łączenie jest przerywane, a dopisywanie do
    /// authorized_keys, które już ruszyło, dochodzi do końca), pozostałe dostają „przerwano”. Nie rzuca wyjątków.
    /// Postęp: każda zmiana stanu hosta (z wątku roboczego - <see cref="IProgress{T}"/> przenosi ją do UI).
    /// </summary>
    public async Task RunAsync(IProgress<SshKeyInstallItem>? progress, CancellationToken ct)
    {
        try
        {
            foreach (var item in Items)
            {
                item.Message = item.Reason = null;
                item.HostKeyLearned = false;
                if (ct.IsCancellationRequested)
                {
                    item.State = SshKeyInstallState.Cancelled;
                    progress?.Report(item);
                    continue;
                }
                item.State = SshKeyInstallState.Running;
                progress?.Report(item);
                try
                {
                    var r = await InstallOneAsync(item, ct).ConfigureAwait(false);
                    item.State = r == SshKeyInstallResult.Added ? SshKeyInstallState.Added : SshKeyInstallState.AlreadyPresent;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    item.State = SshKeyInstallState.Cancelled;
                    item.Message = null;
                }
                catch (RemoteCancelledException)
                {
                    item.State = SshKeyInstallState.Skipped;
                    item.Message = L.T("anulowano logowanie (hasło albo klucz serwera)");
                }
                catch (Exception ex)
                {
                    item.State = SshKeyInstallState.Failed;
                    item.Message = Describe(item.Target, ex);
                    item.Reason = Reason(item.Target, ex);
                }
                progress?.Report(item);
            }
        }
        finally
        {
            lock (_shared) _shared.Clear(); // hasła partii tylko do jej końca
        }
    }

    async Task<SshKeyInstallResult> InstallOneAsync(SshKeyInstallItem item, CancellationToken ct)
    {
        var t = item.Target;
        var c = t.Connection;
        var trustedBefore = c.HostKeySha256;
        // Otwarta sesja plików (np. panel na tym serwerze): bez ponownego logowania.
        if (!t.OneOff && Remote.IsConnected(c))
        {
            var pooled = await Remote.ClientAsync(c, ct).ConfigureAwait(false);
            return await SshKeys.InstallAsync(pooled, _key, ct, SshFolder).ConfigureAwait(false);
        }
        SftpClient client;
        try
        {
            client = await ConnectAsync(c, AskFor(t), ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex) when (t.OneOff && c.Auth == RemoteAuth.Key && ex.InnerException is SshAuthenticationException)
        {
            // Terminal SSH z kluczem hosta, którego serwer nie przyjął: jak ssh - spróbuj hasłem konta.
            c.Auth = RemoteAuth.Password;
            c.KeyPath = null;
            item.Message = L.T("serwer nie przyjął klucza hosta, zalogowano hasłem");
            client = await ConnectAsync(c, AskFor(t), ct).ConfigureAwait(false);
        }
        finally
        {
            if (t.OneOff && c.HostKeySha256 != null && c.HostKeySha256 != trustedBefore) item.HostKeyLearned = true;
        }
        try
        {
            return await SshKeys.InstallAsync(client, _key, ct, SshFolder).ConfigureAwait(false);
        }
        finally
        {
            try { client.Disconnect(); } catch { }
            client.Dispose();
        }
    }

    /// <summary>
    /// Jednorazowa sesja; przerwanie nie czeka na limit czasu łączenia (do 20 s) - sesja zestawiana w tle jest
    /// zamykana, gdy się skończy. Nic jeszcze nie zostało zapisane na serwerze, więc host kończy się czysto.
    /// </summary>
    static async Task<SftpClient> ConnectAsync(RemoteConnection c, Func<SecretQuestion, SecretAnswer?> ask, CancellationToken ct)
    {
        var connecting = Remote.ConnectOnceAsync(c, ask, ct);
        try
        {
            return await connecting.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !connecting.IsCompleted)
        {
            _ = connecting.ContinueWith(x =>
            {
                if (x.Status != TaskStatus.RanToCompletion) return;
                try { x.Result.Disconnect(); } catch { }
                x.Result.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>Pytanie o hasło dla jednego hosta: najpierw hasło partii (raz), potem okno.</summary>
    Func<SecretQuestion, SecretAnswer?> AskFor(SshKeyTarget t)
    {
        bool sharedTried = false;
        return q =>
        {
            var slot = q.ForKey ? "key:" + NormalizePath(q.Connection.KeyPath) : "password";
            lock (_shared)
            {
                if (!sharedTried && _shared.TryGetValue(slot, out var s))
                {
                    sharedTried = true;
                    return new SecretAnswer(s, Remember: false);
                }
            }
            var ask = _ask ?? Remote.AskSecret;
            var a = ask?.Invoke(q with { CanRemember = !t.OneOff, OfferBatch = true });
            if (a == null) return null;
            if (a.ForBatch)
                lock (_shared) _shared[slot] = a.Secret;
            // Jednorazowe połączenie nie ma wpisu w bazie - nie zapisujemy hasła pod jego nazwą.
            return t.OneOff && a.Remember ? a with { Remember = false } : a;
        };
    }

    /// <summary>Czytelny opis błędu instalacji (bez stosu wywołań).</summary>
    public static string Describe(SshKeyTarget t, Exception ex) => ex switch
    {
        HostKeyChangedException => L.T($"klucz serwera się zmienił - połączenie zablokowane (oczekiwany {((HostKeyChangedException)ex).Expected}). ") +
                                   L.T("Jeśli wiesz, że serwer zmienił klucz: menu hosta → „Edytuj…” → „Klucze serwerów…”."),
        SshOperationTimeoutException => L.T($"serwer {t.Connection.Host}:{t.Connection.Port} nie odpowiada"),
        SocketException se => L.T($"nie można połączyć z {t.Connection.Host}:{t.Connection.Port} ({se.Message})"),
        Renci.SshNet.Common.SftpPermissionDeniedException => L.T("brak uprawnień do ~/.ssh albo authorized_keys na serwerze"),
        SshConnectionException sc when sc.Message.Contains("subsystem", StringComparison.OrdinalIgnoreCase) =>
            L.T("serwer nie ma usługi SFTP (subsystem sftp) - klucz trzeba dopisać ręcznie"),
        _ => ex.Message.Replace("\r", "").Replace("\n\n", " ").Replace('\n', ' '),
    };

    /// <summary>Ten sam błąd w dwóch, trzech słowach; null = nieznany.</summary>
    static string? Reason(SshKeyTarget t, Exception ex) => ex switch
    {
        HostKeyChangedException => L.T("inny klucz serwera"),
        SshOperationTimeoutException => L.T("nie odpowiada"),
        SocketException => L.T("brak połączenia"),
        SftpPermissionDeniedException => L.T("brak uprawnień"),
        SshConnectionException sc when sc.Message.Contains("subsystem", StringComparison.OrdinalIgnoreCase) => L.T("serwer bez SFTP"),
        _ when ex is SshAuthenticationException || ex.InnerException is SshAuthenticationException => t.Connection.Auth == RemoteAuth.Key ? L.T("klucz odrzucony") : L.T("złe hasło"),
        _ => null,
    };

    // ---------------------------------------------------------- zmiany bazy

    /// <summary>
    /// „Przełącz na logowanie tym kluczem” dla hostów: host dostaje klucz (terminal SSH i połączenia kluczem), połączenia
    /// SFTP hosta logujące się hasłem jako ten sam użytkownik co cel instalacji przechodzą na klucz, a te z logowaniem
    /// automatycznym (domyślnym) próbują go jako pierwszego. Zwraca połączenia
    /// do rozłączenia i wpisy magazynu do usunięcia (hasło konta albo hasło do poprzedniego klucza - nie pasują do nowego).
    /// Wołać w <c>HostActions.Save(db => …)</c>; hosty szuka po Id w <paramref name="db"/>.
    /// </summary>
    /// <param name="sharing">Wspólne ustawienia są włączone (<see cref="HostKeys.KeepOwn"/>).</param>
    public static SshKeySwitchResult SwitchToKey(HostsDatabase db, IEnumerable<SshKeyTarget> targets, string keyPath, bool sharing = false)
    {
        var changed = new List<RemoteConnection>();
        var secrets = new List<string>();
        int hosts = 0;
        foreach (var t in targets)
        {
            if (db.Hosts.FirstOrDefault(h => h.Id == t.HostId) is not { } host) continue;
            hosts++;
            var before = host.Clone();
            host.KeyPath = keyPath;
            HostKeys.KeepOwn(host, before, sharing);
            foreach (var (_, c) in HostEdit.FileMethods(host))
            {
                if (c.Protocol != RemoteProtocol.Sftp) continue;
                if (c.Auth == RemoteAuth.Key)
                {
                    if (SamePath(c.KeyPath, keyPath)) continue;
                    c.KeyPath = keyPath; // klucz hosta jest wspólny dla jego połączeń kluczem (jak HostEdit.Prepare)
                }
                else if (c.Auth == RemoteAuth.Password && string.Equals(c.User, t.Connection.User, StringComparison.Ordinal))
                {
                    c.Auth = RemoteAuth.Key;
                    c.KeyPath = keyPath;
                }
                else if (c.Auth == RemoteAuth.Auto && string.Equals(c.User, t.Connection.User, StringComparison.Ordinal))
                {
                    if (SamePath(c.KeyPath, keyPath)) continue;
                    c.KeyPath = keyPath; // zostaje automatycznie: ten klucz idzie pierwszy, a zapamiętane hasło jest w zapasie
                    changed.Add(c);
                    continue;
                }
                else continue;
                changed.Add(c);
                secrets.Add(c.CredentialTarget);
            }
        }
        return new SshKeySwitchResult(hosts, changed, Unused(db, changed, secrets));
    }

    /// <summary>Wpisy do usunięcia bez tych, z których korzysta jeszcze inny sposób (np. duplikat hosta).</summary>
    static List<string> Unused(HostsDatabase db, List<RemoteConnection> changed, IEnumerable<string> targets) =>
        targets.Distinct().Where(t => !db.Connections.Any(c => c.CredentialTarget == t && !changed.Any(x => ReferenceEquals(x, c)))).ToList();

    /// <summary>
    /// „Przełącz na hasło konta” (np. zapomniane hasło do klucza): połączenia SFTP hosta logujące się kluczem przechodzą
    /// na hasło. Plik klucza zostaje w hoście (terminal SSH dalej go używa); hasło do klucza do usunięcia z magazynu.
    /// </summary>
    public static SshKeySwitchResult SwitchToPassword(HostsDatabase db, string hostId)
    {
        var changed = new List<RemoteConnection>();
        if (db.Hosts.FirstOrDefault(h => h.Id == hostId) is not { } host) return new SshKeySwitchResult(0, changed, new());
        foreach (var (_, c) in HostEdit.FileMethods(host))
        {
            if (c.Protocol != RemoteProtocol.Sftp || c.Auth != RemoteAuth.Key) continue;
            c.Auth = RemoteAuth.Password;
            changed.Add(c);
        }
        return new SshKeySwitchResult(changed.Count > 0 ? 1 : 0, changed, Unused(db, changed, changed.Select(c => c.CredentialTarget)));
    }

    /// <summary>
    /// Jednorazowe połączenie dla terminala SSH: zaufany klucz serwera trafia do sposobu SSH hosta (następna instalacja
    /// nie pyta drugi raz, zmieniony klucz = blokada jak w plikach). False = nie ma już hosta albo sposobu.
    /// </summary>
    public static bool StoreHostKey(HostsDatabase db, SshKeyTarget t)
    {
        if (!t.OneOff || t.Connection.HostKeySha256 == null) return false;
        var m = db.Hosts.FirstOrDefault(h => h.Id == t.HostId)?.Methods.FirstOrDefault(x => x.Id == t.Method.Id);
        if (m == null || m.Kind != HostMethodKind.Ssh) return false;
        m.HostKeyAlgorithm = t.Connection.HostKeyAlgorithm;
        m.HostKeySha256 = t.Connection.HostKeySha256;
        return true;
    }

    /// <summary>Ta sama ścieżka pliku (Windows bez wielkości liter).</summary>
    public static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(NormalizePath(a), NormalizePath(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    static string NormalizePath(string? p)
    {
        if (string.IsNullOrEmpty(p)) return "";
        try { return Path.GetFullPath(p); }
        catch { return p; }
    }
}
