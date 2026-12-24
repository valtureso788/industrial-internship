using System.Net;

namespace ApiCatalog.Api.Services;

public static class IpAccessPolicy
{
    public static bool IsAdministrator(IPAddress? remoteAddress, string configuredIps)
    {
        if (remoteAddress is null)
        {
            return false;
        }

        var clientIp = IpAddressTools.NormalizeClientIp(remoteAddress);
        if (IPAddress.TryParse(clientIp, out var normalizedAddress) && IPAddress.IsLoopback(normalizedAddress))
        {
            return true;
        }

        return configuredIps
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => IPAddress.TryParse(value, out var address)
                ? IpAddressTools.NormalizeClientIp(address)
                : value)
            .Contains(clientIp, StringComparer.Ordinal);
    }

    public static bool HasActiveClientBinding(
        string clientIp,
        string? bindingIp,
        string? role,
        DateTimeOffset? expiresAt,
        DateTimeOffset now) =>
        string.Equals(clientIp, bindingIp, StringComparison.Ordinal) &&
        string.Equals(role, "Client", StringComparison.Ordinal) &&
        (expiresAt is null || expiresAt > now);
}
