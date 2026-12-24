namespace ApiCatalog.Api.Models;

public sealed class AccessBinding
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string IpAddress { get; set; }
    public required string Role { get; set; }
    public string? Device { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
