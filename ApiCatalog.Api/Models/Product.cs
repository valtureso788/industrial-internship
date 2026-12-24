namespace ApiCatalog.Api.Models;

public sealed class Product
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public required string Category { get; set; }
    public required string Brand { get; set; }
    public decimal Price { get; set; }
    public int Stock { get; set; }
    public decimal Rating { get; set; }
    public required string CharacteristicsJson { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
