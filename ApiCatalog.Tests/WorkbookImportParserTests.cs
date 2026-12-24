using System.Net;
using ApiCatalog.Api.Services;
using ClosedXML.Excel;

namespace ApiCatalog.Tests;

public sealed class WorkbookImportParserTests
{
    private readonly WorkbookImportParser _parser = new();

    [Fact]
    public void Parse_accepts_a_valid_product_row()
    {
        using var stream = CreateWorkbook(("EL-1001", "Наушники", "Аудио", "SoundMax", 1200, 4, 4.5m, "{\"ANC\":true}"));

        var result = _parser.Parse(stream);

        var product = Assert.Single(result.Products).Product;
        Assert.NotNull(product);
        Assert.Equal("EL-1001", product.Sku);
        Assert.Equal(4, product.Stock);
        Assert.Equal("{\"ANC\":true}", product.CharacteristicsJson);
    }

    [Fact]
    public void Parse_rejects_malformed_characteristics_json()
    {
        using var stream = CreateWorkbook(("EL-1001", "Наушники", "Аудио", "SoundMax", 1200, 4, 4.5m, "{\"цвет\":}"));

        var row = Assert.Single(_parser.Parse(stream).Products);

        Assert.Null(row.Product);
        Assert.Contains(row.Issues, issue => issue.Field == "Характеристики");
    }

    [Fact]
    public void Parse_rejects_duplicate_characteristic_keys()
    {
        using var stream = CreateWorkbook(("EL-1001", "Наушники", "Аудио", "SoundMax", 1200, 4, 4.5m, "{\"color\":\"black\",\"color\":\"white\"}"));

        var row = Assert.Single(_parser.Parse(stream).Products);

        Assert.Null(row.Product);
        Assert.Contains(row.Issues, issue => issue.Field == "Характеристики");
    }

    [Fact]
    public void Parse_rejects_rating_outside_one_to_five()
    {
        using var stream = CreateWorkbook(("EL-1001", "Наушники", "Аудио", "SoundMax", 1200, 4, 7.8m, "{}"));

        var row = Assert.Single(_parser.Parse(stream).Products);

        Assert.Null(row.Product);
        Assert.Contains(row.Issues, issue => issue.Field == "Рейтинг");
    }

    [Fact]
    public void Parse_rejects_negative_stock()
    {
        using var stream = CreateWorkbook(("EL-1001", "Наушники", "Аудио", "SoundMax", 1200, -3, 4.5m, "{}"));

        var row = Assert.Single(_parser.Parse(stream).Products);

        Assert.Null(row.Product);
        Assert.Contains(row.Issues, issue => issue.Field == "Остаток");
    }

    [Fact]
    public void Parse_rejects_nonpositive_price()
    {
        using var stream = CreateWorkbook(("EL-1001", "Наушники", "Аудио", "SoundMax", 0, 3, 4.5m, "{}"));

        var row = Assert.Single(_parser.Parse(stream).Products);

        Assert.Null(row.Product);
        Assert.Contains(row.Issues, issue => issue.Field == "Цена");
    }

    [Fact]
    public void Parse_rejects_duplicate_skus_in_the_same_workbook()
    {
        using var stream = CreateWorkbook(
            ("EL-1001", "Наушники", "Аудио", "SoundMax", 1200, 4, 4.5m, "{}"),
            ("EL-1001", "Колонка", "Аудио", "BeatBox", 900, 2, 4.2m, "{}"));

        var rows = _parser.Parse(stream).Products;

        Assert.NotNull(rows[0].Product);
        Assert.Null(rows[1].Product);
        Assert.Contains(rows[1].Issues, issue => issue.Field == "Артикул");
    }

