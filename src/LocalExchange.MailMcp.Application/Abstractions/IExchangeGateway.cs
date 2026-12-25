using LocalExchange.MailMcp.Application.Exchange;

namespace LocalExchange.MailMcp.Application.Abstractions;

public interface IExchangeGateway
{
    Task<MailboxInfo> GetMailboxInfoAsync(EwsCredential credential, CancellationToken cancellationToken);
    Task<IReadOnlyList<FolderInfo>> ListFoldersAsync(EwsCredential credential, CancellationToken cancellationToken);
    Task<PagedResult<MessageSummary>> FindMessagesAsync(
        EwsCredential credential, MessageQuery query, CancellationToken cancellationToken);
    Task<MessageDetail> GetMessageAsync(
        EwsCredential credential, string itemId, BodyFormat format, CancellationToken cancellationToken);
    Task<IReadOnlyList<EventSummary>> GetCalendarViewAsync(
        EwsCredential credential, DateTimeOffset start, DateTimeOffset endTime, int max, CancellationToken cancellationToken);
    Task<IReadOnlyList<DirectoryEntry>> ResolveNamesAsync(
        EwsCredential credential, string query, CancellationToken cancellationToken);
    Task<IReadOnlyList<MessageDetail>> GetConversationAsync(
        EwsCredential credential, string conversationId, int limit, CancellationToken cancellationToken);
    Task<AttachmentData> GetAttachmentAsync(
        EwsCredential credential, string attachmentId, int maxBytes, CancellationToken cancellationToken);
    Task<EventDetail> GetEventAsync(EwsCredential credential, string id, bool invitation, CancellationToken cancellationToken);
    Task SetReadStateAsync(EwsCredential credential, string id, string? changeKey, bool isRead, CancellationToken cancellationToken);
}
