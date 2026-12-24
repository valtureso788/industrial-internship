namespace ApiCatalog.Api.Models;

public sealed class ImportRowError
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ImportJobId { get; set; }
    public required string Sheet { get; set; }
    public int RowNumber { get; set; }
    public required string Field { get; set; }
    public required string Message { get; set; }
}
