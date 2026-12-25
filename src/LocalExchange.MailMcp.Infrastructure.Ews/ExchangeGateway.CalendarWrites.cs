using System.Globalization;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using static LocalExchange.MailMcp.Infrastructure.Ews.EwsXml;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal sealed partial class ExchangeGateway : IExchangeCalendarWriter
{
    public async Task<IReadOnlyList<string?>> AvailabilityAsync(EwsCredential credential, string[] attendees,
        DateTimeOffset start, DateTimeOffset endTime, int interval, CancellationToken cancellationToken)
    {
        var all = new List<string?>();
        foreach (var chunk in attendees.Chunk(20))
        {
            var response = await soap.ReadAsync(credential, new XElement(Messages + "GetUserAvailabilityRequest",
                new XElement(Types + "TimeZone", new XElement(Types + "Bias", 0),
                    UtcTransition("StandardTime"), UtcTransition("DaylightTime")),
                new XElement(Messages + "MailboxDataArray", chunk.Select(address => new XElement(Types + "MailboxData",
                    new XElement(Types + "Email", new XElement(Types + "Address", address), new XElement(Types + "RoutingType", "SMTP")),
                    new XElement(Types + "AttendeeType", "Required"), new XElement(Types + "ExcludeConflicts", false)))),
                new XElement(Types + "FreeBusyViewOptions",
                    new XElement(Types + "TimeWindow", new XElement(Types + "StartTime", WithoutOffset(start)),
                        new XElement(Types + "EndTime", WithoutOffset(endTime))),
                    new XElement(Types + "MergedFreeBusyIntervalInMinutes", interval),
                    new XElement(Types + "RequestedView", "MergedOnly"))), cancellationToken).ConfigureAwait(false);
            var rows = response.Message.Element(Messages + "FreeBusyResponseArray")?.Elements(Messages + "FreeBusyResponse").ToArray() ?? [];
            if (rows.Length != chunk.Length)
            {
                throw new ExchangeException(ExchangeFailure.Unexpected);
            }
            foreach (var row in rows)
            {
                var ok = (string?)row.Element(Messages + "ResponseMessage")?.Element(Messages + "ResponseCode") == "NoError";
                all.Add(ok ? (string?)row.Descendants(Types + "MergedFreeBusy").FirstOrDefault() : null);
            }
        }
        return all;
    }

    public Task<EventDetail> GetSeriesAsync(EwsCredential credential, string occurrenceId, CancellationToken cancellationToken) =>
        GetEventDetailsAsync(credential, new XElement(Types + "RecurringMasterItemId", new XAttribute("OccurrenceId", occurrenceId)), cancellationToken);

    public async Task<ItemVersion> CreateEventAsync(EwsCredential credential, CalendarChange change, bool notify,
        CancellationToken cancellationToken)
    {
        var response = await soap.WriteAsync(credential, new XElement(Messages + "CreateItem",
            new XAttribute("SendMeetingInvitations", Mode(notify)), StoredFolder("calendar"),
            new XElement(Messages + "Items", new XElement(Types + "CalendarItem",
                Fields(change).Select(field => field.Element)))), cancellationToken).ConfigureAwait(false);
        return ReadItemVersion(response);
    }

    public async Task<ItemVersion> UpdateEventAsync(EwsCredential credential, ItemVersion item, CalendarChange change,
        bool notify, CancellationToken cancellationToken)
    {
        var changes = Fields(change).Select(field => field.Element is null
            ? new XElement(Types + "DeleteItemField", Field(field.Uri))
            : new XElement(Types + "SetItemField", Field(field.Uri), new XElement(Types + "CalendarItem", field.Element)));
        var response = await soap.WriteAsync(credential, new XElement(Messages + "UpdateItem",
            new XAttribute("ConflictResolution", "NeverOverwrite"), new XAttribute("SendMeetingInvitationsOrCancellations", Mode(notify)),
            new XElement(Messages + "ItemChanges", new XElement(Types + "ItemChange", ItemId(item.Id, item.ChangeKey),
                new XElement(Types + "Updates", changes)))), cancellationToken).ConfigureAwait(false);
        return ReadItemVersion(response);
    }

    public async Task CancelEventAsync(EwsCredential credential, ItemVersion item, string? html, bool notify,
        CancellationToken cancellationToken)
    {
        if (!notify)
        {
            await soap.WriteAsync(credential, new XElement(Messages + "DeleteItem",
                new XAttribute("DeleteType", "MoveToDeletedItems"), new XAttribute("SendMeetingCancellations", "SendToNone"),
                new XElement(Messages + "ItemIds", ItemId(item.Id, item.ChangeKey))), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RespondWithAsync(credential, item, "CancelCalendarItem", html, true, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task RespondAsync(EwsCredential credential, ItemVersion item, string response, string? html, bool notify,
        CancellationToken cancellationToken) => RespondWithAsync(credential, item, response switch
        {
            "accept" => "AcceptItem", "tentative" => "TentativelyAcceptItem", "decline" => "DeclineItem",
            _ => throw new ExchangeException(ExchangeFailure.Validation)
        }, html, notify, cancellationToken);

    private async Task RespondWithAsync(EwsCredential credential, ItemVersion item, string type, string? html,
        bool notify, CancellationToken token)
    {
        await soap.WriteAsync(credential, new XElement(Messages + "CreateItem",
            new XAttribute("MessageDisposition", notify ? "SendAndSaveCopy" : "SaveOnly"),
            new XElement(Messages + "Items", new XElement(Types + type,
                new XElement(Types + "ReferenceItemId", new XAttribute("Id", item.Id),
                    item.ChangeKey is null ? null : new XAttribute("ChangeKey", item.ChangeKey)),
                html is null ? null : FormatBody("NewBodyContent", html)))), token).ConfigureAwait(false);
    }

    private static IEnumerable<(string Uri, XElement? Element)> Fields(CalendarChange change)
    {
        if (change.Subject is not null) yield return ("item:Subject", new XElement(Types + "Subject", change.Subject));
        if (change.Html is not null) yield return ("item:Body", FormatBody("Body", change.Html));
        if (change.ReminderMinutes is { } reminder)
        {
            yield return ("item:ReminderIsSet", new XElement(Types + "ReminderIsSet", true));
            yield return ("item:ReminderMinutesBeforeStart", new XElement(Types + "ReminderMinutesBeforeStart", reminder));
        }
        if (change.Start is { } start) yield return ("calendar:Start", new XElement(Types + "Start", Timestamp(start)));
        if (change.End is { } end) yield return ("calendar:End", new XElement(Types + "End", Timestamp(end)));
        if (change.IsAllDay is { } allDay) yield return ("calendar:IsAllDayEvent", new XElement(Types + "IsAllDayEvent", allDay));
        if (change.ShowAs is { } status)
        {
            yield return ("calendar:LegacyFreeBusyStatus", new XElement(Types + "LegacyFreeBusyStatus",
                status == "oof" ? "OOF" : char.ToUpperInvariant(status[0]) + status[1..]));
        }
        if (change.Location is not null) yield return ("calendar:Location", new XElement(Types + "Location", change.Location));
        if (change.Required is not null) yield return ("calendar:RequiredAttendees", People("RequiredAttendees", change.Required));
        if (change.Optional is not null) yield return ("calendar:OptionalAttendees", People("OptionalAttendees", change.Optional));
    }

    private static XElement? People(string element, string[] values) => values.Length == 0 ? null
        : new XElement(Types + element, values.Select(value => new XElement(Types + "Attendee", Mailbox(value))));
    private static string Mode(bool notify) => notify ? "SendToAllAndSaveCopy" : "SendToNone";
    private static string Timestamp(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    private static string WithoutOffset(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    private static XElement UtcTransition(string name) => new(Types + name, new XElement(Types + "Bias", 0),
        new XElement(Types + "Time", "00:00:00"), new XElement(Types + "DayOrder", 1),
        new XElement(Types + "Month", 1), new XElement(Types + "DayOfWeek", "Sunday"));
}
