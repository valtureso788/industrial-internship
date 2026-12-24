using System.Net;
using ApiCatalog.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ApiCatalog.Api.Services;

public sealed class IpAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, AppDbContext db, IOptions<AccessOptions> options)
    {
        if (context.Request.Path.StartsWithSegments("/health"))
        {
            await next(context);
            return;
        }

        var ip = IpAddressTools.NormalizeClientIp(context.Connection.RemoteIpAddress);
        var isAdmin = IpAccessPolicy.IsAdministrator(context.Connection.RemoteIpAddress, options.Value.AdminIps);
        var binding = isAdmin
            ? null
            : await db.AccessBindings.AsNoTracking().SingleOrDefaultAsync(item => item.IpAddress == ip);
        var isClient = IpAccessPolicy.HasActiveClientBinding(
            ip,
            binding?.IpAddress,
            binding?.Role,
            binding?.ExpiresAt,
            DateTimeOffset.UtcNow);

        var role = isAdmin ? "Administrator" : isClient ? "Client" : "Denied";
        context.Items["AccessRole"] = role;
        context.Items["ClientIp"] = ip;

        try
        {
            if (role == "Denied" || (context.Request.Path.StartsWithSegments("/api/admin") && !isAdmin))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "Доступ запрещён. IP-адрес не зарегистрирован или срок привязки истёк."
                });
                return;
            }

            await next(context);
        }
        finally
        {
            db.ChangeTracker.Clear();
            var action = $"{context.Request.Method} {context.Request.Path}{context.Request.QueryString}";
            db.AuditEntries.Add(new Models.AuditEntry
            {
                IpAddress = ip,
                Action = action.Length <= 500 ? action : action[..500],
                Result = context.Response.StatusCode >= 400 ? "Denied" : "Allowed",
                StatusCode = context.Response.StatusCode,
                OccurredAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }
    }
}
