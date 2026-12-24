namespace ApiCatalog.Api.Services;

public sealed class AccessOptions
{
    public string AdminIps { get; set; } = "127.0.0.1,::1";
    public string TrustedProxyIps { get; set; } = "172.30.0.2";
}
