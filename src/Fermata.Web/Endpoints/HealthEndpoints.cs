namespace Fermata.Web.Endpoints;

internal static class HealthEndpoints
{
    public static void MapHealth(this WebApplication app)
    {
        app.MapGet("/health", Check);
        app.MapGet("/healthz", Check);
    }

    private static IResult Check() => Results.Ok(new { status = "ok" });
}
