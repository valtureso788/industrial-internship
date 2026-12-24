using System.Text.Json;

namespace ApiCatalog.Api.Models;

public sealed record ProductResponse(
    Guid Id,
    string Sku,
    string Name,
    string Category,
    string Brand,
    decimal Price,
    int Stock,
    decimal Rating,
    string CharacteristicsJson,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ProductCharacteristicResponse> Characteristics);

public sealed record ProductCharacteristicResponse(string Key, JsonElement Value);
