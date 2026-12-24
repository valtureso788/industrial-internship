using System.Text.Json;
using ApiCatalog.Api.Models;

namespace ApiCatalog.Api.Services;

public static class ProductCharacteristicsParser
{
    public static IReadOnlyList<ProductCharacteristic> Parse(Guid productId, string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Характеристики должны быть JSON-объектом.");
        }

        var rows = new List<ProductCharacteristic>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Name.Length > 255)
            {
                throw new InvalidDataException("Ключ характеристики не может быть длиннее 255 символов.");
            }
            if (!keys.Add(property.Name))
            {
                throw new InvalidDataException($"Ключ характеристики «{property.Name}» повторяется.");
            }

            rows.Add(new ProductCharacteristic
            {
                ProductId = productId,
                Key = property.Name,
                ValueJson = property.Value.GetRawText()
            });
        }

        return rows;
    }

    public static ProductCharacteristicResponse ToResponse(ProductCharacteristic characteristic)
    {
        using var document = JsonDocument.Parse(characteristic.ValueJson);
        return new ProductCharacteristicResponse(characteristic.Key, document.RootElement.Clone());
    }

    public static ProductResponse ToResponse(Product product, IEnumerable<ProductCharacteristic> characteristics) =>
        new(
            product.Id,
            product.Sku,
            product.Name,
            product.Category,
            product.Brand,
            product.Price,
            product.Stock,
            product.Rating,
            product.CharacteristicsJson,
            product.UpdatedAt,
            characteristics.Select(ToResponse).ToArray());
}
