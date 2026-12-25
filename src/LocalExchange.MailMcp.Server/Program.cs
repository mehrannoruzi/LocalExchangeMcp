using LocalExchange.MailMcp.Server;
using LocalExchange.MailMcp.Identity;
using LocalExchange.MailMcp.Server.Observability;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using Serilog;

if (args is ["--migrate"])
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__Sql")))
    {
        Console.Error.WriteLine("The SQL connection environment variable is required.");
        Environment.ExitCode = 1;
        return;
    }
    try
    {
        await using var database = new MailMcpDbContextFactory().CreateDbContext([]);
        await database.Database.MigrateAsync();
        Console.WriteLine("Database migrations applied.");
    }
    catch (Exception)
    {
        Console.Error.WriteLine("Database migration failed. Check access and migration history.");
        Environment.ExitCode = 1;
    }
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Configuration
    .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appSettings.json"), optional: false)
    .AddEnvironmentVariables()
    .AddCommandLine(args);

builder.Services.AddOptions<ServerOptions>()
    .BindConfiguration(ServerOptions.SectionName)
    .ValidateDataAnnotations()
    .Validate(options => Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0
        && uri.AbsolutePath == "/"
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0, "Server:PublicBaseUrl must be an HTTPS origin.")
    .ValidateOnStart();

builder.Services.AddSerilog((services, logger) => ObservabilityHosting.ConfigureLogs(logger, builder.Configuration, services),
    preserveStaticLogger: true);
builder.AddMailObservability();
builder.AddMailRequestSecurity();

builder.Services.AddHealthChecks().AddCheck<ReadinessCheck>("readiness", tags: ["ready"]);
builder.Services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler
{
    AllowAutoRedirect = false, UseCookies = false, UseProxy = false
}) { Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int>("Health:ProbeTimeoutSeconds")) });
if (!builder.Environment.IsDevelopment() && !string.IsNullOrEmpty(builder.Configuration["Auth:DevApiKey"]))
{
    throw new InvalidOperationException("Development authentication is disabled outside Development.");
}

var oauthEnabled = builder.Configuration.GetValue<bool>("OAuth:Enabled");
if (oauthEnabled)
{
    builder.Services.AddAuthentication(OpenIddictSetup.ValidationScheme);
    builder.Services.AddMailIdentity(builder.Configuration, builder.Environment);
    builder.Services.AddHostedService<AuditRetention>();
}
else
{
    builder.Services.AddAuthentication(DevelopmentAuthentication.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, DevelopmentAuthentication>(DevelopmentAuthentication.SchemeName, _ => { });
    builder.Services.AddLocalMailboxSession();
}

builder.Services.AddAuthorization();

builder.Services.AddMailMcp(builder.Configuration)
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless);

await using var app = builder.Build();

app.UseMailRequestSecurity(oauthEnabled);
app.UseOpenTelemetryPrometheusScrapingEndpoint(context => context.Request.Path == "/metrics" &&
    context.Connection.LocalPort == app.Configuration.GetValue<int>("Observability:MetricsPort"));

if (oauthEnabled)
{
    var mcp = app.Services.GetRequiredService<IOptions<ServerOptions>>().Value;
    var metadata = new Uri(new Uri(mcp.PublicBaseUrl), "/.well-known/oauth-protected-resource").AbsoluteUri;
    app.Use(async (context, next) =>
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        if (context.Request.Path.StartsWithSegments("/oauth") || context.Request.Path.StartsWithSegments("/account"))
        {
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; form-action 'self'; base-uri 'none'";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            context.Response.Headers.CacheControl = "no-store";
        }
        if (context.Request.Path.Equals(mcp.McpPath, StringComparison.Ordinal))
        {
            context.Response.OnStarting(() =>
            {
                if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
                {
                    context.Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{metadata}\"";
                }
                return Task.CompletedTask;
            });
        }
        await next(context);
    });
}
app.UseAuthentication();

app.UseAuthorization();

if (oauthEnabled)
{
    app.MapMailIdentity();
}
if (oauthEnabled || app.Environment.IsDevelopment())
{
    app.MapMcp(app.Services.GetRequiredService<IOptions<ServerOptions>>().Value.McpPath).RequireAuthorization();
}

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

await app.RunAsync();

public partial class Program;
