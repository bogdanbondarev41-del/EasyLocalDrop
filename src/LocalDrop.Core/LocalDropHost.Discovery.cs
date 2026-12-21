using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace LocalDrop.Core;

public sealed partial class LocalDropHost
{
    private CancellationTokenSource? _discoveryCts;
    private Task? _discoveryTask;

    private void StartDiscoveryBroadcast()
    {
        StopDiscoveryBroadcast();
        var cts = new CancellationTokenSource();
        _discoveryCts = cts;
        _discoveryTask = Task.Run(async () =>
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            var firstFailureLogged = false;
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var payload = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        magic = AppName,
                        version = Version,
                        instanceId = InstanceId,
                        pcName = PcName,
                        port = _port,
                        confirmPairing = ConfirmPairing
                    });
                    foreach (var address in GetBroadcastAddresses())
                    {
                        try
                        {
                            udp.Send(payload, payload.Length, new IPEndPoint(address, DiscoveryPort));
                        }
                        catch
                        {
                            // Some adapters refuse limited broadcast; other interface broadcasts may still work.
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!firstFailureLogged)
                    {
                        firstFailureLogged = true;
                        AppLog.Error("LAN discovery broadcast failed", ex);
                    }
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });
    }

    private void StopDiscoveryBroadcast()
    {
        try { _discoveryCts?.Cancel(); } catch { /* ignore */ }
        try { _discoveryCts?.Dispose(); } catch { /* ignore */ }
        _discoveryCts = null;
        _discoveryTask = null;
    }

    private static IEnumerable<IPAddress> GetBroadcastAddresses()
    {
        var result = new List<IPAddress>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(IPAddress address)
        {
            if (seen.Add(address.ToString())) result.Add(address);
        }

        Add(IPAddress.Broadcast);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null) continue;
                    var addressBytes = unicast.Address.GetAddressBytes();
                    var maskBytes = unicast.IPv4Mask.GetAddressBytes();
                    if (addressBytes.Length != 4 || maskBytes.Length != 4) continue;
                    var broadcastBytes = new byte[4];
                    for (var i = 0; i < 4; i++)
                    {
                        broadcastBytes[i] = (byte)((addressBytes[i] & maskBytes[i]) | ~maskBytes[i]);
                    }
                    Add(new IPAddress(broadcastBytes));
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Discover broadcast addresses failed", ex);
        }
        return result;
    }
}
