using LocalExchange.MailMcp.Application.Exchange;

namespace LocalExchange.MailMcp.Application.Abstractions;

public sealed record ItemVersion(string Id, string? ChangeKey);

public sealed record DraftRequest(string[] To, string[] Cc, string[] Bcc, string Subject, string Html, string Importance,
    string? SourceId = null, string? SourceChangeKey = null, string? Action = null);

public interface IExchangeMailWriter
{
    Task<ItemVersion> CreateDraftAsync(EwsCredential credential, DraftRequest draft, CancellationToken cancellationToken);
    Task SendDraftAsync(EwsCredential credential, ItemVersion draft, CancellationToken cancellationToken);
    Task<string> MoveAsync(EwsCredential credential, string id, FolderReference destination, CancellationToken cancellationToken);
    Task DeleteAsync(EwsCredential credential, string id, CancellationToken cancellationToken);
}
