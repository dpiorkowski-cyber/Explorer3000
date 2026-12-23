using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using Explorer3000.Services.Sharing;

namespace Explorer3000.Services;

/// <summary>
/// Windows przy udostępnianiu: profil sieci (przy „Publicznej” wbudowane serwery nie startują) i zapora
/// (reguła dla programu w profilu „Prywatna” - zakłada ją instalator, a tu zapas z oknem administratora).
/// Wszystko przez COM bez dodatkowych bibliotek; błąd odczytu = „nie wiadomo”, nic nie blokuje.
/// </summary>
public static class ShareSystem
{
    /// <summary>Nazwa reguły - ta sama w instalatorze (packaging/windows), żeby nie dublować.</summary>
    public const string RuleName = "Explorer3000 LAN sharing";

    public enum Firewall { Unknown, Off, Allowed, Blocked, NoRule }

    /// <summary>
    /// Sieci (nazwy), w których jest ten komputer pod adresami podawanymi innym urządzeniom, z profilem
    /// „Publiczna”. Pusta lista = wszystkie prywatne / domenowe albo nie wiadomo.
    /// </summary>
    public static (IReadOnlyList<string> Public, bool AnyPrivate) PublicNetworks()
    {
        var pub = new List<string>();
        bool priv = false;
        try
        {
            // Karty z adresami, które pokazujemy (LanAddresses) → ich Id (GUID) → kategoria sieci z NLM.
            var lan = LanAddresses.Get().Select(a => a.Address).ToHashSet();
            var ids = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.GetIPProperties().UnicastAddresses.Any(u => lan.Contains(u.Address)))
                .Select(n => Guid.TryParse(n.Id, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty)
                .ToHashSet();
            if (ids.Count == 0) return (pub, false);
            // Jawne interfejsy: wyliczanie przez IDispatch (dynamic) rzuca „Value does not fall within the expected range”.
            var t = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if (t == null || Activator.CreateInstance(t) is not Nlm.INetworkListManager nlm) return (pub, false);
            var list = nlm.GetNetworkConnections();
            while (list.Next(1, out var conn, out uint fetched) == 0 && fetched == 1 && conn != null)
            {
                if (!ids.Contains(conn.GetAdapterId())) continue;
                var net = conn.GetNetwork();
                if (net.GetCategory() == 0) pub.Add(net.GetName()); // 0 publiczna, 1 prywatna, 2 domena
                else priv = true;
            }
        }
        catch { }
        return (pub.Distinct().ToList(), priv);
    }

    /// <summary>Network List Manager (netlistmgr.h) - tylko metody potrzebne do kategorii sieci karty.</summary>
    static class Nlm
    {
        [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        public interface INetworkListManager
        {
            [return: MarshalAs(UnmanagedType.IUnknown)] object GetNetworks(int flags);
            [return: MarshalAs(UnmanagedType.IUnknown)] object GetNetwork(Guid id);
            IEnumNetworkConnections GetNetworkConnections();
        }

        [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        public interface IEnumNetworkConnections
        {
            [return: MarshalAs(UnmanagedType.IUnknown)] object NewEnum();
            [PreserveSig] int Next(uint celt, out INetworkConnection? item, out uint fetched);
        }

        [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        public interface INetworkConnection
        {
            INetwork GetNetwork();
            [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
            [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
            int GetConnectivity();
            Guid GetConnectionId();
            Guid GetAdapterId();
        }

        [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        public interface INetwork
        {
            [return: MarshalAs(UnmanagedType.BStr)] string GetName();
            void SetName([MarshalAs(UnmanagedType.BStr)] string name);
            [return: MarshalAs(UnmanagedType.BStr)] string GetDescription();
            void SetDescription([MarshalAs(UnmanagedType.BStr)] string description);
            Guid GetNetworkId();
            int GetDomainType();
            [return: MarshalAs(UnmanagedType.IUnknown)] object GetNetworkConnections();
            void GetTimeCreatedAndConnected(out uint createdLow, out uint createdHigh, out uint connectedLow, out uint connectedHigh);
            [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnectedToInternet();
            [return: MarshalAs(UnmanagedType.VariantBool)] bool IsConnected();
            int GetConnectivity();
            int GetCategory();
        }
    }

    /// <summary>Otwiera ustawienia sieci (zmiana profilu na „Prywatna”).</summary>
    public static void OpenNetworkSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true }); } catch { }
    }

    /// <summary>Stan zapory dla tego programu w profilu „Prywatna” (wolne: kilkaset reguł - nie w wątku UI).</summary>
    public static Firewall Check(string? exe = null)
    {
        exe ??= Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return Firewall.Unknown;
        try
        {
            var t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (t == null) return Firewall.Unknown;
            var pol = Activator.CreateInstance(t)!;
            // FirewallEnabled jest właściwością z indeksem (profil) - przez IDispatch.
            var enabled = t.InvokeMember("FirewallEnabled", BindingFlags.GetProperty, null, pol, new object[] { 2 });
            if (enabled is bool on && !on) return Firewall.Off;
            return ScanRules(pol, exe);
        }
        catch
        {
            return Firewall.Unknown;
        }
    }

    /// <summary>Reguły przychodzące programu w profilu „Prywatna” (osobno - do sprawdzenia także przy wyłączonej zaporze).</summary>
    static Firewall ScanRules(object policy, string exe)
    {
        try
        {
            bool allow = false, block = false;
            dynamic d = policy;
            foreach (dynamic r in d.Rules)
            {
                string? app = r.ApplicationName;
                if (app == null || !string.Equals(app, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (!(bool)r.Enabled || (int)r.Direction != 1 || ((int)r.Profiles & 2) == 0) continue;
                int proto = r.Protocol;
                if (proto != 6 && proto != 256) continue; // TCP albo dowolny
                if ((int)r.Action == 1) allow = true; else block = true;
            }
            // Reguła blokująca wygrywa z zezwalającą (tak działa zapora).
            return block ? Firewall.Blocked : allow ? Firewall.Allowed : Firewall.NoRule;
        }
        catch
        {
            return Firewall.Unknown;
        }
    }

    /// <summary>
    /// Zakłada regułę (połączenia przychodzące do programu w profilu „Prywatna”) i usuwa blokujące - okno
    /// administratora. False = anulowane albo błąd.
    /// </summary>
    public static bool AddRule(string? exe = null)
    {
        exe ??= Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return false;
        // Usunięcie wszystkich reguł przychodzących programu (także blokujących z okna zapory) i jedna nowa.
        var cmd = $"/c netsh advfirewall firewall delete rule name=all dir=in program=\"{exe}\" & " + // i18n: bez tłumaczenia
                  $"netsh advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exe}\" enable=yes profile=private"; // i18n: bez tłumaczenia
        try
        {
            using var p = Process.Start(new ProcessStartInfo(SystemTools.Cmd, cmd)
            {
                // Folder systemowy: cmd szuka „netsh” najpierw w bieżącym folderze.
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.SystemDirectory,
            });
            p?.WaitForExit(30000);
            return Check(exe) == Firewall.Allowed;
        }
        catch
        {
            return false; // anulowane okno UAC
        }
    }
}
