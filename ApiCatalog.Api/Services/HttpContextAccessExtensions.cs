namespace ApiCatalog.Api.Services;

public static class HttpContextAccessExtensions
{
    public static bool IsAdministrator(this HttpContext context) =>
        context.Items.TryGetValue("AccessRole", out var role) && role is "Administrator";
}
