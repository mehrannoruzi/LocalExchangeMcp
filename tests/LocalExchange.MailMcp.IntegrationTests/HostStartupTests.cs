using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalExchange.MailMcp.IntegrationTests;

public sealed class HostStartupTests
{
    [Fact]
    public async Task LivenessSucceedsWithoutExternalServices()
    {
        using var host = new WebApplicationFactory<Program>();
        using var client = host.CreateClient();

        using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Server:PublicBaseUrl", "http://mail.example.test")]
    [InlineData("Server:McpPath", "mcp")]
    public void InvalidServerSettingsFailAtStartup(string key, string invalidValue)
    {
        using var factory = new WebApplicationFactory<Program>();
        using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [key] = invalidValue
                })));

        Assert.Throws<OptionsValidationException>(() => host.CreateClient());
    }
}
