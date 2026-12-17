using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Baza hostów obok config.json: <c>hosts.json</c> (jawna) albo <c>hosts.e3k</c> (zaszyfrowana hasłem głównym,
/// <see cref="SecureBox"/>). Zaszyfrowana baza startuje zablokowana; odblokowuje ją pierwsze użycie sekcji Hosty
/// albo połączenia z serwerem. Klucz z hasła zostaje w pamięci do zablokowania albo końca programu.
///
/// Hasła do serwerów: przy jawnej bazie w magazynie systemu (Menedżer poświadczeń / Secret Service), nigdy w pliku.
/// Przy haśle głównym - w zaszyfrowanym pliku (<see cref="VaultSecretStore"/>), każde dodatkowo zaszyfrowane osobno
/// tym samym kluczem: w pamięci leżą tylko szyfrogramy, a jawne hasło powstaje na chwilę w <see cref="GetSecret"/>.
/// Wszystkie metody są bezpieczne z wielu wątków (łączenie SFTP pyta o hasło z wątku w tle).
/// </summary>
public sealed class HostsStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    readonly string _dir;
    readonly object _gate = new();
    SecureBox.Key? _key;
    HostsDatabase _db = new();

    /// <summary>Hasła w zaszyfrowanej bazie (cel → szyfrogram). Puste przy bazie jawnej i zablokowanej.</summary>
    Dictionary<string, StoredSecret> _secrets = NewSecrets();

    public HostsStore(string? dir = null) => _dir = dir ?? ConfigService.Dir;

    public string PlainPath => Path.Combine(_dir, "hosts.json");
    public string EncryptedPath => Path.Combine(_dir, "hosts.e3k");

    /// <summary>Plik bazy, który jest teraz w użyciu (do pokazania w oknie „Baza hostów”).</summary>
    public string CurrentPath => IsEncrypted ? EncryptedPath : PlainPath;

    /// <summary>Baza na dysku jest zaszyfrowana hasłem głównym.</summary>
    public bool IsEncrypted { get; private set; }

    /// <summary>Zaszyfrowana i jeszcze nieodblokowana: <see cref="Database"/> jest pusta, zapis jest zablokowany.</summary>
    public bool IsLocked => IsEncrypted && _key == null;

    /// <summary>
    /// Zmiana bazy (odblokowanie, import, zapis, blokada) - pasek boczny się przebudowuje. Z ustawionym
    /// <see cref="EventContext"/> zawsze w wątku UI (z innego wątku przez Post, czyli chwilę później).
    /// </summary>
    public event Action? Changed;

    /// <summary>Kontekst wątku UI dla <see cref="Changed"/> (odblokowanie idzie w tle, bo Argon2 trwa ułamek sekundy).</summary>
    public SynchronizationContext? EventContext { get; set; }

    void RaiseChanged()
    {
        var ctx = EventContext;
        if (ctx == null || SynchronizationContext.Current?.GetType() == ctx.GetType()) Changed?.Invoke();
        else ctx.Post(_ => Changed?.Invoke(), null);
    }

    /// <summary>Tuż przed zablokowaniem (baza jeszcze pełna): aplikacja rozłącza sesje, które wzięły hasło z bazy.</summary>
    public event Action? Locking;

    public HostsDatabase Database
    {
        get { lock (_gate) return _db; }
    }

    /// <summary>Połączenia plikowe z bazy (kopia listy - bezpieczna z wątku łączenia).</summary>
    public IReadOnlyList<RemoteConnection> Connections
    {
        get { lock (_gate) return _db.Connections.ToList(); }
    }

    static Dictionary<string, StoredSecret> NewSecrets(IDictionary<string, StoredSecret>? from = null)
    {
        // Cele są małymi literami, ale słownik z pliku nie zna porównywania bez wielkości liter - odtwarzamy je.
        var d = new Dictionary<string, StoredSecret>(StringComparer.OrdinalIgnoreCase);
        if (from != null)
            foreach (var (k, v) in from)
                if (!string.IsNullOrEmpty(k) && v != null && !string.IsNullOrEmpty(v.Data)) d[k] = v;
        return d;
    }

    public static HostsStore Load(string? dir = null)
    {
        var s = new HostsStore(dir);
        s.Reload();
        return s;
    }

    void Reload()
    {
        lock (_gate)
        {
            _key?.Dispose();
            _key = null;
            _secrets = NewSecrets();
            IsEncrypted = File.Exists(EncryptedPath);
            _db = new HostsDatabase();
            if (IsEncrypted) return;
            try
            {
                if (File.Exists(PlainPath))
                    _db = JsonSerializer.Deserialize<HostsDatabase>(File.ReadAllText(PlainPath), Json) ?? new HostsDatabase();
                _db.Secrets = null; // jawny plik nie może nieść haseł
            }
            catch
            {
                // Uszkodzony plik: kopia do wglądu, start z pustą bazą (zapis nie nadpisze kopii).
                try { File.Copy(PlainPath, PlainPath + ".broken", overwrite: true); } catch { }
            }
        }
    }

    /// <summary>Odblokowuje zaszyfrowaną bazę. <see cref="WrongPasswordException"/> przy złym haśle. Argon2: nie w wątku UI.</summary>
    public void Unlock(string password)
    {
        var data = File.ReadAllBytes(EncryptedPath);
        var plain = SecureBox.Decrypt(data, password, out var key);
        try
        {
            var db = JsonSerializer.Deserialize<HostsDatabase>(plain, Json) ?? new HostsDatabase();
            var secrets = NewSecrets(db.Secrets);
            db.Secrets = null;
            lock (_gate)
            {
                _key?.Dispose();
                _key = key;
                _db = db;
                _secrets = secrets;
            }
        }
        catch
        {
            key.Dispose();
            throw;
        }
        finally
        {
            Array.Clear(plain);
        }
        RaiseChanged();
    }

    /// <summary>Czy to jest obecne hasło główne (odszyfrowuje plik i nic nie zmienia). Argon2: nie w wątku UI.</summary>
    public bool CheckPassword(string password)
    {
        if (!IsEncrypted) return false;
        try
        {
            var plain = SecureBox.Decrypt(File.ReadAllBytes(EncryptedPath), password);
            Array.Clear(plain);
            return true;
        }
        catch (WrongPasswordException)
        {
            return false;
        }
    }

    /// <summary>
    /// Zapomina klucz, bazę i hasła (np. „Zablokuj teraz”, bezczynność, blokada ekranu). Niezapisane zmiany nie
    /// przepadają - zapis jest od razu po każdej zmianie. Klucz jest zerowany; o napisach .NET zob. <see cref="VaultSecretStore"/>.
    /// </summary>
    public void Lock()
    {
        if (!IsEncrypted || IsLocked) return;
        try { Locking?.Invoke(); } catch { }
        lock (_gate)
        {
            _key?.Dispose();
            _key = null;
            _db = new HostsDatabase();
            _secrets = NewSecrets();
        }
        RaiseChanged();
    }

    /// <summary>Zapisuje bazę (atomowo: plik tymczasowy i zamiana). Zablokowanej nie da się zapisać.</summary>
    public void Save() => SaveCore(notify: true);

    /// <summary>
    /// Zmiana bazy (dodanie, edycja, usunięcie hosta, zwinięcie grupy, scalenie importu) pod blokadą - wątki łączenia
    /// czytają <see cref="Connections"/> równolegle - i od razu zapis. Zablokowana baza: wyjątek, nic nie zmienia.
    /// </summary>
    public void Update(Action<HostsDatabase> change)
    {
        lock (_gate)
        {
            if (IsLocked) throw new InvalidOperationException(L.T("Baza hostów jest zablokowana."));
            change(_db);
            _db.Secrets = null;
        }
        Save();
    }

    void SaveCore(bool notify)
    {
        lock (_gate)
        {
            if (IsLocked) throw new InvalidOperationException(L.T("Baza hostów jest zablokowana."));
            CleanGroups(_db);
            _db.Secrets = null;
            byte[] json;
            if (IsEncrypted && _secrets.Count > 0)
            {
                // Przez drzewo JSON, a nie kopię klasy: pola dodane do HostsDatabase w przyszłości też się zapiszą.
                var node = JsonSerializer.SerializeToNode(_db, Json)!.AsObject();
                node[nameof(HostsDatabase.Secrets)] = JsonSerializer.SerializeToNode(_secrets, Json);
                json = Encoding.UTF8.GetBytes(node.ToJsonString(Json));
            }
            else
            {
                json = JsonSerializer.SerializeToUtf8Bytes(_db, Json);
            }
            try
            {
                if (IsEncrypted) WriteAtomic(EncryptedPath, SecureBox.Encrypt(json, _key!));
                else WriteAtomic(PlainPath, json);
            }
            finally
            {
                Array.Clear(json);
            }
        }
        if (notify) RaiseChanged();
    }

    /// <summary>
    /// Włącza hasło główne albo je zmienia (baza odblokowana): zapis zaszyfrowany nowym kluczem, jawny plik usunięty.
    /// Hasła z bazy są przeszyfrowane nowym kluczem. Argon2: nie w wątku UI.
    /// Przeniesienie haseł z magazynu systemu robi <see cref="VaultSecretStore.EnablePassword"/>.
    /// </summary>
    public void SetPassword(string password)
    {
        if (IsLocked) throw new InvalidOperationException(L.T("Najpierw odblokuj bazę hostów."));
        var key = SecureBox.DeriveKey(password);
        lock (_gate)
        {
            var old = _key;
            if (old != null && _secrets.Count > 0)
            {
                var re = NewSecrets();
                foreach (var (target, s) in _secrets)
                {
                    var plain = SecureBox.Decrypt(Convert.FromBase64String(s.Data), old);
                    try { re[target] = new StoredSecret { User = s.User, Data = Convert.ToBase64String(SecureBox.Encrypt(plain, key)) }; }
                    finally { Array.Clear(plain); }
                }
                _secrets = re;
            }
            _key = key;
            old?.Dispose();
            IsEncrypted = true;
        }
        Save();
        try { File.Delete(PlainPath); } catch { }
        try { File.Delete(PlainPath + ".broken"); } catch { }
    }

    /// <summary>
    /// Wyłącza hasło główne: baza znowu w jawnym hosts.json. Hasła z bazy przepadają - przeniesienie ich
    /// do magazynu systemu robi wcześniej <see cref="VaultSecretStore.DisablePassword"/>.
    /// </summary>
    public void RemovePassword()
    {
        if (IsLocked) throw new InvalidOperationException(L.T("Najpierw odblokuj bazę hostów."));
        lock (_gate)
        {
            IsEncrypted = false;
            _key?.Dispose();
            _key = null;
            _secrets = NewSecrets();
        }
        Save();
        try { File.Delete(EncryptedPath); } catch { }
    }

    /// <summary>
    /// „Nie pamiętam hasła głównego”: zaszyfrowany plik jest odkładany (nie usuwany - hasło może się przypomnieć)
    /// jako <c>hosts.e3k.odlozona-data</c>, a program startuje z pustą jawną bazą, do której można zaimportować kopię.
    /// Zwraca ścieżkę odłożonego pliku.
    /// </summary>
    public string SetAsideEncrypted()
    {
        string aside;
        lock (_gate)
        {
            if (!IsEncrypted) throw new InvalidOperationException(L.T("Baza hostów nie jest zaszyfrowana."));
            aside = EncryptedPath + ".odlozona-" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
            File.Move(EncryptedPath, aside);
        }
        Reload();
        RaiseChanged();
        return aside;
    }

    // ---------------------------------------------------------- hasła w zaszyfrowanej bazie

    /// <summary>Cele haseł zapisanych w bazie (bez samych haseł).</summary>
    public IReadOnlyList<string> SecretTargets
    {
        get { lock (_gate) return _secrets.Keys.ToList(); }
    }

    public int SecretCount
    {
        get { lock (_gate) return _secrets.Count; }
    }

    /// <summary>Czy w odblokowanej bazie jest hasło pod tym celem (bez odszyfrowania).</summary>
    public bool HasSecret(string target)
    {
        lock (_gate) return IsEncrypted && _key != null && _secrets.ContainsKey(target);
    }

    /// <summary>Odszyfrowuje jedno hasło (null: brak, baza jawna albo zablokowana). Bufor jawnych bajtów jest zerowany.</summary>
    public string? GetSecret(string target)
    {
        lock (_gate)
        {
            if (!IsEncrypted || _key == null || !_secrets.TryGetValue(target, out var s)) return null;
            byte[] plain;
            try
            {
                plain = SecureBox.Decrypt(Convert.FromBase64String(s.Data), _key);
            }
            catch (Exception ex) when (ex is FormatException or WrongPasswordException or InvalidDataException)
            {
                return null; // uszkodzony wpis - zapyta o hasło
            }
            try { return Encoding.UTF8.GetString(plain); }
            finally { Array.Clear(plain); }
        }
    }

    /// <summary>Zapisuje hasło w zaszyfrowanej bazie (od razu na dysk). Wyjątek, gdy baza jawna albo zablokowana.</summary>
    public void SetSecret(string target, string user, string secret) => SetSecrets(new[] { (target, user, secret) });

    /// <summary>Kilka haseł naraz, jeden zapis pliku (przeniesienie z magazynu systemu, import).</summary>
    public void SetSecrets(IEnumerable<(string Target, string User, string Secret)> items)
    {
        lock (_gate)
        {
            if (!IsEncrypted || _key == null) throw new InvalidOperationException(L.T("Baza hostów jest zablokowana - hasło nie zostało zapamiętane."));
            foreach (var (target, user, secret) in items)
            {
                var plain = Encoding.UTF8.GetBytes(secret);
                try { _secrets[target] = new StoredSecret { User = user, Data = Convert.ToBase64String(SecureBox.Encrypt(plain, _key)) }; }
                finally { Array.Clear(plain); }
            }
            SaveCore(notify: false); // hasła nie są widoczne w pasku - bez przebudowy
        }
    }

    /// <summary>Usuwa hasło z bazy (jeśli jest i baza jest odblokowana). True = usunięto.</summary>
    public bool DeleteSecret(string target)
    {
        lock (_gate)
        {
            if (_key == null || !_secrets.Remove(target)) return false;
            SaveCore(notify: false);
            return true;
        }
    }

    /// <summary>Użytkownik zapisany przy haśle (do przeniesienia z powrotem do magazynu systemu).</summary>
    public string? SecretUser(string target)
    {
        lock (_gate) return _secrets.TryGetValue(target, out var s) ? s.User : null;
    }

    /// <summary>
    /// Przenosi połączenia SFTP zapisane w config.json (sprzed sekcji Hosty) do bazy: każde jako host z „Pliki”
    /// i „Terminal SSH”. Zwraca liczbę przeniesionych; wołający czyści <c>cfg.RemoteConnections</c> i zapisuje config.
    /// Zablokowana baza: nic nie robi (przeniesie po odblokowaniu).
    /// </summary>
    public int MigrateFrom(AppConfig cfg)
    {
        if (IsLocked || cfg.RemoteConnections.Count == 0) return 0;
        int moved = 0;
        lock (_gate)
        {
            foreach (var c in cfg.RemoteConnections)
            {
                if (_db.Connections.Any(x => x.Id == c.Id)) continue;
                var host = new HostEntry
                {
                    Name = c.Name,
                    Address = c.Host,
                    User = c.User,
                    KeyPath = c.Auth == RemoteAuth.Key ? c.KeyPath : null,
                };
                host.Methods.Add(new HostMethod { Kind = HostMethodKind.Files, Connection = c });
                if (c.Protocol == RemoteProtocol.Sftp) host.Methods.Add(new HostMethod { Kind = HostMethodKind.Ssh, Port = c.Port == 22 ? null : c.Port });
                _db.Hosts.Add(host);
                moved++;
            }
        }
        if (moved > 0) Save();
        return moved;
    }

    /// <summary>
    /// Grupy: zapisane (także puste - pusta grupa nie znika, usuwa ją „Usuń grupę”) w swojej kolejności,
    /// potem nowe grupy hostów. Zwinięte tylko te, które istnieją (także nadrzędne, np. „Klienci” przy „Klienci/ACME”).
    /// </summary>
    static void CleanGroups(HostsDatabase db)
    {
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        var used = db.Hosts.Select(h => HostsTree.NormalizeGroup(h.Group)).Where(g => g.Length > 0);
        db.GroupOrder = db.GroupOrder.Select(HostsTree.NormalizeGroup).Where(g => g.Length > 0)
            .Concat(used).Distinct(cmp).ToList();
        var all = db.GroupOrder;
        db.CollapsedGroups = db.CollapsedGroups.Where(g => all.Any(u => cmp.Equals(u, g) || u.StartsWith(g + "/", StringComparison.CurrentCultureIgnoreCase)))
            .Distinct().ToList();
        db.ExpandedHosts = (db.ExpandedHosts ?? new()).Where(id => db.Hosts.Any(h => h.Id == id)).Distinct().ToList();
    }

    void WriteAtomic(string path, byte[] data)
    {
        Directory.CreateDirectory(_dir);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        }
        File.Move(tmp, path, overwrite: true);
    }
}
