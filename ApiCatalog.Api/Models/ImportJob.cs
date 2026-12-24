namespace ApiCatalog.Api.Models;

public sealed class ImportJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string FileName { get; set; }
    public required string Status { get; set; } = "Queued";
    public int TotalRows { get; set; }
    public int ProcessedRows { get; set; }
    public int AcceptedRows { get; set; }
    public int RejectedRows { get; set; }
    public int AccessBindingsUpdated { get; set; }
    public string? FailureMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public List<ImportRowError> Errors { get; set; } = [];
}
