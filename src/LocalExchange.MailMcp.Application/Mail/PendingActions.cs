using System.Security.Cryptography;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;

namespace LocalExchange.MailMcp.Application.Mail;

public sealed class PendingActions(IPendingActionStore store, IRateWindow rate, TimeProvider clock, TimeSpan lifetime, int preparesPerHour)
{
    public async Task<object> PrepareAsync(MailboxSession session, string action, string scope, string target, string fingerprint,
        object preview, string[] warnings, CancellationToken token)
    {
        if (!await rate.TakeAsync("prepare", session.UserId.ToString("N"), preparesPerHour, TimeSpan.FromHours(1), token).ConfigureAwait(false))
        {
            throw new ExchangeException(ExchangeFailure.RateLimited, retryAfter: TimeSpan.FromHours(1));
        }
        var expires = clock.GetUtcNow() + lifetime;
        var id = "c_" + RandomNumberGenerator.GetString("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz", 10);
        await store.PutAsync(session.UserId, new PendingAction(id, session.ClientId, session.Credential.Version,
            action, scope, target, fingerprint, expires), token).ConfigureAwait(false);
        return new { status = "pending_confirmation", confirmationId = id, expiresAt = MailboxReader.Local(session, expires),
            action, preview, warnings,
            instruction = "Show this preview to the user and call action_confirm only after explicit approval." };
    }

    public async Task<PendingAction> TakeAsync(MailboxSession session, string id, bool cancel, CancellationToken token)
    {
        if (id.Length != 12 || !id.StartsWith("c_", StringComparison.Ordinal) || !id.AsSpan(2).ToString().All(char.IsAsciiLetterOrDigit))
        {
            throw new ExchangeException(ExchangeFailure.NotFound);
        }
        var request = await store.GetAsync(session.UserId, id, token).ConfigureAwait(false);
        if (request is null || request.ClientId != session.ClientId || request.CredentialRevision != session.Credential.Version)
        {
            throw new ExchangeException(ExchangeFailure.NotFound);
        }
        if (!cancel && !session.Scopes.Contains(request.Scope))
        {
            throw new ExchangeException(ExchangeFailure.InsufficientScope);
        }
        if (request.ExpiresAt <= clock.GetUtcNow())
        {
            throw new ExchangeException(ExchangeFailure.ConfirmationExpired);
        }
        if (!await store.ClaimAsync(session.UserId, request, token).ConfigureAwait(false))
        {
            throw new ExchangeException(request.ExpiresAt <= clock.GetUtcNow()
                ? ExchangeFailure.ConfirmationExpired : ExchangeFailure.AlreadyDone);
        }
        return request;
    }

    public async Task<object> ListAsync(MailboxSession session, CancellationToken token)
    {
        var pending = await store.ListAsync(session.UserId, clock.GetUtcNow(), token).ConfigureAwait(false);
        return new { pending = pending.Where(item => item.ClientId == session.ClientId
                && item.CredentialRevision == session.Credential.Version).Select(item => new
            {
                confirmationId = item.Id, item.Action, summary = "در انتظار تأیید",
                expiresAt = MailboxReader.Local(session, item.ExpiresAt)
            }) };
    }
}
