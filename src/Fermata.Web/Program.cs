using Fermata.Web;
using Fermata.Web.Endpoints;

var builder = WebApplication.CreateBuilder(args);
builder.AddFermataWeb();
var app = builder.Build();
app.Use((HttpContext http, RequestDelegate next) => WebHttp.HandleErrorsAsync(http, next, http.RequestAborted));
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
