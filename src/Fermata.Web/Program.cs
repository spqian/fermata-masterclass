using Fermata.Web;
using Fermata.Web.Endpoints;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);
builder.AddFermataWeb();
var app = builder.Build();
var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
};
forwardedHeaders.KnownIPNetworks.Clear();
forwardedHeaders.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeaders);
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
app.MapLessons();
app.MapLessonChat();
app.MapDrills();
app.MapGet("/", (IWebHostEnvironment env) => WebHttp.Page(env, "index"));
app.MapGet("/settings", (IWebHostEnvironment env) => WebHttp.Page(env, "settings"));
app.MapGet("/redeem", (IWebHostEnvironment env) => WebHttp.Page(env, "redeem"));
await app.RunAsync();

public partial class Program;
