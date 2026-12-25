using LocalExchange.MailMcp.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration
    .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appSettings.json"), optional: false)
    .AddEnvironmentVariables()
    .AddCommandLine(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.AddFilter((category, _) => category == "LocalExchange.MailMcp.Server.Observability.SafeTelemetry");
builder.Services.AddLocalMailboxSession();
builder.Services.AddMailMcp(builder.Configuration).WithStdioServerTransport();
using var host = builder.Build();
await host.RunAsync();
