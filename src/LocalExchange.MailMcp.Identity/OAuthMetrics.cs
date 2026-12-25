using System.Diagnostics.Metrics;

namespace LocalExchange.MailMcp.Identity;

internal static class OAuthMetrics
{
    private static readonly Meter Meter = new("LocalExchange.MailMcp.OAuth", "1.0.0");
    private static readonly Counter<long> Events = Meter.CreateCounter<long>("mailmcp_oauth_events");

    public static void Increment(string kind) => Events.Add(1, new KeyValuePair<string, object?>("event", kind));
}
