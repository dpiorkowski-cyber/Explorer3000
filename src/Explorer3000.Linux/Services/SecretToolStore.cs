using System.Diagnostics;
using Explorer3000.Services;
using Tmds.DBus.Protocol;

namespace Explorer3000.Linux.Services;

/// <summary>
/// Hasła połączeń w Secret Service (GNOME Keyring / KWallet) przez <c>secret-tool</c> (pakiet libsecret-tools).
/// Sekret idzie przez standardowe wejście, nigdy w argumentach (te widać w liście procesów).
/// Bez secret-tool hasła nie są zapamiętywane - program pyta przy każdym połączeniu.
///
/// Lista „Zapisane hasła” (<see cref="Exists"/>, <see cref="List"/>) pyta Secret Service wprost przez D-Bus
/// (<see cref="SecretServiceBus"/>) - same atrybuty, bez pobierania haseł (secret-tool search zawsze wypisuje sekret).
/// </summary>
public sealed class SecretToolStore : ISecretStore
{
    public const string Attr = "explorer3000-target";

    public static bool Available => Desktop.Which("secret-tool") != null;

    /// <summary>
    /// Instaluje secret-tool z repozytorium dystrybucji jako root (pkexec - systemowe okno hasła; z pakietu programu to
    /// zależność, ale wersja tar.gz i stare instalacje mogą go nie mieć). Null = gotowe, inaczej komunikat.
    /// </summary>
    public static async Task<string?> InstallAsync()
    {
        var family = SystemPackages.Current;
        var hint = SystemPackages.Hint(SystemPackages.SecretTool);
        if (!File.Exists("/usr/bin/pkexec")) return L.F("Brak programu pkexec - zainstaluj w terminalu: {0}", hint);
        if (!SystemPackages.CanInstall(family)) return L.F("Zainstaluj secret-tool menedżerem pakietów systemu: {0}", hint);
        try
        {
            var error = await LinuxUpdates.InstallPackagesAsync([SystemPackages.SecretTool.Name(family)]).ConfigureAwait(false);
            if (error != null) return error;
            return Available ? null : L.T("Pakiet zainstalowany, ale nie widać programu secret-tool.");
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    static (int Code, string Out, string Error) Run(string? stdin, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("secret-tool")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin != null,
                UseShellExecute = false,
                // secret-tool przyjmuje i oddaje UTF-8; bez tego o kodowaniu decyduje LANG (np. ISO-8859-1 psuje polskie znaki).
                StandardOutputEncoding = new System.Text.UTF8Encoding(false),
                StandardInputEncoding = stdin != null ? new System.Text.UTF8Encoding(false) : null,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "");
            if (stdin != null)
            {
                p.StandardInput.Write(stdin);
                p.StandardInput.Close();
            }
            var errors = p.StandardError.ReadToEndAsync(); // nieodebrane komunikaty zatrzymałyby program
            var output = p.StandardOutput.ReadToEnd();
            var error = errors.Wait(10000) ? errors.Result.Trim() : "";
            p.WaitForExit(10000);
            return (p.ExitCode, output, error);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    public string? Get(string target)
    {
        if (!Available) return null;
        var (code, output, _) = Run(null, "lookup", Attr, target);
        return code == 0 ? SecretMask.Remember(output) : null;
    }

    public void Set(string target, string user, string secret)
    {
        SecretMask.Remember(secret);
        if (!Available) throw new InvalidOperationException(L.T($"Brak secret-tool ({SystemPackages.Hint(SystemPackages.SecretTool)}) - hasło nie zostało zapamiętane."));
        var (code, _, error) = Run(secret, "store", "--label=Explorer3000: " + target, Attr, target, "user", user);
        if (code != 0) // wołający dopisuje „Nie udało się zapisać hasła…”, tu powód i co zrobić
            throw new InvalidOperationException(L.T("Magazyn haseł systemu nie działa albo jest zablokowany. Włącz lub odblokuj KWallet (KDE) albo GNOME Keyring i spróbuj ponownie.")
                                                + (error.Length > 0 ? "\n\n" + error : ""));
    }

    public void Delete(string target)
    {
        if (Available) Run(null, "clear", Attr, target);
    }

    /// <summary>
    /// Czy wpis istnieje: D-Bus SearchItems po atrybucie (bez hasła; widzi też wpisy zablokowanego pęku kluczy).
    /// Bez szyny / usługi: odczyt przez secret-tool i natychmiastowe odrzucenie hasła.
    /// </summary>
    public bool Exists(string target)
    {
        try
        {
            return SecretServiceBus.Exists(Attr, target);
        }
        catch (Exception ex)
        {
            Trace.WriteLine(L.T($"Secret Service (D-Bus) niedostępny, sprawdzam przez secret-tool: {ex.Message}"));
            return Get(target) != null;
        }
    }

    /// <summary>Wpisy z atrybutem programu w odblokowanych pękach kluczy (D-Bus); null, gdy się nie da.</summary>
    public IReadOnlyList<SecretEntry>? List()
    {
        try
        {
            return SecretServiceBus.ListByAttribute(Attr);
        }
        catch (Exception ex)
        {
            Trace.WriteLine(L.T($"Lista Secret Service (D-Bus) niedostępna: {ex.Message}"));
            return null;
        }
    }
}

/// <summary>
/// Secret Service (<c>org.freedesktop.secrets</c>) przez D-Bus sesji, tylko odczyt atrybutów - bez metod, które
/// zwracają hasła (GetSecrets) i bez odblokowywania (żadnych okien z pytaniem). Jedno połączenie na program.
/// </summary>
static class SecretServiceBus
{
    const string BusName = "org.freedesktop.secrets";
    const string ServicePath = "/org/freedesktop/secrets";
    const string ServiceIface = "org.freedesktop.Secret.Service";
    const string CollectionIface = "org.freedesktop.Secret.Collection";
    const string ItemIface = "org.freedesktop.Secret.Item";
    const string PropertiesIface = "org.freedesktop.DBus.Properties";
    const int MaxItems = 20000;

    static readonly SemaphoreSlim Gate = new(1, 1);
    static DBusConnection? _conn;

    /// <summary>Czy jakikolwiek wpis (odblokowany albo zablokowany) ma atrybut o tej wartości.</summary>
    public static bool Exists(string attribute, string value) => Run(async conn =>
    {
        var (unlocked, locked) = await SearchAsync(conn, attribute, value);
        return unlocked.Count + locked.Count > 0;
    });

    /// <summary>
    /// Wpisy z atrybutem <paramref name="attribute"/> (wartość = cel) we wszystkich kolekcjach. Atrybuty wpisów
    /// zablokowanej kolekcji bywają niedostępne - takie wpisy się nie pokażą (cele hostów i tak sprawdza <see cref="Exists"/>).
    /// </summary>
    public static IReadOnlyList<SecretEntry> ListByAttribute(string attribute) => Run(async conn =>
    {
        var result = new List<SecretEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (var collection in await PathsAsync(conn, ServicePath, ServiceIface, "Collections"))
        {
            List<string> items;
            try { items = await PathsAsync(conn, collection, CollectionIface, "Items"); }
            catch (DBusErrorReplyException) { continue; }
            foreach (var item in items)
            {
                if (++count > MaxItems) return result;
                if (!seen.Add(item)) continue;
                Dictionary<string, string> attrs;
                try { attrs = await AttributesAsync(conn, item); }
                catch (DBusErrorReplyException) { continue; }
                if (attrs.TryGetValue(attribute, out var target) && target.Length > 0)
                    result.Add(new SecretEntry(target, attrs.TryGetValue("user", out var u) ? u : ""));
            }
        }
        return result;
    });

    /// <summary>Wywołanie w wątku puli (nie blokuje kontekstu UI), z limitem czasu; zerwane połączenie jest odtwarzane.</summary>
    static T Run<T>(Func<DBusConnection, Task<T>> work) => Task.Run(async () =>
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var conn = _conn;
            if (conn == null)
            {
                var address = DBusAddress.Session ?? throw new InvalidOperationException(L.T("Brak szyny sesji D-Bus."));
                conn = new DBusConnection(address);
                try { await conn.ConnectAsync().ConfigureAwait(false); }
                catch
                {
                    conn.Dispose();
                    throw;
                }
                _conn = conn;
            }
            try
            {
                return await work(conn).WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not DBusErrorReplyException)
            {
                // Połączenie mogło paść (albo usługa nie odpowiada) - następne wywołanie połączy od nowa.
                _conn = null;
                conn.Dispose();
                throw;
            }
        }
        finally
        {
            Gate.Release();
        }
    }).GetAwaiter().GetResult();

