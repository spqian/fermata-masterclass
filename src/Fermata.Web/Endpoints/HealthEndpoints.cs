namespace Fermata.Web.Endpoints;

internal static class HealthEndpoints
{
    public static void MapHealth(this WebApplication app) =>
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
}
