using System.Globalization;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Infrastructure.Ews.Requests;
using static LocalExchange.MailMcp.Infrastructure.Ews.EwsXml;

namespace LocalExchange.MailMcp.Infrastructure.Ews.Parsers;

internal static class ReadResponses
{
    public static ServerVersionInfo ServerVersion(EwsResponse response)
    {
        var header = response.VersionHeader;
        var major = NonNegativeInt((string?)header?.Attribute("MajorVersion"));
        var minor = NonNegativeInt((string?)header?.Attribute("MinorVersion"));
        var majorBuild = NonNegativeInt((string?)header?.Attribute("MajorBuildNumber"));
        var minorBuild = NonNegativeInt((string?)header?.Attribute("MinorBuildNumber"));
        var build = major is { } a && minor is { } b && majorBuild is { } c && minorBuild is { } d
            ? new Version(a, b, c, d)
            : null;
        var schema = (string?)header?.Attribute("Version");
        return new ServerVersionInfo(IsSchemaName(schema) ? schema : null, build);
    }

    public static PagedResult<FolderInfo> Folders(EwsResponse response)
    {
        var root = Required(response.Message, Messages + "RootFolder");
        var folders = PageEntries(root, "Folders").Where(folder => folder.Name == Types + "Folder")
            .Where(folder => Value(folder, "FolderClass") is "IPF.Note")
            .Select(folder => new FolderInfo(
                Id(Required(folder, Types + "FolderId")),
                (string?)folder.Element(Types + "ParentFolderId")?.Attribute("Id"),
                Value(folder, "DisplayName") ?? string.Empty,
                NonNegativeInt(Value(folder, "TotalCount")) ?? 0,
                NonNegativeInt(Value(folder, "UnreadCount")) ?? 0,
                NonNegativeInt(Value(folder, "ChildFolderCount")) ?? 0))
            .ToArray();
        return Page(root, folders);
    }

    public static PagedResult<MessageSummary> MessagesInFolder(EwsResponse response)
    {
        var root = Required(response.Message, Messages + "RootFolder");
        var messages = PageEntries(root, "Items")
            .Where(IsMessage)
            .Select(Summary)
            .ToArray();
        return Page(root, messages);
    }

    public static MessageDetail Message(EwsResponse response, BodyFormat format)
    {
        var item = Required(response.Message, Messages + "Items").Elements().FirstOrDefault(IsMessage)
            ?? throw new ExchangeException(ExchangeFailure.NotFound);
        return ReadMessage(item, format);
    }

    internal static MessageDetail ReadMessage(XElement item, BodyFormat format)
    {
        var attachments = item.Element(Types + "Attachments")?.Elements().Select(attachment =>
            new AttachmentInfo(
                Id(Required(attachment, Types + "AttachmentId")),
                Value(attachment, "Name") ?? string.Empty,
                Value(attachment, "ContentType"),
                NonNegativeInt(Value(attachment, "Size")))).ToArray() ?? [];
        var body = format == BodyFormat.Unique ? Value(item, "UniqueBody") : Value(item, "Body");
        return new MessageDetail(Summary(item), Recipients(item, "ToRecipients"),
            Recipients(item, "CcRecipients"), Recipients(item, "BccRecipients"),
            body ?? string.Empty, item.Name == Types + "MeetingRequest"
                || Value(item, "ItemClass") == "IPM.Schedule.Meeting.Request", attachments, IsTrue(Value(item, "IsDraft")));
    }

    public static IReadOnlyList<EventSummary> Calendar(EwsResponse response)
    {
        var root = Required(response.Message, Messages + "RootFolder");
        return PageEntries(root, "Items").Where(item => item.Name == Types + "CalendarItem").Select(ReadEventSummary).ToArray();
    }

    internal static EventSummary ReadEventSummary(XElement item)
    {
        var id = Required(item, Types + "ItemId");
        return new EventSummary(Id(id), (string?)id.Attribute("ChangeKey"),
                Value(item, "Subject") ?? string.Empty, Timestamp(item, "Start"), Timestamp(item, "End"),
                IsTrue(Value(item, "IsAllDayEvent")), Value(item, "Location"),
                Address(item.Element(Types + "Organizer")?.Element(Types + "Mailbox")),
                Value(item, "MyResponseType"), IsTrue(Value(item, "IsRecurring"))
                    || Value(item, "CalendarItemType") is "Occurrence" or "Exception" or "RecurringMaster",
                IsTrue(Value(item, "IsOnlineMeeting")), CountAttendees(item), Value(item, "LegacyFreeBusyStatus"));
    }

    public static IReadOnlyList<DirectoryEntry> Directory(EwsResponse response, int limit)
    {
        if ((string?)response.Message.Element(Messages + "ResponseCode") == "ErrorNameResolutionNoResults")
        {
            return [];
        }

        var entries = Required(response.Message, Messages + "ResolutionSet").Elements(Types + "Resolution");
        var result = new List<DirectoryEntry>();
        foreach (var entry in entries)
        {
            var address = Address(entry.Element(Types + "Mailbox"));
            var contact = entry.Element(Types + "Contact");
            if (address is not { Email: { Length: > 0 } } || address.RoutingType is not (null or "SMTP"))
            {
                continue;
            }

            var phone = contact?.Element(Types + "PhoneNumbers")?.Elements(Types + "Entry")
                .FirstOrDefault(number => (string?)number.Attribute("Key") == "BusinessPhone")?.Value;
            result.Add(new DirectoryEntry(address, ContactValue(contact, "JobTitle"),
                ContactValue(contact, "Department"), phone, ContactValue(contact, "Alias")));
            if (result.Count == limit)
            {
                break;
            }
        }

        return result;
    }

