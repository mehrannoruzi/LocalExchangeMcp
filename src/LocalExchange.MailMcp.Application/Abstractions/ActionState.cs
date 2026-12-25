namespace LocalExchange.MailMcp.Application.Abstractions;

public sealed record PendingAction(string Id, string ClientId, Guid CredentialRevision, string Action, string Scope,
    string Target, string Fingerprint, DateTimeOffset ExpiresAt);

public interface IPendingActionStore
{
    Task PutAsync(Guid user, PendingAction action, CancellationToken cancellationToken);
    Task<PendingAction?> GetAsync(Guid user, string id, CancellationToken cancellationToken);
    Task<bool> ClaimAsync(Guid user, PendingAction action, CancellationToken cancellationToken);
    Task<IReadOnlyList<PendingAction>> ListAsync(Guid user, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IRateWindow
{
    Task<bool> TakeAsync(string bucket, string identity, int limit, TimeSpan window, CancellationToken cancellationToken);
}
