using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace ApiCatalog.Api.Services;

public static class WorkbookValidationEndpoint
{
    public static RouteHandlerBuilder MapWorkbookValidationEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPost("/api/admin/imports/validate", async (
            HttpRequest request,
            WorkbookImportParser parser,
            CancellationToken cancellationToken) =>
        {
            var form = await request.ReadFormAsync(cancellationToken);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "Прикрепите файл Excel в поле file." });
            }
            if (!string.Equals(Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new { error = "Поддерживаются только файлы .xlsx." });
            }
            if (file.Length > 10 * 1024 * 1024)
            {
                return Results.BadRequest(new { error = "Максимальный размер файла — 10 МБ." });
            }

            await using var stream = file.OpenReadStream();
            var parsed = parser.Parse(stream);
            var errors = parsed.Products.SelectMany(row => row.Issues)
                .Concat(parsed.AccessBindings.SelectMany(row => row.Issues))
                .Concat(parsed.WorkbookIssues)
                .Select(issue => new
                {
                    issue.Sheet,
                    issue.RowNumber,
                    issue.Field,
                    issue.Message
                })
                .ToArray();

            return Results.Ok(new
            {
                totalRows = parsed.Products.Count,
                acceptedRows = parsed.Products.Count(row => row.Product is not null),
                rejectedRows = parsed.Products.Count(row => row.Product is null),
                accessRows = parsed.AccessBindings.Count,
                accessBindingsToImport = parsed.AccessBindings.Count(row => row.Binding is not null),
                errors
            });
        })
        .DisableAntiforgery()
        .WithName("ValidateWorkbook")
        .WithTags("Импорт")
        .WithSummary("Проверить Excel без сохранения данных")
        .Produces(StatusCodes.Status200OK)
        .ProducesValidationProblem();
    }
}
