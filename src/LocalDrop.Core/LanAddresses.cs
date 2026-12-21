using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LocalDrop.Core;

public static class LanAddresses
{
    private static readonly string[] VirtualWords =
    {
        "vpn", "tap", "tun", "virtual", "radmin", "hyper-v", "vethernet", "wsl",
        "tailscale", "zerotier", "wireguard", "docker", "vmware", "virtualbox", "sing-box", "tunnel"
    };

    public static IReadOnlyList<AddressInfo> GetCandidates()
    {
        var found = new List<(int Score, AddressInfo Info)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                IPInterfaceProperties props;
                try { props = nic.GetIPProperties(); } catch { continue; }

                var text = (nic.Name + " " + nic.Description).ToLowerInvariant();
                var looksVirtual = VirtualWords.Any(text.Contains);
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !g.Address.Equals(IPAddress.Any));

                var score = 0;
                if (hasGateway) score += 100;
                if (!looksVirtual) score += 70;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) score += 15;
                else if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet) score += 10;

                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var b = ua.Address.GetAddressBytes();
                    if (IPAddress.IsLoopback(ua.Address)) continue;
                    if (b[0] == 169 && b[1] == 254) continue;

                    var s = score;
                    if (b[0] == 192 && b[1] == 168) s += 20;
                    else if (b[0] == 10) s += 10;
                    else if (b[0] == 172 && b[1] is >= 16 and <= 31) s += 10;
                    else s -= 20;

                    var label = nic.Name + " · " + ua.Address;
                    found.Add((s, new AddressInfo(ua.Address.ToString(), nic.Name, label)));
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Network enumeration failed", ex);
        }

        return found
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Info.Label, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Info)
            .DistinctBy(x => x.Address)
            .ToList();
    }
}
