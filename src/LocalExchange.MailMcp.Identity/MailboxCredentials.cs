using System.Security.Cryptography;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace LocalExchange.MailMcp.Identity;

public sealed class MailboxCredentials(MailMcpDbContext db, IDataProtectionProvider provider,
    IExchangeGateway exchange, TimeProvider clock, IOpenIddictTokenManager tokens)
{
    private readonly IDataProtector _protector = provider.CreateProtector("LocalExchange.MailMcp.Credential.v1");

    public async Task<MailboxUser> LoginAsync(string principal, string password, CancellationToken token)
    {
        var user = await db.MailboxUsers.SingleOrDefaultAsync(row => row.Username == principal, token).ConfigureAwait(false);
        var id = user?.Id ?? Guid.NewGuid();
        var trial = new EwsCredential(id, Guid.NewGuid(), principal, password);
        await exchange.GetMailboxInfoAsync(trial, token).ConfigureAwait(false);
        if (user is null)
        {
            user = new MailboxUser { Id = id, Username = principal };
            db.MailboxUsers.Add(user);
        }
        if (!user.Valid || !string.Equals(_protector.Unprotect(user.PasswordCiphertext), password, StringComparison.Ordinal))
        {
            user.PasswordCiphertext = _protector.Protect(password);
            user.Revision = trial.Version;
        }
        user.Valid = true;
        user.LastLoginAt = clock.GetUtcNow();
        await db.SaveChangesAsync(token).ConfigureAwait(false);
        return user;
    }

    public async Task<EwsCredential> GetAsync(Guid userId, CancellationToken token)
    {
        var user = await db.MailboxUsers.AsNoTracking().SingleOrDefaultAsync(row => row.Id == userId, token).ConfigureAwait(false);
        if (user is not { Valid: true })
        {
            throw new ExchangeException(ExchangeFailure.AuthExpired);
        }
        try
        {
            return new EwsCredential(user.Id, user.Revision, user.Username, _protector.Unprotect(user.PasswordCiphertext));
        }
        catch (CryptographicException)
        {
            throw new ExchangeException(ExchangeFailure.AuthExpired);
        }
    }

    public async Task InvalidateAsync(Guid userId, Guid revision, CancellationToken token)
    {
        var user = await db.MailboxUsers.SingleOrDefaultAsync(row => row.Id == userId, token).ConfigureAwait(false);
        if (user is null || user.Revision != revision)
        {
            return;
        }
        user.Valid = false;
        user.Revision = Guid.NewGuid();
        user.PasswordCiphertext = "";
        await db.SaveChangesAsync(token).ConfigureAwait(false);
        await RevokeTokensAsync(userId, null, token).ConfigureAwait(false);
    }

    public async Task RevokeTokensAsync(Guid userId, string? clientId, CancellationToken token)
    {
        await foreach (var record in tokens.FindBySubjectAsync(userId.ToString("N"), token).ConfigureAwait(false))
        {
            if (clientId is null || string.Equals(await tokens.GetApplicationIdAsync(record, token).ConfigureAwait(false),
                clientId, StringComparison.Ordinal))
            {
                await tokens.TryRevokeAsync(record, token).ConfigureAwait(false);
            }
        }
    }
}

internal sealed class OAuthMailboxSession(IHttpContextAccessor accessor, MailboxCredentials credentials, IConfiguration configuration)
    : IMailboxSessionSource
{
    public async ValueTask<MailboxSession> GetAsync(CancellationToken cancellationToken)
    {
        var context = accessor.HttpContext ?? throw new ExchangeException(ExchangeFailure.AuthExpired);
        var authentication = await context.AuthenticateAsync(OpenIddictSetup.ValidationScheme).ConfigureAwait(false);
        var principal = authentication.Principal;
        if (!Guid.TryParseExact(principal?.GetClaim(Claims.Subject), "N", out var id))
        {
            throw new ExchangeException(ExchangeFailure.AuthExpired);
        }
        var credential = await credentials.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (credential.Version.ToString("N") != principal!.GetClaim("mailmcp_revision"))
        {
            throw new ExchangeException(ExchangeFailure.AuthExpired);
        }
        return new MailboxSession(credential, principal!.GetClaim("mailmcp_client") ?? "",
            principal.GetScopes().ToHashSet(StringComparer.Ordinal),
            TimeZoneInfo.FindSystemTimeZoneById(configuration["Defaults:TimeZone"]!));
    }
}
