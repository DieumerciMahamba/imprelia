using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Imprelia.Net;

public sealed record NetIf(string Name, string Description, int Index, IPAddress Address, IPAddress Mask, bool Virtual, string Kind = "", string Gateway = "", List<string>? Dns = null, bool Automatic = true)
{
    public bool Contains(IPAddress a)
    {
        byte[] x = Address.GetAddressBytes(), y = a.GetAddressBytes(), m = Mask.GetAddressBytes();
        if (y.Length != 4) return false;
        for (var i = 0; i < 4; i++) if ((x[i] & m[i]) != (y[i] & m[i])) return false;
        return true;
    }
}

public static partial class Interfaces
{
    [GeneratedRegex(@"virtualbox|vmware|hyper-v|vethernet|wsl|tap-|wintun|wireguard|openvpn|vpn|tunnel|loopback|bluetooth|npcap|docker|zerotier|tailscale", RegexOptions.IgnoreCase)]
    private static partial Regex VirtualNames();

    public static List<NetIf> All()
    {
        var l = new List<NetIf>();
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); } catch (NetworkInformationException) { return l; }
        foreach (var n in all)
        {
            try
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var p = n.GetIPProperties();
                var idx = p.GetIPv4Properties()?.Index ?? 0;
                foreach (var a in p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                    l.Add(new NetIf(n.Name, n.Description, idx, a.Address, a.IPv4Mask, VirtualNames().IsMatch(n.Name + " " + n.Description) || n.NetworkInterfaceType is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
                    {
                        Kind = n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Câble", Gateway = p.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))?.Address.ToString() ?? "",
                        Dns = p.DnsAddresses.Where(d => d.AddressFamily == AddressFamily.InterNetwork).Select(d => d.ToString()).ToList(), Automatic = p.GetIPv4Properties()?.IsDhcpEnabled ?? true
                    });
            }
            catch (NetworkInformationException) { }
        }
        return l;
    }

    public static List<NetIf> Used(Settings s) => All().Where(i => !s.IgnoredInterfaces.Contains(i.Name) && (s.UseVirtualInterfaces || !i.Virtual))
        // La vraie adresse d'abord : celle qui mene a la box, le cable avant le Wi-Fi.
        .OrderBy(i => i.Virtual).ThenBy(i => i.Gateway.Length == 0).ThenBy(i => i.Address.ToString().StartsWith("169.254")).ThenBy(i => i.Kind == "Wi-Fi").ToList();

    /// <summary>Adresses d'un reseau local (jamais Internet).</summary>
    public static bool IsLocalNetwork(IPAddress? a)
    {
        if (a is null) return false;
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        var b = a.GetAddressBytes();
        if (b.Length == 4) return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254;
        return a.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
    }
}
