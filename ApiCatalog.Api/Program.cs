using System.Net;
using System.Threading.RateLimiting;
using ApiCatalog.Api.Data;
using ApiCatalog.Api.Models;
using ApiCatalog.Api.Services;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Не настроена строка подключения ConnectionStrings:DefaultConnection.");

builder.Services.Configure<AccessOptions>(builder.Configuration.GetSection("Access"));
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton<WorkbookImportParser>();
builder.Services.AddSingleton<ImportQueue>();
builder.Services.AddHostedService<ImportWorker>();
builder.Services.AddSignalR();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "API-каталог",
        Version = "v1",
        Description = "Каталог товаров с фоновым Excel-импортом, доступом по IP и аудитом."
    });
});
builder.Services.AddRateLimiter(options =>
{
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        if (context.Items.TryGetValue("AccessRole", out var role) && role is "Administrator")
        {
            return RateLimitPartition.GetNoLimiter("administrator");
        }

        var clientIp = context.Items.TryGetValue("ClientIp", out var value) && value is string knownIp
            ? knownIp
            : IpAddressTools.NormalizeClientIp(context.Connection.RemoteIpAddress);
        return RateLimitPartition.GetFixedWindowLimiter(clientIp, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 60,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
    options.OnRejected = async (rejection, cancellationToken) =>
    {
        rejection.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        rejection.HttpContext.Response.Headers.RetryAfter = "60";
        await rejection.HttpContext.Response.WriteAsJsonAsync(new
        {
            error = "Превышен лимит: не более 60 запросов в минуту для одного IP-адреса."
        }, cancellationToken);
    };
});

var app = builder.Build();

var trustedProxyIps = builder.Configuration.GetSection("Access").Get<AccessOptions>()?.TrustedProxyIps ?? "172.30.0.2";
var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    ForwardLimit = 1,
    RequireHeaderSymmetry = false
};
forwardedHeaders.KnownIPNetworks.Clear();
forwardedHeaders.KnownProxies.Clear();
foreach (var value in trustedProxyIps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
{
    if (!IPAddress.TryParse(value, out var trustedProxy))
    {
        throw new InvalidOperationException($"Некорректный адрес доверенного прокси: {value}");
    }
    forwardedHeaders.KnownProxies.Add(trustedProxy);
}

app.UseForwardedHeaders(forwardedHeaders);
app.UseMiddleware<IpAccessMiddleware>();
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ApiCatalog.Errors");
    logger.LogError(exception, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new { error = "Внутренняя ошибка сервера." });
}));
app.UseRateLimiter();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/health/live", () => Results.Ok(new { status = "live" }))
    .AllowAnonymous()
    .WithTags("Сервис")
    .WithSummary("Проверка работоспособности процесса");
app.MapGet("/health/ready", async (AppDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "ready" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable))
    .AllowAnonymous()
    .WithTags("Сервис")
    .WithSummary("Проверка доступности PostgreSQL");

app.MapGet("/api/products", async (
    AppDbContext db,
    string? category,
    string? brand,
    string? search,
    int? page,
    int? pageSize,
    CancellationToken cancellationToken) =>
{
    var query = db.Products.AsNoTracking();
    if (!string.IsNullOrWhiteSpace(category))
    {
        query = query.Where(product => product.Category == category);
    }
    if (!string.IsNullOrWhiteSpace(brand))
    {
        query = query.Where(product => product.Brand == brand);
    }
    if (!string.IsNullOrWhiteSpace(search))
    {
        query = query.Where(product => product.Name.Contains(search) || product.Sku.Contains(search));
    }

    var total = await query.CountAsync(cancellationToken);
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 50, 1, 100);
    var products = await query
        .OrderBy(product => product.Sku)
        .Skip((safePage - 1) * safePageSize)
        .Take(safePageSize)
        .ToListAsync(cancellationToken);
    var productIds = products.Select(product => product.Id).ToArray();
    var characteristics = await db.ProductCharacteristics.AsNoTracking()
        .Where(characteristic => productIds.Contains(characteristic.ProductId))
        .OrderBy(characteristic => characteristic.Key)
        .ToListAsync(cancellationToken);
    var characteristicsByProduct = characteristics
        .GroupBy(characteristic => characteristic.ProductId)
        .ToDictionary(group => group.Key, group => group.AsEnumerable());
    var items = products.Select(product => ProductCharacteristicsParser.ToResponse(
        product,
        characteristicsByProduct.GetValueOrDefault(product.Id, [])));
    return Results.Ok(new { total, page = safePage, pageSize = safePageSize, items });
})
    .WithTags("Каталог")
    .WithSummary("Каталог с фильтрами по категории, бренду и поисковой строке");

app.MapGet("/api/products/{id:guid}", async (Guid id, AppDbContext db, CancellationToken cancellationToken) =>
{
    var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
    if (product is null)
    {
        return Results.NotFound();
    }

    var characteristics = await db.ProductCharacteristics.AsNoTracking()
        .Where(characteristic => characteristic.ProductId == id)
        .OrderBy(characteristic => characteristic.Key)
        .ToListAsync(cancellationToken);
    return Results.Ok(ProductCharacteristicsParser.ToResponse(product, characteristics));
})
    .WithTags("Каталог")
    .WithSummary("Карточка товара");

