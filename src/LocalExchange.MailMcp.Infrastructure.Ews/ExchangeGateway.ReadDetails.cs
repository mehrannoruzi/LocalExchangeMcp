using System.Globalization;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Infrastructure.Ews.Parsers;
using static LocalExchange.MailMcp.Infrastructure.Ews.EwsXml;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal sealed partial class ExchangeGateway
{
    public async Task<IReadOnlyList<MessageDetail>> GetConversationAsync(
        EwsCredential credential, string conversationId, int limit, CancellationToken cancellationToken)
    {
        var request = new XElement(Messages + "GetConversationItems",
            new XElement(Messages + "ItemShape", new XElement(Types + "BaseShape", "IdOnly")),
            new XElement(Messages + "MaxItemsToReturn", limit),
            new XElement(Messages + "SortOrder", "DateOrderAscending"),
            new XElement(Messages + "Conversations",
                new XElement(Types + "Conversation", new XElement(Types + "ConversationId", new XAttribute("Id", conversationId)))));
        string[] ids;
        try
        {
            var response = await soap.ReadAsync(credential, request, cancellationToken).ConfigureAwait(false);
            ids = response.Message.Descendants(Types + "Items").SelectMany(items => items.Elements())
                .Select(item => (string?)item.Element(Types + "ItemId")?.Attribute("Id"))
                .OfType<string>().Distinct(StringComparer.Ordinal).Take(limit).ToArray();
        }
        catch (ExchangeException error) when (error.ServerCode is "ErrorInvalidServerVersion" or "ErrorInvalidRequest"
            or "ErrorInvalidOperation" or "ErrorNotSupported")
        {
            var results = new List<MessageSummary>();
            foreach (var folder in new[] { "inbox", "sentitems" })
            {
                var page = await FindMessagesAsync(credential,
                    new MessageQuery(new FolderReference(folder, true), limit, ConversationId: conversationId),
                    cancellationToken).ConfigureAwait(false);
                results.AddRange(page.Items);
            }
            ids = results.OrderBy(item => item.Received).Select(item => item.Id)
                .Distinct(StringComparer.Ordinal).Take(limit).ToArray();
        }

        var details = new List<MessageDetail>(ids.Length);
        foreach (var id in ids)
        {
            details.Add(await GetMessageAsync(credential, id, BodyFormat.Unique, cancellationToken).ConfigureAwait(false));
        }
        return details.OrderBy(item => item.Summary.Received).ToArray();
    }

    public async Task<AttachmentData> GetAttachmentAsync(
        EwsCredential credential, string attachmentId, int maxBytes, CancellationToken cancellationToken)
    {
        var request = new XElement(Messages + "GetAttachment",
            new XElement(Messages + "AttachmentIds", new XElement(Types + "AttachmentId", new XAttribute("Id", attachmentId))));
        var response = await soap.ReadAsync(credential, request, cancellationToken).ConfigureAwait(false);
        var item = response.Message.Element(Messages + "Attachments")?.Elements().FirstOrDefault()
            ?? throw new ExchangeException(ExchangeFailure.NotFound);
        var size = long.TryParse((string?)item.Element(Types + "Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? count : 0;
        var name = (string?)item.Element(Types + "Name") ?? string.Empty;
        var type = (string?)item.Element(Types + "ContentType");
        var encoded = (string?)item.Element(Types + "Content");
        if (encoded is null || size > maxBytes || encoded.Length > 4L * ((maxBytes + 2) / 3))
        {
            return new AttachmentData(name, type, size, null);
        }
        try
        {
            var data = Convert.FromBase64String(encoded);
            return new AttachmentData(name, type, data.Length, data.Length <= maxBytes ? data : null);
        }
        catch (FormatException)
        {
            throw new ExchangeException(ExchangeFailure.Unexpected);
        }
    }

    public async Task<EventDetail> GetEventAsync(EwsCredential credential, string id, bool invitation, CancellationToken cancellationToken)
    {
        if (invitation)
        {
            var invite = await GetItemAsync(credential, id, ["meeting:AssociatedCalendarItemId"], cancellationToken)
                .ConfigureAwait(false);
            id = (string?)invite.Element(Types + "AssociatedCalendarItemId")?.Attribute("Id")
                ?? throw new ExchangeException(ExchangeFailure.NotFound);
        }
        return await GetEventDetailsAsync(credential, ItemId(id), cancellationToken).ConfigureAwait(false);
    }

    private async Task<EventDetail> GetEventDetailsAsync(EwsCredential credential, XElement itemId, CancellationToken cancellationToken)
    {
        var item = await GetItemAsync(credential, itemId,
            ["item:Subject", "item:Body", "item:ReminderMinutesBeforeStart", "calendar:Start", "calendar:End",
            "calendar:IsAllDayEvent", "calendar:Location", "calendar:Organizer", "calendar:MyResponseType", "calendar:IsRecurring",
            "calendar:CalendarItemType", "calendar:IsOnlineMeeting", "calendar:IsMeeting", "calendar:LegacyFreeBusyStatus",
            "calendar:RequiredAttendees", "calendar:OptionalAttendees", "calendar:MeetingWorkspaceUrl", "calendar:Recurrence"],
            cancellationToken).ConfigureAwait(false);
        if (item.Name != Types + "CalendarItem")
        {
            throw new ExchangeException(ExchangeFailure.NotFound);
        }
        return new EventDetail(ReadResponses.ReadEventSummary(item),
            Attendees(item, "RequiredAttendees", "required").Concat(Attendees(item, "OptionalAttendees", "optional")).ToArray(),
            (string?)item.Element(Types + "Body") ?? string.Empty, (string?)item.Element(Types + "MeetingWorkspaceUrl"),
            item.Element(Types + "Recurrence")?.Elements().FirstOrDefault()?.Name.LocalName,
            (int?)item.Element(Types + "ReminderMinutesBeforeStart"))
        {
            ExchangeType = (string?)item.Element(Types + "CalendarItemType")
        };
    }

    public async Task SetReadStateAsync(EwsCredential credential, string id, string? changeKey, bool isRead, CancellationToken cancellationToken)
    {
        var update = new XElement(Messages + "UpdateItem",
            new XAttribute("ConflictResolution", "AutoResolve"),
            new XAttribute("MessageDisposition", "SaveOnly"),
            new XElement(Messages + "ItemChanges", new XElement(Types + "ItemChange", ItemId(id, changeKey),
                new XElement(Types + "Updates", new XElement(Types + "SetItemField", Field("message:IsRead"),
                    new XElement(Types + "Message", new XElement(Types + "IsRead", isRead)))))));
        await soap.WriteAsync(credential, update, cancellationToken).ConfigureAwait(false);
    }

    private Task<XElement> GetItemAsync(EwsCredential credential, string id, string[] fields, CancellationToken token) =>
        GetItemAsync(credential, ItemId(id), fields, token);

    private async Task<XElement> GetItemAsync(EwsCredential credential, XElement itemId, string[] fields, CancellationToken token)
    {
        var operation = new XElement(Messages + "GetItem",
            new XElement(Messages + "ItemShape", new XElement(Types + "BaseShape", "IdOnly"),
                new XElement(Types + "BodyType", "HTML"),
                new XElement(Types + "AdditionalProperties", fields.Select(Field))),
            new XElement(Messages + "ItemIds", itemId));
        var result = await soap.ReadAsync(credential, operation, token).ConfigureAwait(false);
        return result.Message.Element(Messages + "Items")?.Elements().FirstOrDefault()
            ?? throw new ExchangeException(ExchangeFailure.NotFound);
    }

    private static IEnumerable<EventAttendee> Attendees(XElement item, string field, string type)
    {
        foreach (var attendee in item.Element(Types + field)?.Elements(Types + "Attendee") ?? [])
        {
            var mailbox = attendee.Element(Types + "Mailbox");
            var address = new MailboxAddress((string?)mailbox?.Element(Types + "Name") ?? string.Empty,
                (string?)mailbox?.Element(Types + "EmailAddress"), (string?)mailbox?.Element(Types + "RoutingType"));
            yield return new EventAttendee(address, type, (string?)attendee.Element(Types + "ResponseType") switch
            {
                "Accept" => "accept",
                "Decline" => "decline",
                "Tentative" => "tentative",
                _ => "none"
            });
        }
    }

    private static XElement ItemId(string id, string? changeKey = null) =>
        new(Types + "ItemId", new XAttribute("Id", id), changeKey is null ? null : new XAttribute("ChangeKey", changeKey));

    private static XElement Field(string value) => new(Types + "FieldURI", new XAttribute("FieldURI", value));
}
