using ApiCatalog.Api.Services;

namespace ApiCatalog.Tests;

public sealed class ProductCharacteristicsParserTests
{
    [Fact]
    public void Parse_splits_scalar_nested_object_and_array_values_into_rows()
    {
        var productId = Guid.NewGuid();

        var characteristics = ProductCharacteristicsParser.Parse(
            productId,
            """{"color":"black","dimensions":{"width":12},"features":["ANC",true]}""");

        Assert.Equal(3, characteristics.Count);
        Assert.All(characteristics, characteristic => Assert.Equal(productId, characteristic.ProductId));
        Assert.Equal(new[] { "color", "dimensions", "features" }, characteristics.Select(item => item.Key));
        Assert.Equal("\"black\"", characteristics[0].ValueJson);
        Assert.Equal("{\"width\":12}", characteristics[1].ValueJson);
        Assert.Equal("[\"ANC\",true]", characteristics[2].ValueJson);
    }

    [Fact]
    public void Parse_rejects_non_object_roots_and_duplicate_keys()
    {
        Assert.Throws<InvalidDataException>(() => ProductCharacteristicsParser.Parse(Guid.NewGuid(), "[]"));
        Assert.Throws<InvalidDataException>(() =>
            ProductCharacteristicsParser.Parse(Guid.NewGuid(), """{"color":"black","color":"white"}"""));
    }
}
