using System.Security.Cryptography;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Infrastructure.Ews;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

if (args is not (["--live"] or ["--live", "--invalid-login"]))
{
    Console.Error.WriteLine("Usage: EwsSmoke --live [--invalid-login]");
    return 2;
}

var username = Environment.GetEnvironmentVariable("LOCAL_EXCHANGE_MAIL_USERNAME");
var password = Environment.GetEnvironmentVariable("LOCAL_EXCHANGE_MAIL_PASSWORD");
if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
{
    Console.Error.WriteLine("The test mailbox username and password environment variables are required.");
    return 2;
}

var invalidLogin = args.Length == 2;
var credential = new EwsCredential(Guid.NewGuid(), Guid.NewGuid(), username,
    invalidLogin ? Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) : password);
var builder = Host.CreateApplicationBuilder();
builder.Configuration
    .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appSettings.json"), optional: false)
    .AddEnvironmentVariables();
builder.Logging.ClearProviders();
builder.Services.AddEwsGateway();

try
{
    using var host = builder.Build();
    await host.StartAsync();
    try
    {
        var gateway = host.Services.GetRequiredService<IExchangeGateway>();
        var cancellationToken = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        var mailbox = await gateway.GetMailboxInfoAsync(credential, cancellationToken);
        if (invalidLogin)
        {
            Console.Error.WriteLine("The invalid-login check did not return AUTH_EXPIRED.");
            return 1;
        }

        if (mailbox.ServerVersion is { Build: null, Schema: null })
        {
            Console.Error.WriteLine("Exchange did not return a usable server version.");
            return 1;
        }

        var zoneId = builder.Configuration["Defaults:TimeZone"]!;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var today = TimeZoneInfo.ConvertTime(TimeProvider.System.GetUtcNow(), zone).Date;
        var tomorrow = today.AddDays(1);
        var start = new DateTimeOffset(today, zone.GetUtcOffset(today));
        var end = new DateTimeOffset(tomorrow, zone.GetUtcOffset(tomorrow));
        var messages = await gateway.FindMessagesAsync(credential, new MessageQuery(FolderReference.Inbox, 5),
            cancellationToken);
        var events = await gateway.GetCalendarViewAsync(credential, start, end, 50, cancellationToken);
        Console.WriteLine($"Exchange server schema: {mailbox.ServerVersion.Schema ?? "unavailable"}");
        Console.WriteLine($"Exchange server build: {mailbox.ServerVersion.Build?.ToString() ?? "unavailable"}");
        Console.WriteLine($"Latest inbox messages retrieved: {messages.Items.Count}/5");
        Console.WriteLine($"Calendar events retrieved for today ({zone.Id}): {events.Count}");
        return 0;
    }
    finally
    {
        await host.StopAsync();
    }
}
catch (ExchangeException error) when (invalidLogin && error.Failure == ExchangeFailure.AuthExpired)
{
    Console.WriteLine("Invalid login check: AUTH_EXPIRED");
    return 0;
}
catch (ExchangeException error)
{
    var code = error.Failure == ExchangeFailure.AuthExpired ? "AUTH_EXPIRED" : error.Failure.ToString();
    Console.Error.WriteLine($"EWS smoke failed: {code}");
    return 1;
}
catch (OptionsValidationException)
{
    Console.Error.WriteLine("EWS smoke configuration is invalid.");
    return 2;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("EWS smoke cancelled.");
    return 1;
}