    static Task<(List<string> Unlocked, List<string> Locked)> SearchAsync(DBusConnection conn, string attribute, string value)
    {
        MessageBuffer message;
        var w = conn.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(BusName, ServicePath, ServiceIface, "SearchItems", "a{ss}", MessageFlags.None);
            var dict = w.WriteDictionaryStart();
            w.WriteDictionaryEntryStart();
            w.WriteString(attribute);
            w.WriteString(value);
            w.WriteDictionaryEnd(dict);
            message = w.CreateMessage();
        }
        finally
        {
            w.Dispose();
        }
        return conn.CallMethodAsync(message, static (Message m, object? _) =>
        {
            var r = m.GetBodyReader();
            var unlocked = ReadPaths(ref r);
            var locked = ReadPaths(ref r);
            return (unlocked, locked);
        }, null);
    }

    static MessageBuffer PropertyGet(DBusConnection conn, string path, string iface, string name)
    {
        var w = conn.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(BusName, path, PropertiesIface, "Get", "ss", MessageFlags.None);
            w.WriteString(iface);
            w.WriteString(name);
            return w.CreateMessage();
        }
        finally
        {
            w.Dispose();
        }
    }

    static Task<List<string>> PathsAsync(DBusConnection conn, string path, string iface, string name) =>
        conn.CallMethodAsync(PropertyGet(conn, path, iface, name), static (Message m, object? _) =>
        {
            var r = m.GetBodyReader();
            var sig = r.ReadSignatureAsString();
            if (sig != "ao") throw new InvalidDataException(L.T($"Nieoczekiwany typ właściwości: {sig}"));
            return ReadPaths(ref r);
        }, null);

    static Task<Dictionary<string, string>> AttributesAsync(DBusConnection conn, string item) =>
        conn.CallMethodAsync(PropertyGet(conn, item, ItemIface, "Attributes"), static (Message m, object? _) =>
        {
            var r = m.GetBodyReader();
            var sig = r.ReadSignatureAsString();
            if (sig != "a{ss}") throw new InvalidDataException(L.T($"Nieoczekiwany typ atrybutów: {sig}"));
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            var end = r.ReadDictionaryStart();
            while (r.HasNext(end))
            {
                r.AlignStruct();
                var key = r.ReadString();
                d[key] = r.ReadString();
            }
            return d;
        }, null);

    static List<string> ReadPaths(ref Reader r)
    {
        var list = new List<string>();
        var end = r.ReadArrayStart(DBusType.ObjectPath);
        while (r.HasNext(end))
        {
            if (list.Count >= MaxItems) throw new InvalidDataException(L.T("Za dużo wpisów."));
            list.Add(r.ReadObjectPathAsString());
        }
        return list;
    }
}
