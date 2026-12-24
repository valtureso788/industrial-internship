using ApiCatalog.Api.Data;
using ApiCatalog.Api.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ApiCatalog.Api.Services;

public sealed class ImportWorker(
    ImportQueue queue,
    IServiceScopeFactory scopeFactory,
    IHubContext<ImportProgressHub> hub,
    ILogger<ImportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessAsync(request, stoppingToken);
            }
            catch (InvalidDataException exception)
            {
                logger.LogWarning(exception, "Import {ImportId} failed because the workbook is invalid.", request.JobId);
                await MarkFailedAsync(request.JobId, exception.Message, stoppingToken);
            }
            catch (DbUpdateException exception)
            {
                logger.LogError(exception, "Import {ImportId} failed while saving data.", request.JobId);
                await MarkFailedAsync(request.JobId, "Не удалось сохранить импорт в базе данных. Проверьте журнал приложения.", stoppingToken);
            }
        }
    }

    private async Task ProcessAsync(ImportRequest request, CancellationToken cancellationToken)
    {
        using var workbookStream = new MemoryStream(request.WorkbookBytes, writable: false);
        using var parserScope = scopeFactory.CreateScope();
        var parsed = parserScope.ServiceProvider
            .GetRequiredService<WorkbookImportParser>()
            .Parse(workbookStream);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = await db.ImportJobs.SingleAsync(item => item.Id == request.JobId, cancellationToken);
        job.Status = "Processing";
        job.TotalRows = parsed.Products.Count;
        await db.SaveChangesAsync(cancellationToken);

        var existingSkus = await db.Products
            .AsNoTracking()
            .Select(product => product.Sku)
            .ToHashSetAsync(StringComparer.OrdinalIgnoreCase, cancellationToken);

        var issues = parsed.WorkbookIssues.ToList();
        var acceptedProducts = new List<Product>();
        var acceptedRows = 0;
        var processedRows = 0;

        foreach (var row in parsed.Products)
        {
            var rowIssues = row.Issues.ToList();
            if (row.Product is not null && existingSkus.Contains(row.Product.Sku))
            {
                rowIssues.Add(new ImportIssue("Товары", row.RowNumber, "Артикул",
                    $"Артикул «{row.Product.Sku}» уже существует в каталоге."));
            }

            issues.AddRange(rowIssues);
            if (row.Product is not null && rowIssues.Count == 0)
            {
                acceptedProducts.Add(row.Product);
                acceptedRows++;
            }

            processedRows++;
            job.ProcessedRows = processedRows;
            job.AcceptedRows = acceptedRows;
            job.RejectedRows = processedRows - acceptedRows;
            await db.SaveChangesAsync(cancellationToken);
            await BroadcastAsync(job, cancellationToken);
        }

        foreach (var row in parsed.AccessBindings)
        {
            issues.AddRange(row.Issues);
        }

        var validBindings = parsed.AccessBindings
            .Where(row => row.Binding is not null && row.Issues.Count == 0)
            .Select(row => row.Binding!)
            .ToList();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Products.AddRange(acceptedProducts);
        db.ProductCharacteristics.AddRange(acceptedProducts.SelectMany(product =>
            ProductCharacteristicsParser.Parse(product.Id, product.CharacteristicsJson)));

        var bindingIps = validBindings.Select(binding => binding.IpAddress).ToHashSet(StringComparer.Ordinal);
        var existingBindings = await db.AccessBindings
            .Where(binding => bindingIps.Contains(binding.IpAddress))
            .ToDictionaryAsync(binding => binding.IpAddress, StringComparer.Ordinal, cancellationToken);

        foreach (var binding in validBindings)
        {
            if (existingBindings.TryGetValue(binding.IpAddress, out var existing))
            {
                existing.Role = binding.Role;
                existing.Device = binding.Device;
                existing.Comment = binding.Comment;
                existing.ExpiresAt = binding.ExpiresAt;
                existing.CreatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                db.AccessBindings.Add(binding);
            }
        }

        db.ImportRowErrors.AddRange(issues.Select(issue => new ImportRowError
        {
            ImportJobId = job.Id,
            Sheet = issue.Sheet,
            RowNumber = issue.RowNumber,
            Field = issue.Field,
            Message = issue.Message
        }));

        job.AccessBindingsUpdated = validBindings.Count;
        job.Status = "Completed";
        job.CompletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await BroadcastAsync(job, cancellationToken);
    }

    private async Task MarkFailedAsync(Guid jobId, string message, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = await db.ImportJobs.SingleOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        if (job is null)
        {
            return;
        }

        job.Status = "Failed";
        job.FailureMessage = message;
        job.CompletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        await BroadcastAsync(job, cancellationToken);
    }

    private Task BroadcastAsync(ImportJob job, CancellationToken cancellationToken) =>
        hub.Clients.Group(job.Id.ToString("N")).SendAsync("ImportProgress", new ImportProgress(
            job.Id,
            job.Status,
            job.TotalRows,
            job.ProcessedRows,
            job.AcceptedRows,
            job.RejectedRows,
            job.AccessBindingsUpdated,
            job.FailureMessage), cancellationToken);
}
