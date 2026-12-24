namespace ApiCatalog.Api.Models;

public sealed class ProductCharacteristic
{
    public Guid ProductId { get; set; }
    public required string Key { get; set; }
    public required string ValueJson { get; set; }
}
