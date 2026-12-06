using Fermata.Web;
using Fermata.Web.Auth;
using Fermata.Web.Endpoints;

var builder = WebApplication.CreateBuilder(args);
builder.AddFermataWeb();
var app = builder.Build();
app.Use((HttpContext http, RequestDelegate next) => WebHttp.HandleErrorsAsync(http, next, http.RequestAborted));
var callbackUri = app.Services.GetRequiredService<AuthOptions>().CallbackUri;
app.Use(async (HttpContext http, RequestDelegate next) =>
{
    if (callbackUri is not null &&
        (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) &&
        string.Equals(http.Request.Host.Host, $"www.{callbackUri.Host}", StringComparison.OrdinalIgnoreCase))
    {
        http.Response.Redirect($"{callbackUri.GetLeftPart(UriPartial.Authority)}" +
            $"{http.Request.PathBase.Add(http.Request.Path).ToUriComponent()}{http.Request.QueryString.ToUriComponent()}",
            permanent: true, preserveMethod: true);
        return;
    }
    await next(http);
});
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (app.Environment.IsDevelopment())
            ctx.Context.Response.Headers.CacheControl = "no-cache";
    }
});
app.MapHealth();
app.MapFermataAuth();
app.MapProfile();
app.MapSponsorships();
app.MapTakes();
app.MapLibrary();
app.MapLessons();
app.MapCommunity();
app.MapLessonChat();
app.MapDrills();
app.MapGet("/", (IWebHostEnvironment env) => WebHttp.Page(env, "index"));
app.MapGet("/community", (IWebHostEnvironment env) => WebHttp.Page(env, "community"));
app.MapGet("/share/{token}", (IWebHostEnvironment env) => WebHttp.Page(env, "player"));
app.MapGet("/settings", (IWebHostEnvironment env) => WebHttp.Page(env, "settings"));
app.MapGet("/redeem", (IWebHostEnvironment env) => WebHttp.Page(env, "redeem"));
await app.RunAsync();

public partial class Program;
