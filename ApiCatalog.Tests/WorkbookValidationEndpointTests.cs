using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ApiCatalog.Api.Services;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace ApiCatalog.Tests;

public sealed class WorkbookValidationEndpointTests
{
    [Fact]
    public async Task Validate_endpoint_accepts_excel_upload_and_returns_row_errors()
    {
        using var workbook = CreateWorkbook();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<WorkbookImportParser>();
        await using var app = builder.Build();
        app.MapWorkbookValidationEndpoint();
        await app.StartAsync();

        using var client = app.GetTestClient();
        using var form = new MultipartFormDataContent();
        using var content = new ByteArrayContent(workbook.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        form.Add(content, "file", "products.xlsx");

        var response = await client.PostAsync("/api/admin/imports/validate", form);
        var responseText = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(responseText);
        Assert.Equal(2, json.RootElement.GetProperty("totalRows").GetInt32());
        Assert.Equal(1, json.RootElement.GetProperty("acceptedRows").GetInt32());
        Assert.Equal(1, json.RootElement.GetProperty("rejectedRows").GetInt32());
        Assert.Contains(json.RootElement.GetProperty("errors").EnumerateArray(),
            error => error.GetProperty("field").GetString() == "Характеристики");
    }

    private static MemoryStream CreateWorkbook()
    {
        var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Товары");
        var headers = new[] { "Артикул", "Название", "Категория", "Бренд", "Цена, ₽", "Остаток", "Рейтинг (1–5)", "Характеристики (JSON)" };
        for (var index = 0; index < headers.Length; index++)
        {
            sheet.Cell(4, index + 2).Value = headers[index];
        }

        WriteRow(sheet, 5, "EL-1001", "{\"цвет\":\"чёрный\"}");
        WriteRow(sheet, 6, "EL-1002", "{\"цвет\":}");
        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        workbook.Dispose();
        stream.Position = 0;
        return stream;
    }

    private static void WriteRow(IXLWorksheet sheet, int row, string sku, string json)
    {
        sheet.Cell(row, 2).Value = sku;
        sheet.Cell(row, 3).Value = "Товар " + sku;
        sheet.Cell(row, 4).Value = "Аудио";
        sheet.Cell(row, 5).Value = "SoundMax";
        sheet.Cell(row, 6).Value = 1200;
        sheet.Cell(row, 7).Value = 5;
        sheet.Cell(row, 8).Value = 4.5;
        sheet.Cell(row, 9).Value = json;
    }
}
