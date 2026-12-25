using System.Net.Http.Headers;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using Xunit;

namespace LocalExchange.MailMcp.McpTests;

public sealed class CalendarTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private static readonly string[] Colleagues = ["a@example.invalid", "b@example.invalid", "c@example.invalid"];

    [Fact]
    public async Task FindsSharedTimeAndChecksEveryCalendarWritePath()
    {
        var calendar = new CalendarFixture();
        using var host = ReadContractTests.CreateHost(services =>
        {
            services.RemoveAll<IExchangeGateway>();
            services.RemoveAll<IExchangeCalendarWriter>();
            services.AddSingleton<IExchangeGateway>(calendar);
            services.AddSingleton<IExchangeCalendarWriter>(calendar);
        });
        using var http = host.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-development-key");
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http), cancellationToken: TestToken);
        var slots = await client.CallToolAsync("calendar_find_free_slots", new Dictionary<string, object?>
        {
            ["attendees"] = Colleagues, ["durationMinutes"] = 45, ["windowStart"] = "2026-11-28T08:00:00+03:30",
            ["windowEnd"] = "2026-11-28T12:00:00+03:30"
        }, cancellationToken: TestToken);
        Assert.False(slots.IsError ?? false);
        Assert.True(slots.StructuredContent!.Value.GetProperty("suggestions")[0].GetProperty("allFree").GetBoolean());
        Assert.Equal(4, calendar.LastAvailabilityCount);

        var proposed = new Dictionary<string, object?>
        {
            ["subject"] = "جلسه ساختگی", ["start"] = "2026-11-28T09:00", ["end"] = "2026-11-28T10:00",
            ["attendees"] = Colleagues
        };
        await StageAndConfirm("calendar_create_event", proposed, "created");
        await StageAndConfirm("calendar_update_event", new() { ["id"] = "synthetic-event", ["location"] = "Other room" }, "updated");
        await StageAndConfirm("calendar_cancel_event", new() { ["id"] = "synthetic-event" }, "cancelled");
        await StageAndConfirm("calendar_respond", new() { ["id"] = "synthetic-invitation", ["response"] = "accept" }, "responded");
        Assert.Equal(4, calendar.Writes);
        var privateResponse = await client.CallToolAsync("calendar_respond", new Dictionary<string, object?>
            { ["id"] = "synthetic-invitation", ["response"] = "accept", ["sendResponse"] = false }, cancellationToken: TestToken);
        Assert.Equal("recorded", privateResponse.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.False(calendar.Notify);

        async Task StageAndConfirm(string operation, Dictionary<string, object?> args, string expected)
        {
            var count = calendar.Writes;
            var result = await client.CallToolAsync(operation, args, cancellationToken: TestToken);
            Assert.False(result.IsError ?? false, operation);
            Assert.Equal("pending_confirmation", result.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.Equal(count, calendar.Writes);
            var id = result.StructuredContent.Value.GetProperty("confirmationId").GetString();
            var confirmed = await client.CallToolAsync("action_confirm", new Dictionary<string, object?>
                { ["confirmationId"] = id }, cancellationToken: TestToken);
            Assert.False(confirmed.IsError ?? false, operation);
            Assert.Equal(expected, confirmed.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.Equal(count + 1, calendar.Writes);
        }
    }

    private sealed class CalendarFixture : ReadGatewayFixture, IExchangeCalendarWriter
    {
        public int Writes { get; private set; }
        public bool Notify { get; private set; }
        public int LastAvailabilityCount { get; private set; }
        private static readonly ItemVersion Item = new("synthetic-new-event", "new-revision");

        public Task<IReadOnlyList<string?>> AvailabilityAsync(EwsCredential credential, string[] attendees, DateTimeOffset start,
            DateTimeOffset endTime, int interval, CancellationToken cancellationToken)
        {
            LastAvailabilityCount = attendees.Length;
            var slots = new string('0', (int)Math.Ceiling((endTime - start).TotalMinutes / interval));
            return Task.FromResult<IReadOnlyList<string?>>(attendees.Select(_ => slots).ToArray());
        }

        public override async Task<EventDetail> GetEventAsync(EwsCredential credential, string id, bool invitation,
            CancellationToken cancellationToken)
        {
            var current = await base.GetEventAsync(credential, id, invitation, cancellationToken);
            return current with
            {
                Summary = current.Summary with { Id = id, MyResponse = id == "synthetic-invitation" ? "NoResponseReceived" : "Organizer" }
            };
        }

        public Task<EventDetail> GetSeriesAsync(EwsCredential credential, string occurrenceId, CancellationToken cancellationToken) =>
            GetEventAsync(credential, occurrenceId, false, cancellationToken);
        public Task<ItemVersion> CreateEventAsync(EwsCredential credential, CalendarChange change, bool notify, CancellationToken cancellationToken) =>
            Write(notify);
        public Task<ItemVersion> UpdateEventAsync(EwsCredential credential, ItemVersion item, CalendarChange change, bool notify,
            CancellationToken cancellationToken) => Write(notify);
        public Task CancelEventAsync(EwsCredential credential, ItemVersion item, string? html, bool notify, CancellationToken cancellationToken) =>
            Write(notify);
        public Task RespondAsync(EwsCredential credential, ItemVersion item, string response, string? html, bool notify, CancellationToken cancellationToken) =>
            Write(notify);
        private Task<ItemVersion> Write(bool notify)
        {
            Notify = notify;
            Writes++;
            return Task.FromResult(Item);
        }
    }
}
