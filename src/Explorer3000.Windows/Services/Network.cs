using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Explorer3000.Services;

/// <summary>
/// Dyski i udziały sieciowe (SMB) na Windows: zmapowane dyski (także odłączone, gdy serwer jest wyłączony),
/// logowanie do udziału systemowym oknem poświadczeń (z „Zapamiętaj” w Menedżerze poświadczeń), systemowe
/// okno „Mapuj dysk sieciowy”, odłączanie i lista udziałów serwera (<c>\\serwer</c>).
/// </summary>
public static class Network
{
    public sealed record MappedDrive(string Letter, string Remote, bool Connected)
    {
        public string Root => Letter + @"\";
        public string DisplayName => $"{ShareName(Remote)} ({Letter})";
    }

    /// <summary>Zmapowane dyski: połączone (z <see cref="DriveInfo"/>) i zapamiętane w profilu (HKCU\Network), także odłączone.</summary>
    public static List<MappedDrive> MappedDrives()
    {
        var map = new Dictionary<string, MappedDrive>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey("Network");
            if (key != null)
            {
                foreach (var name in key.GetSubKeyNames())
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub?.GetValue("RemotePath") is string remote && name.Length == 1)
                        map[name.ToUpperInvariant() + ":"] = new MappedDrive(name.ToUpperInvariant() + ":", remote, false);
                }
            }
        }
        catch { }
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Network) continue;
                var letter = d.Name.TrimEnd('\\');
                var remote = RemoteOf(letter) ?? (map.TryGetValue(letter, out var m) ? m.Remote : letter);
                map[letter] = new MappedDrive(letter, remote, DriveList.Ready(d));
            }
            catch { }
        }
        return map.Values.OrderBy(m => m.Letter).ToList();
    }

    /// <summary>Nazwa udziału z <c>\\serwer\udział</c> („udział na serwer”), jak w Eksploratorze.</summary>
    public static string ShareName(string unc)
    {
        var parts = unc.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[^1]} ({parts[0]})" : parts.Length == 1 ? parts[0] : unc;
    }

    /// <summary><c>\\serwer</c> bez udziału - folderu nie ma, panel pokazuje listę udziałów.</summary>
    public static bool IsServerRoot(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return false;
        var rest = path[2..].TrimEnd('\\');
        return rest.Length > 0 && !rest.Contains('\\');
    }

    /// <summary><c>\\serwer\udział\…</c> → <c>\\serwer\udział</c>; dla innych ścieżek null.</summary>
    public static string? ShareRoot(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || IsServerRoot(path)) return null;
        var parts = path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $@"\\{parts[0]}\{parts[1]}" : null;
    }

    /// <summary>Serwer z <c>\\serwer\…</c>.</summary>
    public static string? ServerOf(string path)
    {
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var parts = path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 1 ? @"\\" + parts[0] : null;
    }

    /// <summary>Błąd, po którym warto zapytać o login i hasło (brak dostępu, złe poświadczenia).</summary>
    public static bool NeedsLogin(Exception ex) =>
        ex is UnauthorizedAccessException ||
        (ex.HResult & 0xFFFF) is ERROR_ACCESS_DENIED or ERROR_LOGON_FAILURE or ERROR_SESSION_CREDENTIAL_CONFLICT or ERROR_BAD_USERNAME;

    /// <summary>
    /// Serwer wpuszcza tylko gościa (np. udział Samby z „gość”), a Windows 10/11 blokuje gości SMB
    /// (ERROR_SMB_GUEST_LOGON_BLOCKED). Pomaga logowanie kontem z serwera.
    /// </summary>
    public static bool GuestBlocked(Exception ex) => (ex.HResult & 0xFFFF) == ERROR_SMB_GUEST_LOGON_BLOCKED;

    /// <summary>
    /// Łączy z udziałem albo serwerem (<c>\\serwer\IPC$</c>). Najpierw bieżące albo zapamiętane poświadczenia,
    /// a gdy nie wystarczą (albo <paramref name="prompt"/>) - systemowe okno logowania z „Zapamiętaj moje
    /// poświadczenia”. Null = połączono, inaczej opis błędu (pusty, gdy użytkownik anulował).
    /// <paramref name="user"/> (np. z hosta w „Hosty”) - to konto od razu wpisane w oknie logowania.
    /// </summary>
    public static string? Connect(IntPtr owner, string remote, bool prompt, string? user = null)
    {
        var target = IsServerRoot(remote) ? remote.TrimEnd('\\') + @"\IPC$" : ShareRoot(remote) ?? remote;
        var nr = new NETRESOURCE { dwType = RESOURCETYPE_DISK, lpRemoteName = target };
        uint flags = CONNECT_INTERACTIVE | CONNECT_CMD_SAVECRED | (prompt ? CONNECT_PROMPT : 0);
        int r = WNetAddConnection3(owner, ref nr, null, string.IsNullOrWhiteSpace(user) ? null : user, flags);
        if (r == ERROR_SESSION_CREDENTIAL_CONFLICT && !prompt) return null; // już połączono innymi poświadczeniami
        return r switch
        {
            0 => null,
            ERROR_CANCELLED => "",
            _ => Message(r),
        };
    }

    /// <summary>
    /// Konto, którym Windows jest połączony z udziałem (po logowaniu w oknie systemowym), np. „jan” albo „SERWER\jan”;
    /// null = brak połączenia albo konto bieżącego użytkownika Windows.
    /// </summary>
    public static string? ConnectedUser(string path)
    {
        if (ShareRoot(path) is not { } root) return null;
        var sb = new System.Text.StringBuilder(256);
        int len = sb.Capacity;
        if (WNetGetUser(root, sb, ref len) != 0) return null;
        var user = sb.ToString();
        // Konto Microsoft: Windows dokleja „MicrosoftAccount\” także do konta podanego dla serwera Samby.
        const string msa = @"MicrosoftAccount\";
        if (user.StartsWith(msa, StringComparison.OrdinalIgnoreCase)) user = user[msa.Length..];
        var self = Environment.UserName;
        return user.Length == 0 || user.EndsWith(@"\" + self, StringComparison.OrdinalIgnoreCase)
            || string.Equals(user, self, StringComparison.OrdinalIgnoreCase) ? null : user;
    }

    /// <summary>Systemowe okno „Mapuj dysk sieciowy”. True, gdy coś zmapowano.</summary>
    public static bool ShowMapDialog(IntPtr owner) => WNetConnectionDialog(owner, RESOURCETYPE_DISK) == 0;

    /// <summary>Odłącza zmapowany dysk (także z profilu, żeby nie wrócił po restarcie). Null = gotowe.</summary>
    public static string? Disconnect(string letter, bool force)
    {
        int r = WNetCancelConnection2(letter.TrimEnd('\\'), CONNECT_UPDATE_PROFILE, force);
        if (r == ERROR_NOT_CONNECTED)
        {
            // Odłączony dysk zapamiętany w profilu: wystarczy usunąć wpis.
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Network\" + letter.TrimEnd(':', '\\'), throwOnMissingSubKey: false);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
        return r == 0 ? null : Message(r);
    }

    /// <summary>Ponownie łączy odłączony zmapowany dysk (np. po włączeniu serwera). Null = połączono.</summary>
    public static string? Reconnect(IntPtr owner, MappedDrive drive)
    {
        var nr = new NETRESOURCE { dwType = RESOURCETYPE_DISK, lpLocalName = drive.Letter, lpRemoteName = drive.Remote };
        int r = WNetAddConnection3(owner, ref nr, null, null, CONNECT_INTERACTIVE | CONNECT_CMD_SAVECRED);
        if (r is ERROR_ALREADY_ASSIGNED or ERROR_DEVICE_ALREADY_REMEMBERED)
        {
            // Wpis w profilu blokuje literę - zapamiętane połączenie przywraca się samo przy dostępie.
            r = WNetRestoreSingleConnection(owner, drive.Letter, true);
        }
        return r switch
        {
            0 => null,
            ERROR_CANCELLED => "",
            _ => Message(r),
        };
    }

    /// <summary>Udziały dyskowe serwera (bez ukrytych <c>C$</c>, <c>ADMIN$</c>…). Rzuca wyjątek z kodem błędu Win32.</summary>
    public static List<string> Shares(string server)
    {
        var name = server.TrimStart('\\').TrimEnd('\\');
        var list = new List<string>();
        int resume = 0;
        int r;
        do
        {
            r = NetShareEnum(name, 1, out var buf, MAX_PREFERRED_LENGTH, out int read, out _, ref resume);
            if (r is not (0 or ERROR_MORE_DATA))
                throw new IOException(Message(r)) { HResult = unchecked((int)0x80070000) | r };
            try
            {
                int size = Marshal.SizeOf<SHARE_INFO_1>();
                for (int i = 0; i < read; i++)
                {
                    var info = Marshal.PtrToStructure<SHARE_INFO_1>(buf + i * size);
                    if ((info.shi1_type & 0xFF) != STYPE_DISKTREE || (info.shi1_type & STYPE_SPECIAL) != 0) continue;
                    if (info.shi1_netname.EndsWith('$')) continue;
                    list.Add(info.shi1_netname);
                }
            }
            finally
            {
                NetApiBufferFree(buf);
            }
        } while (r == ERROR_MORE_DATA);
        return list.OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static string? RemoteOf(string letter)
    {
        var sb = new System.Text.StringBuilder(512);
        int len = sb.Capacity;
        return WNetGetConnection(letter, sb, ref len) == 0 ? sb.ToString() : null;
    }

    static string Message(int code) => new System.ComponentModel.Win32Exception(code).Message;

    // ------------------------------------------------------------------ Win32

    const int RESOURCETYPE_DISK = 1;
    const uint CONNECT_UPDATE_PROFILE = 0x1;
    const uint CONNECT_INTERACTIVE = 0x8;
    const uint CONNECT_PROMPT = 0x10;
    const uint CONNECT_CMD_SAVECRED = 0x1000;
    const int ERROR_ACCESS_DENIED = 5;
    const int ERROR_ALREADY_ASSIGNED = 85;
    const int ERROR_MORE_DATA = 234;
    const int ERROR_BAD_USERNAME = 2202;
    const int ERROR_NOT_CONNECTED = 2250;
    const int ERROR_DEVICE_ALREADY_REMEMBERED = 1202;
    const int ERROR_CANCELLED = 1223;
    const int ERROR_SESSION_CREDENTIAL_CONFLICT = 1219;
    const int ERROR_LOGON_FAILURE = 1326;
    const int ERROR_SMB_GUEST_LOGON_BLOCKED = 1272;
    const int MAX_PREFERRED_LENGTH = -1;
    const uint STYPE_DISKTREE = 0;
    const uint STYPE_SPECIAL = 0x80000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NETRESOURCE
    {
        public int dwScope;
        public int dwType;
        public int dwDisplayType;
        public int dwUsage;
        public string? lpLocalName;
        public string? lpRemoteName;
        public string? lpComment;
        public string? lpProvider;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHARE_INFO_1
    {
        public string shi1_netname;
        public uint shi1_type;
        public string shi1_remark;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetAddConnection3W")]
    static extern int WNetAddConnection3(IntPtr hwnd, ref NETRESOURCE res, string? password, string? user, uint flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetGetUserW")]
    static extern int WNetGetUser(string? name, System.Text.StringBuilder user, ref int length);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetCancelConnection2W")]
    static extern int WNetCancelConnection2(string name, uint flags, bool force);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetGetConnectionW")]
    static extern int WNetGetConnection(string localName, System.Text.StringBuilder remoteName, ref int length);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetRestoreSingleConnectionW")]
    static extern int WNetRestoreSingleConnection(IntPtr hwnd, string localName, bool useUi);

    [DllImport("mpr.dll")]
    static extern int WNetConnectionDialog(IntPtr hwnd, int type);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetShareEnum(string server, int level, out IntPtr buf, int prefMaxLen, out int entriesRead, out int totalEntries, ref int resumeHandle);

    [DllImport("netapi32.dll")]
    static extern int NetApiBufferFree(IntPtr buf);
}
