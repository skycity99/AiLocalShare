using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AiLocalShare.Core.Network;

public sealed record LocalNetworkEndpoint(
    string InterfaceName,
    string InterfaceType,
    IPAddress Address,
    IPAddress SubnetMask,
    IPAddress BroadcastAddress);

public static class NetworkInterfacesHelper
{
    public static List<LocalNetworkEndpoint> GetActiveIPv4Endpoints()
    {
        var result = new List<LocalNetworkEndpoint>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                continue;

            IPInterfaceProperties props;
            try
            {
                props = nic.GetIPProperties();
            }
            catch
            {
                continue;
            }

            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (IPAddress.IsLoopback(ua.Address))
                    continue;

                var mask = ua.IPv4Mask ?? IPAddress.Parse("255.255.255.0");
                var broadcast = ComputeBroadcast(ua.Address, mask);
                result.Add(new LocalNetworkEndpoint(
                    nic.Name,
                    nic.NetworkInterfaceType.ToString(),
                    ua.Address,
                    mask,
                    broadcast));
            }
        }

        return result;
    }

    public static HashSet<IPAddress> GetLocalIPv4Addresses()
    {
        var set = new HashSet<IPAddress> { IPAddress.Loopback };
        foreach (var ep in GetActiveIPv4Endpoints())
            set.Add(ep.Address);
        return set;
    }

    private static IPAddress ComputeBroadcast(IPAddress address, IPAddress mask)
    {
        byte[] ipBytes = address.GetAddressBytes();
        byte[] maskBytes = mask.GetAddressBytes();
        byte[] bcastBytes = new byte[4];
        for (int i = 0; i < 4; i++)
            bcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
        return new IPAddress(bcastBytes);
    }
}
