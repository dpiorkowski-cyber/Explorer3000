using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Explorer3000.Services.Sharing;

/// <summary>
/// Wbudowane serwery przyjmują tylko połączenia z sieci lokalnej: 10/8, 172.16/12, 192.168/16, link-local
/// (169.254/16, fe80::/10), IPv6 ULA (fc00::/7) i ten komputer. Adres IPv4 zapisany jako IPv6 (::ffff:a.b.c.d) liczy się jak IPv4.
/// Uwaga: CGNAT 100.64/10 (Tailscale, sieci operatorów) celowo poza listą - to nie jest „moja sieć domowa”.
/// </summary>
public static class LanFilter
{
    public static bool IsLocal(IPAddress? address)
    {
        if (address == null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return address.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
        }
        return false;
    }

    public static bool IsLocal(EndPoint? endPoint) => endPoint is IPEndPoint ip && IsLocal(ip.Address);
}

/// <summary>Adres komputera w sieci lokalnej do pokazania innym urządzeniom.</summary>
/// <param name="Interface">Nazwa karty sieciowej, np. „Wi-Fi”, „Ethernet”, „enp3s0”.</param>
/// <param name="Likely">Karta fizyczna (Ethernet / Wi-Fi) z bramą - pierwsza na liście adresów.</param>
public sealed record LanAddress(IPAddress Address, string Interface, bool Likely);

public static class LanAddresses
{
    /// <summary>
    /// Adresy IPv4 tego komputera w sieci lokalnej, najpierw karty fizyczne z bramą domyślną. Pomija karty
    /// wirtualne (WSL, Hyper-V, Docker, VirtualBox, VMware, VPN), bo inne urządzenia ich nie widzą.
    /// </summary>
    public static IReadOnlyList<LanAddress> Get()
    {
        var list = new List<LanAddress>();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch { return list; }
        foreach (var nic in nics)
        {
            try
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (IsVirtual(nic.Name) || IsVirtual(nic.Description)) continue;
                var props = nic.GetIPProperties();
                // Android: bram .NET tam nie podaje, a typ karty bywa nieznany - wystarczy nazwa (wlan0, eth0).
                bool gateway = OperatingSystem.IsAndroid() || HasGateway(props);
                bool physical = OperatingSystem.IsAndroid()
                    ? nic.Name.StartsWith("wlan", StringComparison.OrdinalIgnoreCase) || nic.Name.StartsWith("eth", StringComparison.OrdinalIgnoreCase)
                    : nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet;
                foreach (var u in props.UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(u.Address) || !LanFilter.IsLocal(u.Address)) continue;
                    if (u.Address.GetAddressBytes() is [169, 254, ..]) continue; // bez DHCP - nikt tego adresu nie wpisze
                    list.Add(new LanAddress(u.Address, nic.Name, physical && gateway));
                }
            }
            catch
            {
                // karta zniknęła w trakcie
            }
        }
        return list.OrderByDescending(a => a.Likely).ThenBy(a => a.Interface, StringComparer.OrdinalIgnoreCase).ToList();
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("android")]
    static bool HasGateway(IPInterfaceProperties props) =>
        props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

    // rmnet, ccmni, dummy: dane komórkowe i karty pomocnicze w telefonach z Androidem (operator daje adresy 10.x).
    static readonly string[] VirtualMarks =
    {
        "vEthernet", "WSL", "Hyper-V", "VirtualBox", "VMware", "docker", "br-", "veth", "virbr", "vboxnet",
        "vmnet", "tailscale", "ZeroTier", "WireGuard", "wg", "tun", "tap", "Npcap", "Loopback",
        "rmnet", "ccmni", "dummy",
    };

    internal static bool IsVirtual(string? name) =>
        !string.IsNullOrEmpty(name) && VirtualMarks.Any(m => m.Length <= 3
            ? name.StartsWith(m, StringComparison.OrdinalIgnoreCase)
            : name.Contains(m, StringComparison.OrdinalIgnoreCase));
}
