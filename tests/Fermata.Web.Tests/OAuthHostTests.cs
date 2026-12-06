using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Fermata.Web.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fermata.Web.Tests;

public sealed class OAuthHostTests
{
    private const string Origin = "https://fermatalesson.com";

    [Theory]
    [InlineData("GET", "/", Origin + "/")]
    [InlineData("HEAD", "/settings?tab=profile", Origin + "/settings?tab=profile")]
    [InlineData("GET", "/auth/login", Origin + "/auth/login")]
    [InlineData("GET", "/auth/login?return_to=%2Fsettings", Origin + "/auth/login?return_to=%2Fsettings")]
    [InlineData("GET", "/assets/app.js?version=1", Origin + "/assets/app.js?version=1")]
    public async Task WwwRedirectsBeforeServingPagesOrWritingCookies(string method, string path, string expected)
    {
        await using var factory = new FermataFactory();
        await using var app = Configure(factory);
        using var client = app.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        using var request = new HttpRequestMessage(new HttpMethod(method), "https://WWW.fermatalesson.com" + path);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.AbsoluteUri);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData(null, Origin + "/auth/login")]
    [InlineData("/settings?tab=profile", Origin + "/auth/login?return_to=%2Fsettings%3Ftab%3Dprofile")]
    [InlineData("//evil.example", Origin + "/auth/login?return_to=%2F")]
    public async Task LoginOnAnotherHostRedirectsBeforeWritingFlow(string? returnTo, string expected)
    {
        await using var factory = new FermataFactory();
        await using var app = Configure(factory);
        using var client = app.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        var url = "https://alternate.example/auth/login";
        if (returnTo is not null)
            url = QueryHelpers.AddQueryString(url, "return_to", returnTo);
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.AbsoluteUri);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignedInCallbackReplayRedirectsForMissingOrExpiredFlow(bool expired)
    {
        await using var factory = new FermataFactory();
        await using var app = Configure(factory);
        using var client = app.CreateClient(new()
        {
            BaseAddress = new Uri(Origin), AllowAutoRedirect = false, HandleCookies = false
        });
        var cookies = SessionCookie(app);
        if (expired)
        {
            using var login = await client.GetAsync("/auth/login");
            var flowCookie = Cookie(login, "fermata_oauth");
            var payload = JsonNode.Parse(WebEncoders.Base64UrlDecode(flowCookie.Split('=')[1].Split('.')[0]))!;
            payload["Expires"] = DateTimeOffset.UtcNow.AddMinutes(-1);
            var content = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(payload.ToJsonString()));
            var secret = app.Services.GetRequiredService<AuthOptions>().Secret;
            var mac = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes($"fermata_oauth:{content}"));
            cookies += $"; fermata_oauth={content}.{WebEncoders.Base64UrlEncode(mac)}";
        }
        client.DefaultRequestHeaders.Add("Cookie", cookies);
        using var response = await client.GetAsync("/auth/callback?code=used&state=used");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingFlowWithoutValidSessionStillFails(bool tamperedSession)
    {
        await using var factory = new FermataFactory();
        await using var app = Configure(factory);
        using var client = app.CreateClient(new() { BaseAddress = new Uri(Origin), AllowAutoRedirect = false });
        if (tamperedSession)
            client.DefaultRequestHeaders.Add("Cookie", "fermata_session=invalid.signature");
        using var response = await client.GetAsync("/auth/callback?code=used&state=used");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Invalid or expired sign-in request.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ValidFlowWithWrongStateStillFailsForSignedInUser()
    {
        await using var factory = new FermataFactory();
        await using var app = Configure(factory);
        using var client = app.CreateClient(new()
        {
            BaseAddress = new Uri(Origin), AllowAutoRedirect = false, HandleCookies = false
        });
        using var login = await client.GetAsync("/auth/login");
        client.DefaultRequestHeaders.Add("Cookie", SessionCookie(app) + "; " + Cookie(login, "fermata_oauth"));
        using var response = await client.GetAsync("/auth/callback?code=test&state=wrong");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CanonicalLoginAndCallbackCompleteAndReplayDoesNotExchangeAgain()
    {
        await using var factory = new FermataFactory();
        using var google = new GoogleHandler();
        await using var app = Configure(factory, google);
        using var client = app.CreateClient(new() { BaseAddress = new Uri(Origin), AllowAutoRedirect = false });
        using var login = await client.GetAsync("/auth/login?return_to=%2Fsettings");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("accounts.google.com", login.Headers.Location?.Host);
        var flow = Assert.Single(login.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("fermata_oauth=", flow);
        Assert.Contains("secure", flow, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", flow, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", flow, StringComparison.OrdinalIgnoreCase);
        var query = QueryHelpers.ParseQuery(login.Headers.Location!.Query);
        Assert.Equal(Origin + "/auth/callback", query["redirect_uri"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        var callbackUrl = QueryHelpers.AddQueryString("/auth/callback", new Dictionary<string, string?>
        {
            ["code"] = "test-code", ["state"] = query["state"].ToString()
        });
        using var callback = await client.GetAsync(callbackUrl);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/settings", callback.Headers.Location?.OriginalString);
        Assert.Contains(callback.Headers.GetValues("Set-Cookie"), value => value.StartsWith("fermata_session="));
        using var me = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Contains("google-user", await me.Content.ReadAsStringAsync());
        using var replay = await client.GetAsync(callbackUrl);
        Assert.Equal(HttpStatusCode.Redirect, replay.StatusCode);
        Assert.Equal("/", replay.Headers.Location?.OriginalString);
        Assert.Equal(2, google.RequestCount);
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Configure(
        FermataFactory factory, GoogleHandler? google = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                var options = (AuthOptions)services.Single(service => service.ServiceType == typeof(AuthOptions))
                    .ImplementationInstance!;
                services.RemoveAll<AuthOptions>();
                services.AddSingleton(options with
                {
                    ClientId = "test-client", ClientSecret = "test-secret", CallbackUrl = Origin + "/auth/callback"
                });
                if (google is not null)
                    services.AddHttpClient<GoogleOAuthClient>().ConfigurePrimaryHttpMessageHandler(() => google);
            });
        });

    private static string Cookie(HttpResponseMessage response, string name) =>
        response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(name + "=")).Split(';')[0];

    private static string SessionCookie(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app)
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        app.Services.GetRequiredService<SessionCookieService>().SignIn(http, "google-user");
        return http.Response.Headers.SetCookie.ToString().Split(';')[0];
    }

    private sealed class GoogleHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            RequestCount++;
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                var body = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                Assert.Equal(Origin + "/auth/callback", body["redirect_uri"].ToString());
                Assert.Equal("test-code", body["code"].ToString());
                Assert.NotEmpty(body["code_verifier"].ToString());
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"test-token"}""",
                    Encoding.UTF8, "application/json") };
            }
            Assert.Equal("openidconnect.googleapis.com", request.RequestUri.Host);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-token", request.Headers.Authorization?.Parameter);
            return new(HttpStatusCode.OK) { Content = new StringContent(
                """{"sub":"google-user","email":"user@example.com","name":"User","email_verified":true}""",
                Encoding.UTF8, "application/json") };
        }
    }
}
