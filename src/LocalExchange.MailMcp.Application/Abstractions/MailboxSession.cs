using LocalExchange.MailMcp.Application.Exchange;

namespace LocalExchange.MailMcp.Application.Abstractions;

public sealed record MailboxSession(EwsCredential Credential, string ClientId, IReadOnlySet<string> Scopes, TimeZoneInfo TimeZone)
{
    public Guid UserId => Credential.UserId;
}

public interface IMailboxSessionSource
{
    ValueTask<MailboxSession> GetAsync(CancellationToken cancellationToken);
}

public interface IIdShortener
{
    ValueTask<string> GetOrCreateAsync(Guid userId, string prefix, string fullId, CancellationToken cancellationToken);
    ValueTask<string?> ResolveAsync(Guid userId, string shortId, CancellationToken cancellationToken);
}
