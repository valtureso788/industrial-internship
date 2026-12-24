using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ApiCatalog.Api.Models;
using ClosedXML.Excel;

namespace ApiCatalog.Api.Services;

public sealed record ProductImportRow(int RowNumber, Product? Product, IReadOnlyList<ImportIssue> Issues);
public sealed record AccessImportRow(int RowNumber, AccessBinding? Binding, IReadOnlyList<ImportIssue> Issues);
public sealed record ImportIssue(string Sheet, int RowNumber, string Field, string Message);
public sealed record WorkbookImportResult(
    IReadOnlyList<ProductImportRow> Products,
    IReadOnlyList<AccessImportRow> AccessBindings,
    IReadOnlyList<ImportIssue> WorkbookIssues);

public sealed partial class WorkbookImportParser
{
    private static readonly string[] ProductHeaders =
    [
        "Артикул", "Название", "Категория", "Бренд", "Цена, ₽",
        "Остаток", "Рейтинг (1–5)", "Характеристики (JSON)"
    ];

    public WorkbookImportResult Parse(Stream workbookStream)
    {
        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(workbookStream);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or InvalidDataException)
        {
            throw new InvalidDataException("Файл не является читаемой книгой Excel.", exception);
        }

        using (workbook)
        {
            var productsSheet = workbook.Worksheets.FirstOrDefault(sheet => sheet.Name == "Товары");
            if (productsSheet is null)
            {
                throw new InvalidDataException("В книге отсутствует обязательный лист «Товары».");
            }

            for (var index = 0; index < ProductHeaders.Length; index++)
            {
                var actual = productsSheet.Row(4).Cell(index + 2).GetString().Trim();
                if (!string.Equals(actual, ProductHeaders[index], StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"Лист «Товары», строка 4: в столбце {index + 2} ожидался заголовок «{ProductHeaders[index]}».");
                }
            }

            var productRows = ParseProducts(productsSheet);
            var accessRows = workbook.Worksheets.FirstOrDefault(sheet => sheet.Name == "IP-доступ") is { } accessSheet
                ? ParseAccessBindings(accessSheet)
                : [];

            return new WorkbookImportResult(productRows, accessRows, []);
        }
    }

    private static List<ProductImportRow> ParseProducts(IXLWorksheet sheet)
    {
        var rows = new List<ProductImportRow>();
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 4;
        var seenSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var rowNumber = 5; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            var firstColumnText = row.Cell(2).GetString().Trim();
            if (firstColumnText.StartsWith("В файле есть некорректные строки", StringComparison.OrdinalIgnoreCase) &&
                row.Cells(3, 9).All(cell => cell.IsEmpty()))
            {
                continue;
            }
            if (row.Cells(2, 9).All(cell => cell.IsEmpty()))
            {
                continue;
            }

            var issues = new List<ImportIssue>();
            string Value(int column) => row.Cell(column).GetString().Trim();

            var sku = Value(2);
            var name = Value(3);
            var category = Value(4);
            var brand = Value(5);
            var priceText = Value(6);
            var stockText = Value(7);
            var ratingText = Value(8);
            var characteristics = Value(9);

            if (!SkuPattern().IsMatch(sku))
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Артикул", "Ожидается уникальный артикул формата EL-####."));
            }
            else if (!seenSkus.Add(sku))
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Артикул", $"Артикул «{sku}» повторяется в файле."));
            }

            if (string.IsNullOrWhiteSpace(name))
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Название", "Название обязательно."));
            }
            else if (name.Length > 300)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Название", "Максимальная длина названия — 300 символов."));
            }
            if (string.IsNullOrWhiteSpace(category))
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Категория", "Категория обязательна."));
            }
            else if (category.Length > 120)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Категория", "Максимальная длина категории — 120 символов."));
            }
            if (string.IsNullOrWhiteSpace(brand))
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Бренд", "Бренд обязателен."));
            }
            else if (brand.Length > 120)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Бренд", "Максимальная длина бренда — 120 символов."));
            }

            var hasPrice = decimal.TryParse(priceText, NumberStyles.Number, CultureInfo.InvariantCulture, out var price);
            if (!hasPrice || price <= 0)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Цена", "Цена должна быть числом больше нуля."));
            }

            var hasStock = int.TryParse(stockText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stock);
            if (!hasStock || stock < 0)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Остаток", "Остаток должен быть целым числом не меньше нуля."));
            }

            var hasRating = decimal.TryParse(ratingText, NumberStyles.Number, CultureInfo.InvariantCulture, out var rating);
            if (!hasRating || rating is < 1 or > 5)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Рейтинг", "Рейтинг должен быть числом от 1 до 5."));
            }

            var validCharacteristics = false;
            try
            {
                _ = ProductCharacteristicsParser.Parse(Guid.Empty, characteristics);
                validCharacteristics = true;
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException)
            {
                // The row error below is the import report; other rows continue normally.
            }

            if (!validCharacteristics)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Характеристики",
                    "Ожидается корректный JSON-объект с уникальными ключами длиной не более 255 символов."));
            }

            var product = issues.Count == 0
                ? new Product
                {
                    Sku = sku,
                    Name = name,
                    Category = category,
                    Brand = brand,
                    Price = price,
                    Stock = stock,
                    Rating = rating,
                    CharacteristicsJson = characteristics
                }
                : null;

            rows.Add(new ProductImportRow(rowNumber, product, issues));
        }

        return rows;
    }

    private static List<AccessImportRow> ParseAccessBindings(IXLWorksheet sheet)
    {
        var rows = new List<AccessImportRow>();
        var headers = new[] { "IP-адрес", "Роль", "Устройство", "Комментарий", "TTL (часов)" };
        for (var index = 0; index < headers.Length; index++)
        {
            var actual = sheet.Row(4).Cell(index + 2).GetString().Trim();
            if (!string.Equals(actual, headers[index], StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Лист «IP-доступ», строка 4: в столбце {index + 2} ожидался заголовок «{headers[index]}».");
            }
        }

        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 4;
        var seenIps = new HashSet<string>(StringComparer.Ordinal);

        for (var rowNumber = 5; rowNumber <= lastRow; rowNumber++)
        {
            var row = sheet.Row(rowNumber);
            if (row.Cells(2, 6).All(cell => cell.IsEmpty()))
            {
                continue;
            }

            var ipText = row.Cell(2).GetString().Trim();
            var roleText = row.Cell(3).GetString().Trim();
            var device = row.Cell(4).GetString().Trim();
            var comment = row.Cell(5).GetString().Trim();
            var ttlText = row.Cell(6).GetString().Trim();
            var issues = new List<ImportIssue>();

            if (!IpAddressTools.TryNormalizeIpv4(ipText, out var normalizedIp))
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "IP-адрес", "Ожидается корректный IPv4-адрес."));
            }
            else if (!seenIps.Add(normalizedIp))
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "IP-адрес", $"IP-адрес «{normalizedIp}» повторяется в файле."));
            }

            var role = roleText switch
            {
                "Клиент" => "Client",
                "Запрещён" => "Denied",
                "Администратор" => "Administrator",
                _ => string.Empty
            };
            if (role.Length == 0)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Роль", "Допустимые роли: «Клиент», «Запрещён», «Администратор»."));
            }
            if (device.Length > 200)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Устройство", "Максимальная длина названия устройства — 200 символов."));
            }
            if (comment.Length > 500)
            {
                issues.Add(new ImportIssue(sheet.Name, rowNumber, "Комментарий", "Максимальная длина комментария — 500 символов."));
            }

            int? ttlHours = null;
            if (role == "Client")
            {
                if (!int.TryParse(ttlText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedTtl) || parsedTtl is < 1 or > 720)
                {
                    issues.Add(new ImportIssue(sheet.Name, rowNumber, "TTL", "Для клиента TTL должен быть целым числом от 1 до 720 часов."));
                }
                else
                {
                    ttlHours = parsedTtl;
                }
            }

            AccessBinding? binding = null;
            if (issues.Count == 0 && role != "Administrator")
            {
                binding = new AccessBinding
                {
                    IpAddress = normalizedIp,
                    Role = role,
                    Device = device,
                    Comment = comment,
                    ExpiresAt = ttlHours is null ? null : DateTimeOffset.UtcNow.AddHours(ttlHours.Value)
                };
            }

            rows.Add(new AccessImportRow(rowNumber, binding, issues));
        }

        return rows;
    }

    [GeneratedRegex("^EL-[0-9]{4}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SkuPattern();
}
