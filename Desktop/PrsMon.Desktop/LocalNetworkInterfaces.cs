using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace PrsMon.Desktop;

public static class LocalNetworkInterfaces
{
    public static IReadOnlyList<IPAddress> GetUsableIPv4Addresses()
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .Where(adapter => adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Select(address => address.Address)
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork)
            .Where(address => !IPAddress.IsLoopback(address))
            .Distinct()
            .ToArray();

        return addresses.Length > 0 ? addresses : [IPAddress.Loopback];
    }

    public static string FormatEndpoints(IEnumerable<IPAddress> addresses, int port)
    {
        return string.Join(Environment.NewLine, addresses.Select(address => $"http://{address}:{port}/sync"));
    }
}