    private static MessageSummary Summary(XElement item)
    {
        var id = Required(item, Types + "ItemId");
        var sender = Address(item.Element(Types + "From")?.Element(Types + "Mailbox"));
        var senderSmtp = item.Elements(Types + "ExtendedProperty").FirstOrDefault(property =>
            string.Equals((string?)property.Element(Types + "ExtendedFieldURI")?.Attribute("PropertyTag"),
                ReadRequests.SenderSmtpTag, StringComparison.OrdinalIgnoreCase));
        if (Value(senderSmtp, "Value") is { Length: > 0 } smtp)
        {
            sender = new MailboxAddress(sender?.Name ?? string.Empty, smtp, "SMTP");
        }

        var importance = Enum.TryParse<MessageImportance>(Value(item, "Importance"), true, out var level)
            && Enum.IsDefined(level) ? level : MessageImportance.Normal;
        return new MessageSummary(Id(id), (string?)id.Attribute("ChangeKey"),
            (string?)item.Element(Types + "ConversationId")?.Attribute("Id"),
            sender, Value(item, "Subject") ?? string.Empty, Value(item, "Preview") ?? string.Empty,
            Timestamp(Value(item, "DateTimeReceived") ?? Value(item, "DateTimeSent") ?? Value(item, "DateTimeCreated")),
            IsTrue(Value(item, "IsRead")),
            IsTrue(Value(item, "HasAttachments")), importance);
    }

    private static bool IsMessage(XElement item) => item.Name.Namespace == Types
        && item.Name.LocalName is "Message" or "MeetingRequest" or "MeetingMessage" or "MeetingCancellation"
            or "MeetingResponse";

    private static MailboxAddress[] Recipients(XElement item, string name) =>
        item.Element(Types + name)?.Elements(Types + "Mailbox").Select(mailbox =>
            new MailboxAddress(Value(mailbox, "Name") ?? string.Empty, Value(mailbox, "EmailAddress"),
                Value(mailbox, "RoutingType"))).ToArray() ?? [];

    private static MailboxAddress? Address(XElement? mailbox) => mailbox is null ? null :
        new MailboxAddress(Value(mailbox, "Name") ?? string.Empty, Value(mailbox, "EmailAddress"),
            Value(mailbox, "RoutingType"));

    private static int? CountAttendees(XElement item)
    {
        if (Value(item, "IsMeeting") is "false" or "0")
        {
            return 0;
        }

        var required = item.Element(Types + "RequiredAttendees");
        var optional = item.Element(Types + "OptionalAttendees");
        return required is null && optional is null
            ? null
            : (required?.Elements(Types + "Attendee").Count() ?? 0)
                + (optional?.Elements(Types + "Attendee").Count() ?? 0);
    }

    private static PagedResult<T> Page<T>(XElement root, IReadOnlyList<T> items)
    {
        var total = NonNegativeInt((string?)root.Attribute("TotalItemsInView"))
            ?? throw new ExchangeException(ExchangeFailure.Unexpected);
        var includesLast = (string?)root.Attribute("IncludesLastItemInRange");
        int? next = includesLast switch
        {
            "true" or "1" => null,
            "false" or "0" => NonNegativeInt((string?)root.Attribute("IndexedPagingOffset"))
                ?? throw new ExchangeException(ExchangeFailure.Unexpected),
            _ => throw new ExchangeException(ExchangeFailure.Unexpected)
        };
        return new PagedResult<T>(items, next, total);
    }

    private static IEnumerable<XElement> PageEntries(XElement root, string field)
    {
        if (root.Element(Types + field) is { } container)
        {
            return container.Elements();
        }

        return (string?)root.Attribute("TotalItemsInView") == "0"
            ? []
            : throw new ExchangeException(ExchangeFailure.Unexpected);
    }

    private static XElement Required(XElement parent, XName name) => parent.Element(name)
        ?? throw new ExchangeException(ExchangeFailure.Unexpected);

    private static string Id(XElement item) => (string?)item.Attribute("Id") is { Length: > 0 } id ? id
        : throw new ExchangeException(ExchangeFailure.Unexpected);

    private static string? Value(XElement? item, string name) => (string?)item?.Element(Types + name);

    private static string? ContactValue(XElement? contact, string name) =>
        Value(contact, name) is { Length: > 0 } value ? value : null;

    private static DateTimeOffset Timestamp(XElement item, string field) => Timestamp(Value(item, field));

    private static DateTimeOffset Timestamp(string? value)
    {
        if (value is { Length: >= 20 } && (value.EndsWith('Z') || value[^6] is '+' or '-')
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        throw new ExchangeException(ExchangeFailure.Unexpected);
    }

    private static int? NonNegativeInt(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static bool IsTrue(string? value) => value is "true" or "1";

    private static bool IsSchemaName(string? value) => value is { Length: > 8 and <= 32 }
        && value.StartsWith("Exchange", StringComparison.Ordinal)
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
}
