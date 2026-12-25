using LocalExchange.MailMcp.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

public static class EwsServiceCollectionExtensions
{
    public static IServiceCollection AddEwsGateway(this IServiceCollection services)
    {
        services.AddOptions<EwsOptions>()
            .BindConfiguration(EwsOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(options => options.Url is { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0,
                Query.Length: 0, Fragment.Length: 0 }, "Ews:Url must be an absolute HTTPS URL.")
            .Validate(options => options.RequestTimeoutSeconds <= options.TotalTimeoutSeconds,
                "EWS total timeout must be at least the per-request timeout.")
            .Validate(options => Enum.IsDefined(options.AuthMode), "Ews:AuthMode is invalid.")
            .Validate(options => !options.LogSoapBodies, "EWS SOAP body logging must be disabled.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<EwsTimeZoneOptions>()
            .BindConfiguration("Defaults")
            .Validate(options => TimeZoneInfo.TryConvertIanaIdToWindowsId(options.TimeZone, out _),
                "Defaults:TimeZone must map from an IANA ID to an Exchange time zone.")
            .ValidateOnStart();
        services.AddSingleton<EwsHttpClientFactory>();
        services.AddSingleton<EwsSoapClient>();
        services.AddSingleton<ExchangeGateway>();
        services.AddSingleton<IExchangeGateway>(provider => provider.GetRequiredService<ExchangeGateway>());
        services.AddSingleton<IExchangeMailWriter>(provider => provider.GetRequiredService<ExchangeGateway>());
        services.AddSingleton<IExchangeCalendarWriter>(provider => provider.GetRequiredService<ExchangeGateway>());
        return services;
    }
}

internal sealed class EwsTimeZoneOptions
{
    public string TimeZone { get; init; } = string.Empty;
}
