using System.Runtime.InteropServices;
using System.Text;
using Explorer3000.Services;

namespace Explorer3000.Services;

/// <summary>
/// Hasła połączeń w Menedżerze poświadczeń Windows (poświadczenia ogólne, trwałe dla użytkownika na tym komputerze,
/// szyfrowane przez system). Widoczne w Panelu sterowania → Menedżer poświadczeń jako „Explorer3000/sftp/...”.
/// </summary>
public sealed class CredentialStore : ISecretStore
{
    const int CRED_TYPE_GENERIC = 1;
    const int CRED_PERSIST_LOCAL_MACHINE = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref CREDENTIAL cred, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string target, int type, int flags, out IntPtr cred);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string target, int type, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredEnumerateW(string? filter, int flags, out int count, out IntPtr credentials);

    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr buffer);

    const int ERROR_NOT_FOUND = 1168;

    /// <summary>Filtr wpisów programu w <see cref="List()"/> (Menedżer poświadczeń porównuje nazwy bez wielkości liter).</summary>
    public const string OwnFilter = "Explorer3000/*";

    public string? Get(string target)
    {
        if (!CredReadW(target, CRED_TYPE_GENERIC, 0, out var ptr)) return null;
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            if (c.CredentialBlob == IntPtr.Zero || c.CredentialBlobSize == 0) return "";
            var bytes = new byte[c.CredentialBlobSize];
            Marshal.Copy(c.CredentialBlob, bytes, 0, bytes.Length);
            var s = Encoding.Unicode.GetString(bytes);
            Array.Clear(bytes);
            return SecretMask.Remember(s);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public void Set(string target, string user, string secret)
    {
        SecretMask.Remember(secret);
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = target,
                Comment = L.T("Explorer3000: hasło połączenia"),
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CRED_PERSIST_LOCAL_MACHINE,
                UserName = user,
            };
            if (!CredWriteW(ref c, 0)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            // Wyzerowanie kopii hasła w pamięci niezarządzanej przed zwolnieniem.
            for (int i = 0; i < bytes.Length; i++) Marshal.WriteByte(blob, i, 0);
            Marshal.FreeHGlobal(blob);
            Array.Clear(bytes);
        }
    }

    public void Delete(string target) => CredDeleteW(target, CRED_TYPE_GENERIC, 0);

    /// <summary>Czy wpis istnieje. Hasło nie jest kopiowane z bufora systemu (zwalniany od razu).</summary>
    public bool Exists(string target)
    {
        if (!CredReadW(target, CRED_TYPE_GENERIC, 0, out var ptr)) return false;
        CredFree(ptr);
        return true;
    }

    /// <summary>Wpisy programu (ogólne, „Explorer3000/…”): cel i użytkownik, bez haseł.</summary>
    public IReadOnlyList<SecretEntry>? List() => List(OwnFilter);

    /// <summary>Wpisy ogólne pasujące do filtra („prefiks*”). Czytany jest tylko nagłówek wpisu - hasło zostaje w buforze systemu.</summary>
    public static IReadOnlyList<SecretEntry> List(string filter)
    {
        if (!CredEnumerateW(filter, 0, out var count, out var array))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == ERROR_NOT_FOUND) return Array.Empty<SecretEntry>();
            throw new System.ComponentModel.Win32Exception(error);
        }
        try
        {
            var list = new List<SecretEntry>(count);
            for (int i = 0; i < count; i++)
            {
                var c = Marshal.PtrToStructure<CREDENTIAL>(Marshal.ReadIntPtr(array, i * IntPtr.Size));
                if (c.Type != CRED_TYPE_GENERIC || string.IsNullOrEmpty(c.TargetName)) continue;
                list.Add(new SecretEntry(c.TargetName, c.UserName ?? ""));
            }
            return list;
        }
        finally
        {
            CredFree(array);
        }
    }
}
