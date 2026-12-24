using System.Net;
using System.Net.Sockets;
using System.Globalization;

namespace ApiCatalog.Api.Services;

public static class IpAddressTools
{
    public static bool TryNormalizeIpv4(string? value, out string normalized)
    {
        normalized = string.Empty;
        var octets = value?.Trim().Split('.');
        if (octets is null || octets.Length != 4)
        {
            return false;
        }

        var parsedOctets = new byte[4];
        for (var index = 0; index < octets.Length; index++)
        {
            if (!byte.TryParse(octets[index], NumberStyles.None, CultureInfo.InvariantCulture, out parsedOctets[index]))
            {
                return false;
            }
        }

        normalized = string.Join(".", parsedOctets);
        return true;
    }

    public static string NormalizeClientIp(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();
    }

    public static bool IsInCidr(IPAddress address, string cidr)
    {
        var parts = cidr.Split('/', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var network) ||
            !int.TryParse(parts[1], out var prefixLength))
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (network.IsIPv4MappedToIPv6)
        {
            network = network.MapToIPv4();
        }
        if (address.AddressFamily != network.AddressFamily)
        {
            return false;
        }

        var addressBytes = address.GetAddressBytes();
        var networkBytes = network.GetAddressBytes();
        var maximumPrefix = addressBytes.Length * 8;
        if (prefixLength < 0 || prefixLength > maximumPrefix)
        {
            return false;
        }

        var fullBytes = prefixLength / 8;
        var remainingBits = prefixLength % 8;
        for (var index = 0; index < fullBytes; index++)
        {
            if (addressBytes[index] != networkBytes[index])
            {
                return false;
            }
        }

        if (remainingBits == 0)
        {
            return true;
        }

        var mask = (byte)(0xff << (8 - remainingBits));
        return (addressBytes[fullBytes] & mask) == (networkBytes[fullBytes] & mask);
    }
}
