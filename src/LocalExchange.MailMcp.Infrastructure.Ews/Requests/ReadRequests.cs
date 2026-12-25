using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Exchange;
using static LocalExchange.MailMcp.Infrastructure.Ews.EwsXml;

namespace LocalExchange.MailMcp.Infrastructure.Ews.Requests;

internal static class ReadRequests
{
    internal const string SenderNameTag = "0x0042";
    internal const string SenderSmtpTag = "0x5D02";

    private static readonly string[] SummaryFields =
    [
        "item:Subject", "message:From", "item:DateTimeReceived", "item:DateTimeSent", "item:DateTimeCreated", "message:IsRead",
        "item:HasAttachments", "item:Importance", "item:ConversationId"
    ];

    public static XElement MailboxRoot() =>
        new(Messages + "GetFolder",
            new XElement(Messages + "FolderShape", new XElement(Types + "BaseShape", "IdOnly")),
            new XElement(Messages + "FolderIds", DistinguishedFolder("msgfolderroot")));

    public static XElement Folders(int offset, int limit) =>
        new(Messages + "FindFolder",
            new XAttribute("Traversal", "Deep"),
            Shape("FolderShape", ["folder:ParentFolderId", "folder:DisplayName", "folder:TotalCount",
                "folder:UnreadCount", "folder:ChildFolderCount", "folder:FolderClass"]),
            IndexedView("IndexedPageFolderView", offset, limit),
            new XElement(Messages + "ParentFolderIds", DistinguishedFolder("msgfolderroot")));

    public static XElement MessagesInFolder(MessageQuery query, bool includePreview)
    {
        var searchable = !string.IsNullOrWhiteSpace(query.SearchText) || !string.IsNullOrWhiteSpace(query.To);
        var fields = includePreview ? [.. SummaryFields, "item:Preview"] : SummaryFields;
        var folder = query.Folder.IsDistinguished
            ? DistinguishedFolder(query.Folder.Id)
            : new XElement(Types + "FolderId", new XAttribute("Id", query.Folder.Id));

        return new(Messages + "FindItem",
            new XAttribute("Traversal", "Shallow"),
            Shape("ItemShape", fields, extended: [StringProperty(SenderSmtpTag)]),
            IndexedView("IndexedPageItemView", query.Offset, query.Limit),
            searchable ? null : Restriction(query),
            new XElement(Messages + "SortOrder",
                new XElement(Types + "FieldOrder", new XAttribute("Order", "Descending"), Field("item:DateTimeReceived"))),
            new XElement(Messages + "ParentFolderIds", folder),
            searchable ? new XElement(Messages + "QueryString", Search(query)) : null);
    }

    public static XElement Message(string itemId, BodyFormat format)
    {
        string[] fields = [.. SummaryFields, "item:ItemClass", "item:Body", "item:Attachments", "item:IsDraft",
            "message:ToRecipients", "message:CcRecipients", "message:BccRecipients"];
        if (format == BodyFormat.Unique)
        {
            fields = [.. fields, "item:UniqueBody"];
        }

        return new(Messages + "GetItem",
            Shape("ItemShape", fields, "HTML", [StringProperty(SenderSmtpTag)]),
            new XElement(Messages + "ItemIds", new XElement(Types + "ItemId", new XAttribute("Id", itemId))));
    }

    public static XElement Calendar(DateTimeOffset start, DateTimeOffset end, int max) =>
        new(Messages + "FindItem",
            new XAttribute("Traversal", "Shallow"),
            Shape("ItemShape", ["item:Subject", "calendar:Start", "calendar:End", "calendar:IsAllDayEvent",
                "calendar:Location", "calendar:Organizer", "calendar:MyResponseType", "calendar:IsRecurring",
                "calendar:CalendarItemType", "calendar:IsOnlineMeeting", "calendar:IsMeeting", "calendar:LegacyFreeBusyStatus"]),
            new XElement(Messages + "CalendarView", new XAttribute("StartDate", Utc(start)),
                new XAttribute("EndDate", Utc(end)), new XAttribute("MaxEntriesReturned", max)),
            new XElement(Messages + "ParentFolderIds", DistinguishedFolder("calendar")));

    public static XElement ResolveNames(string query) =>
        new(Messages + "ResolveNames",
            new XAttribute("ReturnFullContactData", true),
            new XAttribute("SearchScope", "ActiveDirectory"),
            new XAttribute("ContactDataShape", "AllProperties"),
            new XElement(Messages + "UnresolvedEntry", query));

    private static XElement Shape(
        string name, IEnumerable<string> fields, string? bodyType = null, IEnumerable<XElement>? extended = null) =>
        new(Messages + name,
            new XElement(Types + "BaseShape", "IdOnly"),
            bodyType is null ? null : new XElement(Types + "BodyType", bodyType),
            new XElement(Types + "AdditionalProperties", fields.Select(Field), extended));

