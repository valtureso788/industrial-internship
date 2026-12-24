namespace ApiCatalog.Api.Models;

public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public required string IpAddress { get; set; }
    public required string Action { get; set; }
    public required string Result { get; set; }
    public int StatusCode { get; set; }
}
