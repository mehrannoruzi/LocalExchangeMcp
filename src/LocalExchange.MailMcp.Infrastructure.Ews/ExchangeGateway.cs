using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Infrastructure.Ews.Parsers;
using LocalExchange.MailMcp.Infrastructure.Ews.Requests;
using Microsoft.Extensions.Options;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal sealed partial class ExchangeGateway(EwsSoapClient soap, IOptions<EwsOptions> options) : IExchangeGateway
{
    public async Task<MailboxInfo> GetMailboxInfoAsync(EwsCredential credential, CancellationToken cancellationToken)
    {
        var root = await soap.ReadAsync(credential, ReadRequests.MailboxRoot(), cancellationToken).ConfigureAwait(false);
        var username = credential.Username[(credential.Username.LastIndexOf('\\') + 1)..];
        var resolutions = await ResolveNamesAsync(credential, username, cancellationToken).ConfigureAwait(false);
        var qualified = username.Contains('@', StringComparison.Ordinal);
        var matching = resolutions
            .Where(entry => MatchesAccount(entry, username, qualified))
            .Take(2)
            .ToArray();
        if (matching.Length != 1)
        {
            throw new ExchangeException(ExchangeFailure.NotFound);
        }

        var mailbox = matching[0].Address;
        return new MailboxInfo(mailbox.Name, mailbox.Email!, ReadResponses.ServerVersion(root));
    }

    public async Task<IReadOnlyList<FolderInfo>> ListFoldersAsync(EwsCredential credential, CancellationToken cancellationToken)
    {
        var folders = new List<FolderInfo>();
        var offset = 0;
        for (var page = 0; page < options.Value.MaxFolderPages; page++)
        {
            var response = await soap.ReadAsync(credential, ReadRequests.Folders(offset, options.Value.FolderPageSize),
                cancellationToken).ConfigureAwait(false);
            var parsed = ReadResponses.Folders(response);
            folders.AddRange(parsed.Items);
            if (parsed.NextOffset is not { } nextOffset)
            {
                return folders;
            }

            if (nextOffset <= offset)
            {
                break;
            }

            offset = nextOffset;
        }

        throw new ExchangeException(ExchangeFailure.Unexpected);
    }

    public async Task<PagedResult<MessageSummary>> FindMessagesAsync(
        EwsCredential credential, MessageQuery query, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Limit);
        EwsResponse response;
        try
        {
            response = await soap.ReadAsync(credential, ReadRequests.MessagesInFolder(query, includePreview: true),
                cancellationToken).ConfigureAwait(false);
        }
        catch (ExchangeException error) when (error.ServerCode == "ErrorInvalidPropertyRequest")
        {
            response = await soap.ReadAsync(credential, ReadRequests.MessagesInFolder(query, includePreview: false),
                cancellationToken).ConfigureAwait(false);
        }

        var page = ReadResponses.MessagesInFolder(response);
        if (page.NextOffset <= query.Offset)
        {
            throw new ExchangeException(ExchangeFailure.Unexpected);
        }

        return page;
    }

    public async Task<MessageDetail> GetMessageAsync(
        EwsCredential credential, string itemId, BodyFormat format, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemId);
        var response = await soap.ReadAsync(credential, ReadRequests.Message(itemId, format), cancellationToken)
            .ConfigureAwait(false);
        return ReadResponses.Message(response, format);
    }

    public async Task<IReadOnlyList<EventSummary>> GetCalendarViewAsync(
        EwsCredential credential, DateTimeOffset start, DateTimeOffset endTime, int max, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(endTime, start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        var response = await soap.ReadAsync(credential, ReadRequests.Calendar(start, endTime, max), cancellationToken)
            .ConfigureAwait(false);
        return ReadResponses.Calendar(response);
    }

    public async Task<IReadOnlyList<DirectoryEntry>> ResolveNamesAsync(
        EwsCredential credential, string query, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var response = await soap.ReadAsync(credential, ReadRequests.ResolveNames(query), cancellationToken)
            .ConfigureAwait(false);
        return ReadResponses.Directory(response, options.Value.DirectoryResultLimit);
    }

    private static bool MatchesAccount(DirectoryEntry entry, string username, bool qualified)
    {
        var address = entry.Address.Email!;
        if (qualified)
        {
            return address.Equals(username, StringComparison.OrdinalIgnoreCase);
        }

        if (entry.Alias is not null)
        {
            return entry.Alias.Equals(username, StringComparison.OrdinalIgnoreCase);
        }

        var separator = address.IndexOf('@', StringComparison.Ordinal);
        return separator > 0 && address.AsSpan(0, separator).Equals(username, StringComparison.OrdinalIgnoreCase);
    }
}