    [Fact]
    public void Parse_reports_the_invalid_rows_in_the_selected_variant_workbook()
    {
        var workbookPath = Path.Combine(AppContext.BaseDirectory, "data", "Вариант-11-API-каталог.xlsx");
        using var stream = File.OpenRead(workbookPath);

        var result = _parser.Parse(stream);

        Assert.Equal(29, result.Products.Count);
        Assert.Equal(26, result.Products.Count(row => row.Product is not null));
        Assert.Equal(new[] { 31, 32, 33 }, result.Products.Where(row => row.Product is null).Select(row => row.RowNumber));
        Assert.Equal(4, result.AccessBindings.Count);
        Assert.Equal(3, result.AccessBindings.Count(row => row.Binding is not null));
        Assert.DoesNotContain(result.Products.SelectMany(row => row.Issues), issue => issue.Field == "Артикул");
    }

    [Fact]
    public void Ip_tools_normalize_ipv4_mapped_addresses_and_match_cidrs()
    {
        Assert.Equal("192.168.4.25", IpAddressTools.NormalizeClientIp(IPAddress.Parse("::ffff:192.168.4.25")));
        Assert.True(IpAddressTools.TryNormalizeIpv4("192.168.4.25", out var normalized));
        Assert.Equal("192.168.4.25", normalized);
        Assert.False(IpAddressTools.TryNormalizeIpv4("192.168.4", out _));
        Assert.True(IpAddressTools.IsInCidr(IPAddress.Parse("192.168.4.25"), "192.168.4.0/24"));
        Assert.False(IpAddressTools.IsInCidr(IPAddress.Parse("192.168.5.25"), "192.168.4.0/24"));
        Assert.False(IpAddressTools.TryNormalizeIpv4("2001:db8::1", out _));
    }

    [Fact]
    public void Ip_policy_grants_loopback_and_configured_admin_addresses()
    {
        Assert.True(IpAccessPolicy.IsAdministrator(IPAddress.Parse("127.0.0.1"), "192.168.4.10"));
        Assert.True(IpAccessPolicy.IsAdministrator(IPAddress.Parse("192.168.4.10"), "192.168.4.10"));
        Assert.False(IpAccessPolicy.IsAdministrator(IPAddress.Parse("192.168.4.25"), "192.168.4.10"));
    }

    [Fact]
    public void Ip_policy_requires_a_matching_active_client_binding()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.True(IpAccessPolicy.HasActiveClientBinding("192.168.4.25", "192.168.4.25", "Client", now.AddHours(1), now));
        Assert.False(IpAccessPolicy.HasActiveClientBinding("192.168.4.25", "192.168.4.25", "Client", now.AddSeconds(-1), now));
        Assert.False(IpAccessPolicy.HasActiveClientBinding("192.168.4.25", "192.168.4.25", "Denied", null, now));
        Assert.False(IpAccessPolicy.HasActiveClientBinding("192.168.4.25", "192.168.4.26", "Client", null, now));
    }

    private static MemoryStream CreateWorkbook(params (string Sku, string Name, string Category, string Brand, decimal Price, int Stock, decimal Rating, string Json)[] products)
    {
        var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Товары");
        var headers = new[] { "Артикул", "Название", "Категория", "Бренд", "Цена, ₽", "Остаток", "Рейтинг (1–5)", "Характеристики (JSON)" };
        for (var index = 0; index < headers.Length; index++)
        {
            sheet.Cell(4, index + 2).Value = headers[index];
        }

        for (var index = 0; index < products.Length; index++)
        {
            var row = index + 5;
            var product = products[index];
            sheet.Cell(row, 2).Value = product.Sku;
            sheet.Cell(row, 3).Value = product.Name;
            sheet.Cell(row, 4).Value = product.Category;
            sheet.Cell(row, 5).Value = product.Brand;
            sheet.Cell(row, 6).Value = product.Price;
            sheet.Cell(row, 7).Value = product.Stock;
            sheet.Cell(row, 8).Value = product.Rating;
            sheet.Cell(row, 9).Value = product.Json;
        }

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        workbook.Dispose();
        stream.Position = 0;
        return stream;
    }
}
