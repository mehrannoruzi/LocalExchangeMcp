namespace LocalExchange.MailMcp.Application.Exchange;

public sealed record MailboxInfo(string DisplayName, string Email, ServerVersionInfo ServerVersion);

public sealed record ServerVersionInfo(string? Schema, Version? Build);

public sealed record FolderInfo(string Id, string? ParentId, string Name, int Total, int Unread, int Children);

public sealed record MessageQuery(
    FolderReference Folder,
    int Limit,
    int Offset = 0,
    bool UnreadOnly = false,
    string? From = null,
    DateTimeOffset? Since = null,
    DateTimeOffset? Until = null,
    bool? HasAttachments = null,
    MessageImportance? Importance = null,
    string? SearchText = null,
    string? To = null,
    string? ConversationId = null);

public sealed record FolderReference(string Id, bool IsDistinguished)
{
    public static FolderReference Inbox { get; } = new("inbox", true);
}

public enum MessageImportance
{
    Low,
    Normal,
    High
}

public enum BodyFormat
{
    Text,
    Html,
    Unique
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int? NextOffset, int TotalInView);

public sealed record MailboxAddress(string Name, string? Email, string? RoutingType);

public sealed record MessageSummary(
    string Id,
    string? ChangeKey,
    string? ConversationId,
    MailboxAddress? From,
    string Subject,
    string Preview,
    DateTimeOffset Received,
    bool IsRead,
    bool HasAttachments,
    MessageImportance Importance);

public sealed record MessageDetail(
    MessageSummary Summary,
    IReadOnlyList<MailboxAddress> To,
    IReadOnlyList<MailboxAddress> Cc,
    IReadOnlyList<MailboxAddress> Bcc,
    string BodyHtml,
    bool IsMeetingRequest,
    IReadOnlyList<AttachmentInfo> Attachments,
    bool IsDraft = false);

public sealed record AttachmentInfo(string Id, string Name, string? ContentType, long? SizeBytes);

public sealed record AttachmentData(string Name, string? ContentType, long SizeBytes, byte[]? Bytes);

public sealed record EventAttendee(MailboxAddress Address, string Type, string Response);

public sealed record EventDetail(EventSummary Summary, IReadOnlyList<EventAttendee> Attendees,
    string Body, string? OnlineMeetingUrl, string? Recurrence, int? ReminderMinutes)
{
    public string? ExchangeType { get; init; }
}

public sealed record EventSummary(
    string Id,
    string? ChangeKey,
    string Subject,
    DateTimeOffset Start,
    DateTimeOffset End,
    bool IsAllDay,
    string? Location,
    MailboxAddress? Organizer,
    string? MyResponse,
    bool IsRecurring,
    bool IsOnline,
    int? AttendeesCount,
    string? ShowAs);

public sealed record DirectoryEntry(
    MailboxAddress Address, string? Title, string? Department, string? Phone, string? Alias = null);
