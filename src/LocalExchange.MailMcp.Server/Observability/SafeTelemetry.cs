using System.Diagnostics;
using System.Diagnostics.Metrics;
using LocalExchange.MailMcp.Infrastructure.Persistence;
using Elastic.Ingest.Elasticsearch.DataStreams;
using Elastic.Serilog.Sinks;
using Elastic.Transport;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Sentry;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using ILogger = Microsoft.Extensions.Logging.ILogger;

namespace LocalExchange.MailMcp.Server.Observability;

internal static class Diagnostics
{
    private static readonly Dictionary<Guid, int> ActiveUsers = [];
    private static readonly object UserLock = new();

    public const string MeterName = "LocalExchange.MailMcp";
    public static readonly ActivitySource Traces = new(MeterName, "1.0.0");
    public static readonly Meter Metrics = new(MeterName, "1.0.0");
    public static readonly Counter<long> Calls = Metrics.CreateCounter<long>("mailmcp_tool_calls");
    public static readonly Histogram<double> Duration = Metrics.CreateHistogram<double>("mailmcp_tool_duration", "s");
    public static readonly Counter<long> Confirmations = Metrics.CreateCounter<long>("mailmcp_confirmations");
    public static readonly ObservableGauge<int> Users = Metrics.CreateObservableGauge("mailmcp_active_users", CountUsers);

    public static void StartUser(Guid user)
    {
        lock (UserLock)
        {
            ActiveUsers[user] = ActiveUsers.GetValueOrDefault(user) + 1;
        }
    }

    public static void FinishUser(Guid user)
    {
        lock (UserLock)
        {
            if (ActiveUsers[user] == 1)
            {
                ActiveUsers.Remove(user);
                return;
            }
            ActiveUsers[user]--;
        }
    }

    private static int CountUsers()
    {
        lock (UserLock)
        {
            return ActiveUsers.Count;
        }
    }
}

internal sealed partial class SafeTelemetry(IServiceProvider services, TimeProvider clock, ILogger<SafeTelemetry> logger)
{
    public async Task RecordAsync(string tool, Guid userId, string outcome, string correlation, long elapsedMs, CancellationToken token)
    {
        var ok = outcome == "OK";
        Diagnostics.Calls.Add(1, new("tool", tool), new("outcome", ok ? "success" : "error"),
            new("error_code", ok ? "none" : outcome));
        Diagnostics.Duration.Record(elapsedMs / 1000d, new KeyValuePair<string, object?>("tool", tool));
        if (tool is "action_confirm" or "action_cancel")
        {
            var confirmationResult = outcome switch
            {
                "OK" => tool == "action_confirm" ? "confirmed" : "cancelled",
                "CONFIRMATION_EXPIRED" => "expired",
                _ => outcome
            };
            Diagnostics.Confirmations.Add(1, new("type", tool), new("result", confirmationResult));
        }
        ToolCompleted(logger, tool, userId, outcome, correlation, elapsedMs);
        if (userId != Guid.Empty && services.GetService<MailMcpDbContext>() is { } db)
        {
            try
            {
                db.AuditEntries.Add(new AuditEntry
                {
                    UserId = userId, Tool = tool, Outcome = outcome, CorrelationId = correlation,
                    DurationMs = elapsedMs, CreatedAt = clock.GetUtcNow()
                });
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                AuditFailed(logger, correlation);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information,
        Message = "MCP tool {Tool} user {MailboxUserId} outcome {Outcome} trace {CorrelationId} elapsed {DurationMs}ms")]
    private static partial void ToolCompleted(ILogger logger, string tool, Guid mailboxUserId, string outcome, string correlationId,
        long durationMs);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "MCP audit write failed for trace {CorrelationId}")]
    private static partial void AuditFailed(ILogger logger, string correlationId);
}

internal static class ObservabilityHosting
{
    public static void AddMailObservability(this WebApplicationBuilder builder)
    {
        builder.Services.AddScoped<SafeTelemetry>();
        builder.Services.AddOpenTelemetry()
            .WithMetrics(metrics => metrics.AddMeter(Diagnostics.Metrics.Name, "LocalExchange.MailMcp.Ews", "LocalExchange.MailMcp.OAuth")
                .AddPrometheusExporter(options => options.ScopeInfoEnabled = false))
            .WithTracing(traces =>
            {
                traces.AddSource(Diagnostics.MeterName, "LocalExchange.MailMcp.Ews");
                if (Https(builder.Configuration["Observability:OtlpEndpoint"]) is { } endpoint)
                {
                    traces.AddOtlpExporter(options => options.Endpoint = endpoint);
                }
            });
        if (builder.Configuration["Sentry:Dsn"] is { Length: > 0 } dsn)
        {
            builder.WebHost.UseSentry(options =>
            {
                options.Dsn = dsn;
                options.SendDefaultPii = false;
                options.TracesSampleRate = 0;
                options.SetBeforeSend((source, _) => new SentryEvent
                {
                    Message = "LocalExchange Mail MCP failure", Level = source.Level
                });
            });
        }
    }

    public static void ConfigureLogs(LoggerConfiguration logger, IConfiguration configuration, IServiceProvider services)
    {
        logger.ReadFrom.Configuration(configuration)
            .Filter.ByIncludingOnly(entry => entry.Exception is null
                && entry.Properties.TryGetValue("SourceContext", out var name)
                && name is ScalarValue { Value: string category }
                && (category == typeof(SafeTelemetry).FullName || category == "Microsoft.Hosting.Lifetime"));
        foreach (var sink in services.GetServices<ILogEventSink>())
        {
            logger.WriteTo.Sink(sink);
        }
        if (Https(configuration["Observability:ElasticsearchEndpoint"]) is { } endpoint
            && configuration["Observability:ElasticsearchApiKey"] is { Length: > 0 } key)
        {
            logger.WriteTo.Elasticsearch([endpoint], options =>
            {
                options.DataStream = new DataStreamName("logs", "mailmcp", "default");
            }, transport => transport.Authentication(new ApiKey(key)));
        }
    }

    private static Uri? Https(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var endpoint)
        && endpoint.Scheme == "https" && endpoint.UserInfo.Length == 0 && endpoint.Fragment.Length == 0 ? endpoint : null;
}

internal sealed partial class AuditRetention(IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock,
    ILogger<SafeTelemetry> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var interval = new PeriodicTimer(TimeSpan.FromHours(config.GetValue<int>("Observability:MaintenanceIntervalHours")), clock);
        while (await interval.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MailMcpDbContext>();
            var before = clock.GetUtcNow().AddDays(-config.GetValue<int>("Observability:AuditRetentionDays"));
            try
            {
                await db.AuditEntries.Where(entry => entry.CreatedAt < before).ExecuteDeleteAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                CleanupFailed(logger);
            }
        }
    }

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "MCP audit retention job failed")]
    private static partial void CleanupFailed(ILogger logger);
}