app.MapGet("/api/catalog/options", async (AppDbContext db, CancellationToken cancellationToken) =>
{
    var categories = await db.Products.AsNoTracking().Select(product => product.Category).Distinct().Order().ToListAsync(cancellationToken);
    var brands = await db.Products.AsNoTracking().Select(product => product.Brand).Distinct().Order().ToListAsync(cancellationToken);
    return Results.Ok(new { categories, brands });
})
    .WithTags("Каталог")
    .WithSummary("Списки категорий и брендов для фильтров");

app.MapGet("/api/admin/imports", async (HttpContext context, AppDbContext db, CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var jobs = await db.ImportJobs.AsNoTracking()
        .OrderByDescending(job => job.CreatedAt)
        .Take(50)
        .ToListAsync(cancellationToken);
    return Results.Ok(jobs);
})
    .WithTags("Импорт")
    .WithSummary("Последние задания импорта");

app.MapGet("/api/admin/imports/{id:guid}", async (Guid id, HttpContext context, AppDbContext db, CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var job = await db.ImportJobs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
    return job is null ? Results.NotFound() : Results.Ok(job);
})
    .WithTags("Импорт")
    .WithSummary("Статистика и состояние импорта");

app.MapGet("/api/admin/imports/{id:guid}/errors", async (Guid id, HttpContext context, AppDbContext db, CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var errors = await db.ImportRowErrors.AsNoTracking()
        .Where(error => error.ImportJobId == id)
        .OrderBy(error => error.Sheet)
        .ThenBy(error => error.RowNumber)
        .ToListAsync(cancellationToken);
    return Results.Ok(errors);
})
    .WithTags("Импорт")
    .WithSummary("Построчный отчёт ошибок");

app.MapPost("/api/admin/imports", async (
    HttpRequest request,
    HttpContext context,
    AppDbContext db,
    ImportQueue queue,
    CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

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
    if (Path.GetFileName(file.FileName).Length > 255)
    {
        return Results.BadRequest(new { error = "Имя файла не должно превышать 255 символов." });
    }

    await using var memory = new MemoryStream();
    await file.CopyToAsync(memory, cancellationToken);
    var job = new ImportJob { FileName = Path.GetFileName(file.FileName), Status = "Queued" };
    db.ImportJobs.Add(job);
    await db.SaveChangesAsync(cancellationToken);

    if (!queue.TryQueue(new ImportRequest(job.Id, memory.ToArray())))
    {
        job.Status = "Failed";
        job.FailureMessage = "Очередь импорта заполнена. Повторите попытку позже.";
        job.CompletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Problem(job.FailureMessage, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Accepted($"/api/admin/imports/{job.Id}", new { job.Id, job.Status });
})
    .DisableAntiforgery()
    .WithTags("Импорт")
    .WithSummary("Поставить файл Excel в очередь фонового импорта")
    .Produces(StatusCodes.Status202Accepted)
    .Produces(StatusCodes.Status400BadRequest);

app.MapWorkbookValidationEndpoint();

app.MapGet("/api/admin/access/me", (HttpContext context) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }
    return Results.Ok(new
    {
        ipAddress = context.Items["ClientIp"],
        role = context.Items["AccessRole"],
        note = "Для запроса используется IP, полученный после проверки доверенного nginx."
    });
})
    .WithTags("Управление доступом")
    .WithSummary("IP-адрес, который видит приложение");

app.MapGet("/api/admin/access", async (HttpContext context, AppDbContext db, CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var bindings = await db.AccessBindings.AsNoTracking()
        .OrderBy(binding => binding.IpAddress)
        .Select(binding => new
        {
            binding.Id,
            binding.IpAddress,
            binding.Role,
            binding.Device,
            binding.Comment,
            binding.ExpiresAt,
            binding.CreatedAt,
            active = binding.Role == "Client" && (binding.ExpiresAt == null || binding.ExpiresAt > DateTimeOffset.UtcNow)
        })
        .ToListAsync(cancellationToken);
    return Results.Ok(bindings);
})
    .WithTags("Управление доступом")
    .WithSummary("Список IP-привязок и их TTL");

app.MapPost("/api/admin/access", async (
    AccessRequest input,
    HttpContext context,
    AppDbContext db,
    CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }
    if (!IpAddressTools.TryNormalizeIpv4(input.IpAddress, out var normalizedIp))
    {
        return Results.BadRequest(new { error = "Введите корректный IPv4-адрес." });
    }
    if (input.TtlHours is < 1 or > 720)
    {
        return Results.BadRequest(new { error = "TTL должен быть от 1 до 720 часов." });
    }
    if (input.Device?.Length > 200 || input.Comment?.Length > 500)
    {
        return Results.BadRequest(new { error = "Название устройства ограничено 200, комментарий — 500 символами." });
    }

    var binding = await db.AccessBindings.SingleOrDefaultAsync(item => item.IpAddress == normalizedIp, cancellationToken);
    if (binding is null)
    {
        binding = new AccessBinding { IpAddress = normalizedIp, Role = "Client" };
        db.AccessBindings.Add(binding);
    }
    binding.Role = "Client";
    binding.Device = input.Device?.Trim();
    binding.Comment = input.Comment?.Trim();
    binding.ExpiresAt = DateTimeOffset.UtcNow.AddHours(input.TtlHours);
    binding.CreatedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(cancellationToken);
    return Results.Ok(binding);
})
    .WithTags("Управление доступом")
    .WithSummary("Добавить или продлить клиентскую IP-привязку");

