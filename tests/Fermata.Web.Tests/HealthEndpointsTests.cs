using static Fermata.Web.Tests.FermataFactory;

namespace Fermata.Web.Tests;

public sealed class HealthEndpointsTests
{
    [Theory]
    [InlineData("/health")]
    [InlineData("/healthz")]
    public async Task HealthRoutesRespondWithoutSigningIn(string path)
    {
        await using var app = new FermataFactory();
        using var client = app.CreateClient();
        var health = await GetJsonAsync(client, path, default);
        Assert.Equal("ok", health.GetProperty("status").GetString());
    }
}
