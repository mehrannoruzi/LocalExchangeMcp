using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal static class EwsTelemetry
{
    private static readonly Meter Meter = new("LocalExchange.MailMcp.Ews", "1.0.0");
    public static readonly ActivitySource Source = new("LocalExchange.MailMcp.Ews", "1.0.0");
    public static readonly Counter<long> Requests = Meter.CreateCounter<long>("mailmcp_ews_requests");
    public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("mailmcp_ews_duration", "s");
}
