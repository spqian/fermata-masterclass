using Fermata.Core.Abstractions;
using Fermata.Core.Stores;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fermata.Web.Tests;

public sealed class CommunityIndexConfigurationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("object")]
    public async Task Default_and_object_backend_resolve_object_storage(string? backend)
    {
        await using var app = Factory(backend);
        Assert.IsType<ObjectStorageCommunityIndex>(app.Services.GetRequiredService<ICommunityIndex>());
    }

    [Fact]
    public async Task Invalid_backend_is_rejected()
    {
        await using var app = Factory("unknown");
        var error = Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<ICommunityIndex>());
        Assert.Contains("MASTERCLASS_COMMUNITY_INDEX_BACKEND", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Table_backend_requires_service_url(string? url)
    {
        await using var app = Factory("table", url);
        var error = Assert.Throws<InvalidOperationException>(() => app.Services.GetRequiredService<ICommunityIndex>());
        Assert.Contains("MASTERCLASS_TABLE_STORAGE_URL", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("customcommunity")]
    public async Task Table_backend_resolves_without_network_access(string? tableName)
    {
        await using var app = Factory("table", "https://example.table.core.windows.net", tableName);
        Assert.IsType<AzureTableCommunityIndex>(app.Services.GetRequiredService<ICommunityIndex>());
    }

    private static WebApplicationFactory<Program> Factory(string? backend, string? url = null, string? tableName = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["MASTERCLASS_COMMUNITY_INDEX_BACKEND"] = backend,
                    ["MASTERCLASS_TABLE_STORAGE_URL"] = url,
                    ["MASTERCLASS_COMMUNITY_TABLE_NAME"] = tableName
                }));
        });
}