app.MapDelete("/api/admin/access/{id:guid}", async (Guid id, HttpContext context, AppDbContext db, CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var binding = await db.AccessBindings.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
    if (binding is null)
    {
        return Results.NotFound();
    }

    db.AccessBindings.Remove(binding);
    await db.SaveChangesAsync(cancellationToken);
    return Results.NoContent();
})
    .WithTags("Управление доступом")
    .WithSummary("Удалить IP-привязку");

app.MapGet("/api/admin/audit", async (
    HttpContext context,
    AppDbContext db,
    string? ip,
    string? result,
    DateTimeOffset? from,
    DateTimeOffset? to,
    int? take,
    CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var query = db.AuditEntries.AsNoTracking();
    if (!string.IsNullOrWhiteSpace(ip))
    {
        query = query.Where(entry => entry.IpAddress == ip);
    }
    if (!string.IsNullOrWhiteSpace(result))
    {
        query = query.Where(entry => entry.Result == result);
    }
    if (from is not null)
    {
        query = query.Where(entry => entry.OccurredAt >= from);
    }
    if (to is not null)
    {
        query = query.Where(entry => entry.OccurredAt <= to);
    }

    var entries = await query.OrderByDescending(entry => entry.OccurredAt)
        .Take(Math.Clamp(take ?? 100, 1, 500))
        .ToListAsync(cancellationToken);
    return Results.Ok(entries);
})
    .WithTags("Аудит")
    .WithSummary("Журнал запросов с фильтрами по IP, результату и времени");

app.MapPut("/api/admin/products/{id:guid}", async (
    Guid id,
    ProductUpdateRequest input,
    HttpContext context,
    AppDbContext db,
    CancellationToken cancellationToken) =>
{
    if (!context.IsAdministrator())
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }
    if (input.Price <= 0 || input.Stock < 0 || input.Rating is < 1 or > 5 ||
        string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 300 ||
        string.IsNullOrWhiteSpace(input.Category) || input.Category.Length > 120 ||
        string.IsNullOrWhiteSpace(input.Brand) || input.Brand.Length > 120 ||
        input.Characteristics.ValueKind != System.Text.Json.JsonValueKind.Object)
    {
        return Results.BadRequest(new { error = "Проверьте цену, остаток, рейтинг, название и JSON-характеристики." });
    }

    var product = await db.Products.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
    if (product is null)
    {
        return Results.NotFound();
    }

    product.Name = input.Name.Trim();
    product.Category = input.Category.Trim();
    product.Brand = input.Brand.Trim();
    product.Price = input.Price;
    product.Stock = input.Stock;
    product.Rating = input.Rating;
    product.CharacteristicsJson = input.Characteristics.GetRawText();
    product.UpdatedAt = DateTimeOffset.UtcNow;

    IReadOnlyList<ProductCharacteristic> characteristics;
    try
    {
        characteristics = ProductCharacteristicsParser.Parse(product.Id, product.CharacteristicsJson);
    }
    catch (InvalidDataException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }

    await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
    await db.ProductCharacteristics
        .Where(characteristic => characteristic.ProductId == product.Id)
        .ExecuteDeleteAsync(cancellationToken);
    db.ProductCharacteristics.AddRange(characteristics);
    await db.SaveChangesAsync(cancellationToken);
    await transaction.CommitAsync(cancellationToken);
    return Results.Ok(ProductCharacteristicsParser.ToResponse(product, characteristics));
})
    .WithTags("Каталог")
    .WithSummary("Изменить карточку товара (только администратор)");

app.MapHub<ImportProgressHub>("/hubs/imports");

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await AppDbInitializer.InitializeAsync(db);
    var interruptedJobs = await db.ImportJobs
        .Where(job => job.Status == "Queued" || job.Status == "Processing")
        .ToListAsync();
    foreach (var job in interruptedJobs)
    {
        job.Status = "Failed";
        job.FailureMessage = "Импорт прерван перезапуском приложения. Загрузите файл повторно.";
        job.CompletedAt = DateTimeOffset.UtcNow;
    }
    if (interruptedJobs.Count > 0)
    {
        await db.SaveChangesAsync();
    }
}

app.Run();

public sealed record AccessRequest(string IpAddress, string? Device, string? Comment, int TtlHours = 24);
public sealed record ProductUpdateRequest(
    string Name,
    string Category,
    string Brand,
    decimal Price,
    int Stock,
    decimal Rating,
    System.Text.Json.JsonElement Characteristics);

public partial class Program
{
}
