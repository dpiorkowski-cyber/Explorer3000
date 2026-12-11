using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Explorer3000.Models;

namespace Explorer3000.Services;

/// <summary>
/// Baza hostów obok config.json: <c>hosts.json</c> (jawna) albo <c>hosts.e3k</c> (zaszyfrowana hasłem głównym,
/// <see cref="SecureBox"/>). Zaszyfrowana baza startuje zablokowana; odblokowuje ją pierwsze użycie sekcji Hosty
/// albo połączenia z serwerem. Klucz z hasła zostaje w pamięci do zablokowania albo końca programu.
/// Hasła do serwerów są osobno, w magazynie systemu - nigdy w tych plikach.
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

    public HostsStore(string? dir = null) => _dir = dir ?? ConfigService.Dir;

    public string PlainPath => Path.Combine(_dir, "hosts.json");
    public string EncryptedPath => Path.Combine(_dir, "hosts.e3k");

    /// <summary>Baza na dysku jest zaszyfrowana hasłem głównym.</summary>
    public bool IsEncrypted { get; private set; }

    /// <summary>Zaszyfrowana i jeszcze nieodblokowana: <see cref="Database"/> jest pusta, zapis jest zablokowany.</summary>
    public bool IsLocked => IsEncrypted && _key == null;

    /// <summary>Zmiana bazy (odblokowanie, import, zapis) - pasek boczny się przebudowuje.</summary>
    public event Action? Changed;

    public HostsDatabase Database
    {
        get { lock (_gate) return _db; }
    }

    /// <summary>Połączenia plikowe z bazy (kopia listy - bezpieczna z wątku łączenia).</summary>
    public IReadOnlyList<RemoteConnection> Connections
    {
        get { lock (_gate) return _db.Connections.ToList(); }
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
            IsEncrypted = File.Exists(EncryptedPath);
            _db = new HostsDatabase();
            if (IsEncrypted) return;
            try
            {
                if (File.Exists(PlainPath))
                    _db = JsonSerializer.Deserialize<HostsDatabase>(File.ReadAllText(PlainPath), Json) ?? new HostsDatabase();
            }
            catch
            {
                // Uszkodzony plik: kopia do wglądu, start z pustą bazą (zapis nie nadpisze kopii).
                try { File.Copy(PlainPath, PlainPath + ".broken", overwrite: true); } catch { }
            }
        }
    }

    /// <summary>Odblokowuje zaszyfrowaną bazę. <see cref="WrongPasswordException"/> przy złym haśle.</summary>
    public void Unlock(string password)
    {
        var data = File.ReadAllBytes(EncryptedPath);
        var plain = SecureBox.Decrypt(data, password, out var key);
        try
        {
            var db = JsonSerializer.Deserialize<HostsDatabase>(plain, Json) ?? new HostsDatabase();
            lock (_gate)
            {
                _key?.Dispose();
                _key = key;
                _db = db;
            }
        }
        finally
        {
            Array.Clear(plain);
        }
        Changed?.Invoke();
    }

    /// <summary>Zapomina klucz i zawartość (np. „Zablokuj teraz”). Niezapisane zmiany przepadają - zapis jest od razu po każdej zmianie.</summary>
    public void Lock()
    {
        if (!IsEncrypted) return;
        lock (_gate)
        {
            _key?.Dispose();
            _key = null;
            _db = new HostsDatabase();
        }
        Changed?.Invoke();
    }

    /// <summary>Zapisuje bazę (atomowo: plik tymczasowy i zamiana). Zablokowanej nie da się zapisać.</summary>
    public void Save()
    {
        lock (_gate)
        {
            if (IsLocked) throw new InvalidOperationException("Baza hostów jest zablokowana.");
            CleanGroups(_db);
            var json = JsonSerializer.SerializeToUtf8Bytes(_db, Json);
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
        Changed?.Invoke();
    }

    /// <summary>Włącza hasło główne (albo zmienia je): zapis zaszyfrowany, jawny plik usunięty.</summary>
    public void SetPassword(string password)
    {
        if (IsLocked) throw new InvalidOperationException("Najpierw odblokuj bazę hostów.");
        var key = SecureBox.DeriveKey(password);
        lock (_gate)
        {
            _key?.Dispose();
            _key = key;
            IsEncrypted = true;
        }
        Save();
        try { File.Delete(PlainPath); } catch { }
        try { File.Delete(PlainPath + ".broken"); } catch { }
    }

    /// <summary>Wyłącza hasło główne: baza znowu w jawnym hosts.json.</summary>
    public void RemovePassword()
    {
        if (IsLocked) throw new InvalidOperationException("Najpierw odblokuj bazę hostów.");
        lock (_gate)
        {
            IsEncrypted = false;
            _key?.Dispose();
            _key = null;
        }
        Save();
        try { File.Delete(EncryptedPath); } catch { }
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
    /// Zmiana bazy (dodanie, edycja, usunięcie hosta, zwinięcie grupy) pod blokadą - wątki łączenia czytają
    /// <see cref="Connections"/> równolegle - i od razu zapis. Zablokowana baza: wyjątek, nic nie zmienia.
    /// </summary>
    public void Update(Action<HostsDatabase> change)
    {
        lock (_gate)
        {
            if (IsLocked) throw new InvalidOperationException("Baza hostów jest zablokowana.");
            change(_db);
        }
        Save();
    }

    /// <summary>Kolejność grup: istniejące grupy hostów w zapisanej kolejności, nowe na końcu.</summary>
    static void CleanGroups(HostsDatabase db)
    {
        var used = db.Hosts.Select(h => h.Group ?? "").Where(g => g.Length > 0).Distinct(StringComparer.CurrentCulture).ToList();
        db.GroupOrder = db.GroupOrder.Where(used.Contains).Concat(used.Where(g => !db.GroupOrder.Contains(g))).ToList();
        // Zwinięta może być też grupa nadrzędna („Klienci” przy hostach w „Klienci/ACME”).
        db.CollapsedGroups = db.CollapsedGroups.Where(g => used.Any(u => u == g || u.StartsWith(g + "/", StringComparison.Ordinal))).Distinct().ToList();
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