    private static XElement Field(string uri) => new(Types + "FieldURI", new XAttribute("FieldURI", uri));

    private static XElement StringProperty(string tag) =>
        new(Types + "ExtendedFieldURI", new XAttribute("PropertyTag", tag), new XAttribute("PropertyType", "String"));

    private static XElement DistinguishedFolder(string id) =>
        new(Types + "DistinguishedFolderId", new XAttribute("Id", id));

    private static XElement IndexedView(string name, int offset, int limit) =>
        new(Messages + name,
            new XAttribute("MaxEntriesReturned", limit),
            new XAttribute("Offset", offset),
            new XAttribute("BasePoint", "Beginning"));

    private static XElement? Restriction(MessageQuery query)
    {
        var criteria = new List<XElement>();
        if (query.ConversationId is { } conversationId)
        {
            criteria.Add(Comparison("IsEqualTo", "item:ConversationId", conversationId));
        }
        if (query.UnreadOnly)
        {
            criteria.Add(Comparison("IsEqualTo", "message:IsRead", "false"));
        }

        if (!string.IsNullOrWhiteSpace(query.From))
        {
            criteria.Add(new XElement(Types + "Or",
                Contains(SenderNameTag, query.From), Contains(SenderSmtpTag, query.From)));
        }

        if (query.Since is { } since)
        {
            criteria.Add(Comparison("IsGreaterThanOrEqualTo", "item:DateTimeReceived", Utc(since)));
        }

        if (query.Until is { } until)
        {
            criteria.Add(Comparison("IsLessThanOrEqualTo", "item:DateTimeReceived", Utc(until)));
        }

        if (query.HasAttachments is { } hasAttachments)
        {
            criteria.Add(Comparison("IsEqualTo", "item:HasAttachments", XmlConvert.ToString(hasAttachments)));
        }

        if (query.Importance is { } importance)
        {
            criteria.Add(Comparison("IsEqualTo", "item:Importance", importance.ToString()));
        }

        return criteria.Count switch
        {
            0 => null,
            1 => new XElement(Messages + "Restriction", criteria[0]),
            _ => new XElement(Messages + "Restriction", new XElement(Types + "And", criteria))
        };
    }

    private static XElement Contains(string propertyTag, string value) =>
        new(Types + "Contains", new XAttribute("ContainmentMode", "Substring"),
            new XAttribute("ContainmentComparison", "IgnoreCase"), StringProperty(propertyTag), Constant(value));

    private static XElement Comparison(string comparison, string field, string value) =>
        new(Types + comparison, Field(field), new XElement(Types + "FieldURIOrConstant", Constant(value)));

    private static XElement Constant(string value) => new(Types + "Constant", new XAttribute("Value", value));

    private static string Search(MessageQuery query)
    {
        var clauses = new List<string>();
        if (query.SearchText is { } searchText)
        {
            var segments = searchText.Split('"');
            if (segments.Length % 2 == 0)
            {
                throw new ExchangeException(ExchangeFailure.Validation);
            }

            for (var i = 0; i < segments.Length; i++)
            {
                if (i % 2 == 0)
                {
                    clauses.AddRange(segments[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Literal));
                }
                else if (!string.IsNullOrWhiteSpace(segments[i]))
                {
                    clauses.Add(Literal(segments[i]));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(query.From))
        {
            clauses.Add($"from:{Literal(query.From)}");
        }

        if (!string.IsNullOrWhiteSpace(query.To))
        {
            clauses.Add($"to:{Literal(query.To)}");
        }

        if (query.Since is { } since)
        {
            clauses.Add($"received:>={AqsDate(since)}");
        }

        if (query.Until is { } until)
        {
            clauses.Add($"received:<={AqsDate(until)}");
        }

        if (query.HasAttachments is { } hasAttachments)
        {
            clauses.Add($"hasattachment:{XmlConvert.ToString(hasAttachments)}");
        }

        if (query.Importance is { } importance)
        {
            clauses.Add($"importance:{importance.ToString().ToLowerInvariant()}");
        }

        if (query.UnreadOnly)
        {
            clauses.Add("isread:false");
        }

        return string.Join(" AND ", clauses);
    }

    private static string Literal(string value)
    {
        if (value.Contains('"', StringComparison.Ordinal) || value.Contains('\\', StringComparison.Ordinal)
            || value.Any(char.IsControl))
        {
            throw new ExchangeException(ExchangeFailure.Validation);
        }

        return $"\"{value}\"";
    }

    private static string AqsDate(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Utc(DateTimeOffset value) => XmlConvert.ToString(value.UtcDateTime, XmlDateTimeSerializationMode.Utc);
}
