using System.Text;
using System.Text.Json;
using Android.Runtime;
using Android.Security.Keystore;
using Explorer3000.Services;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace Explorer3000.Android.Services;

/// <summary>
/// Magazyn haseł na Androidzie (odpowiednik Menedżera poświadczeń / Secret Service): hasła zaszyfrowane AES-GCM
/// kluczem z Android Keystore (klucz nie opuszcza sprzętowego magazynu i nie da się go wyjąć z telefonu), szyfrogramy
/// w <c>secrets.json</c> w folderze konfiguracji. Bez klucza (np. kopia przywrócona na innym telefonie) odczyt daje
/// null - program zapyta o hasło od nowa.
/// </summary>
public sealed class KeystoreSecretStore : ISecretStore
{
    const string Alias = "explorer3000-secrets";
    const string Transformation = "AES/GCM/NoPadding";

    sealed class Entry
    {
        public string User { get; set; } = "";
        public string Iv { get; set; } = "";
        public string Data { get; set; } = "";
    }

    readonly object _gate = new();
    readonly string _file;

    public KeystoreSecretStore(string? dir = null)
    {
        _file = Path.Combine(dir ?? ConfigService.Dir, "secrets.json");
    }

    public string? Get(string target)
    {
        lock (_gate)
        {
            if (!Load().TryGetValue(target, out var e)) return null;
            try
            {
                var cipher = Cipher.GetInstance(Transformation)!;
                cipher.Init(CipherMode.DecryptMode, Key(), new GCMParameterSpec(128, Convert.FromBase64String(e.Iv)));
                return Encoding.UTF8.GetString(cipher.DoFinal(Convert.FromBase64String(e.Data))!);
            }
            catch
            {
                return null; // inny klucz (kopia z innego telefonu) albo uszkodzony wpis
            }
        }
    }

    public void Set(string target, string user, string secret)
    {
        lock (_gate)
        {
            var cipher = Cipher.GetInstance(Transformation)!;
            cipher.Init(CipherMode.EncryptMode, Key());
            var data = cipher.DoFinal(Encoding.UTF8.GetBytes(secret))!;
            var all = Load();
            all[target] = new Entry { User = user, Iv = Convert.ToBase64String(cipher.GetIV()!), Data = Convert.ToBase64String(data) };
            Save(all);
        }
    }

    public void Delete(string target)
    {
        lock (_gate)
        {
            var all = Load();
            if (all.Remove(target)) Save(all);
        }
    }

    public bool Exists(string target)
    {
        lock (_gate) return Load().ContainsKey(target);
    }

    public IReadOnlyList<SecretEntry>? List()
    {
        lock (_gate) return Load().Select(kv => new SecretEntry(kv.Key, kv.Value.User)).ToList();
    }

    Dictionary<string, Entry> Load()
    {
        try
        {
            if (File.Exists(_file))
                return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_file)) ?? new();
        }
        catch { } // uszkodzony plik: jak pusty (hasła trzeba podać od nowa)
        return new();
    }

    void Save(Dictionary<string, Entry> all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _file, overwrite: true);
    }

    static IKey Key()
    {
        var ks = KeyStore.GetInstance("AndroidKeyStore")!;
        ks.Load(null);
        if (ks.ContainsAlias(Alias) && ks.GetKey(Alias, null) is { } existing) return existing;
        var gen = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
        gen.Init(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
            .SetKeySize(256)
            .Build());
        return gen.GenerateKey()!;
    }
}
