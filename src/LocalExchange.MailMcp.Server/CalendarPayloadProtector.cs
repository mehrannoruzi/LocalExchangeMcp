using LocalExchange.MailMcp.Application.Abstractions;
using Microsoft.AspNetCore.DataProtection;

namespace LocalExchange.MailMcp.Server;

internal sealed class CalendarPayloadProtector(IDataProtectionProvider provider, IConfiguration config) : IActionPayloadProtector
{
    private readonly ITimeLimitedDataProtector _protector =
        provider.CreateProtector("LocalExchange.MailMcp.CalendarConfirmation.v1").ToTimeLimitedDataProtector();

    public string Protect(string payload) => _protector.Protect(payload, TimeSpan.FromMinutes(config.GetValue<int>("Confirmation:TtlMinutes")));
    public string Unprotect(string payload) => _protector.Unprotect(payload);
}
