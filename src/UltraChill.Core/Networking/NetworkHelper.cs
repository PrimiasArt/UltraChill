using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace UltraChill.Core.Networking;

public sealed record NetworkAddressInfo(string InterfaceName, string IpAddress, bool IsVpn);

public static class NetworkHelper
{
    public static List<NetworkAddressInfo> GetLocalAddresses()
    {
        var results = new List<NetworkAddressInfo>();

        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
                continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            bool isVpn = ni.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                || ni.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                || ni.Name.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)
                || ni.Description.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)
                || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel;

            foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
            {
                if (ip.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (IPAddress.IsLoopback(ip.Address))
                    continue;

                // Tailscale CGNAT range 100.64.0.0/10
                byte[] bytes = ip.Address.GetAddressBytes();
                if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
                    isVpn = true;

                results.Add(new NetworkAddressInfo(ni.Name, ip.Address.ToString(), isVpn));
            }
        }

        // Put VPN (Tailscale/ZeroTier) addresses first
        return results
            .OrderByDescending(r => r.IsVpn)
            .ThenBy(r => r.InterfaceName)
            .ToList();
    }
}
