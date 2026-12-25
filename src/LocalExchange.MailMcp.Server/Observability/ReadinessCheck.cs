using System.Net;
using LocalExchange.MailMcp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace LocalExchange.MailMcp.Server.Observability;

internal sealed class ReadinessCheck(IServiceScopeFactory scopes, IConfiguration configuration, HttpClient client) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var database = scope.ServiceProvider.GetService<MailMcpDbContext>();
            var redis = scope.ServiceProvider.GetService<IConnectionMultiplexer>();
            if (database is null || redis is null || !await database.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
            {
                return HealthCheckResult.Unhealthy("Mailbox identity dependencies are unavailable.");
            }
            await redis.GetDatabase().PingAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            if (configuration.GetValue<bool>("Health:ProbeEws"))
            {
                using var response = await client.GetAsync(new Uri(configuration["Ews:Url"]!),
                    HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.Unauthorized)
                {
                    return HealthCheckResult.Unhealthy("Exchange readiness check failed.");
                }
            }
            return HealthCheckResult.Healthy();
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("A mailbox dependency is unavailable.");
        }
    }
}
