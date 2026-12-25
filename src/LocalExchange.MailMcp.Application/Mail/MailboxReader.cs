using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Content;
using LocalExchange.MailMcp.Application.Exchange;

namespace LocalExchange.MailMcp.Application.Mail;

public sealed class MailboxReader(IExchangeGateway gateway, IIdShortener ids, TimeProvider clock)
{
    private static readonly string[] WellKnown = ["inbox", "sentitems", "drafts", "deleteditems", "junkemail", "archive"];

    public async Task<object> AccountAsync(MailboxSession session, CancellationToken token)
    {
        var mailbox = await gateway.GetMailboxInfoAsync(session.Credential, token).ConfigureAwait(false);
        var now = Local(session, clock.GetUtcNow());
        var version = (mailbox.ServerVersion.Build?.Major, mailbox.ServerVersion.Build?.Minor) switch
        {
            (15, 0) => "Exchange2013", (15, 1) => "Exchange2016", (15, 2) => "Exchange2019",
            _ => mailbox.ServerVersion.Schema
        };
        return new { mailbox.DisplayName, mailbox.Email, timeZone = session.TimeZone.Id, nowLocal = now,
            nowJalali = PersianDate.Format(now), workWeek = new[] { "Sat", "Sun", "Mon", "Tue", "Wed" },
            grantedScopes = session.Scopes.Order(StringComparer.Ordinal), serverVersion = version };
    }

    public async Task<object> FoldersAsync(MailboxSession session, bool includeEmpty, CancellationToken token)
    {
        var folders = await gateway.ListFoldersAsync(session.Credential, token).ConfigureAwait(false);
        var byId = folders.ToDictionary(folder => folder.Id, StringComparer.Ordinal);
        var result = new List<object>();
        foreach (var folder in folders.Where(folder => includeEmpty || folder.Total > 0))
        {
            var known = folder.ParentId is null || !byId.ContainsKey(folder.ParentId)
                ? WellKnown.FirstOrDefault(key => key.Equals(folder.Name.Replace(" ", "", StringComparison.Ordinal),
                    StringComparison.OrdinalIgnoreCase)) : null;
            var id = known is null ? await ShortAsync(session, "f", folder.Id, token).ConfigureAwait(false) : "f_" + known;
            var path = new List<string> { folder.Name };
            var seen = new HashSet<string>(StringComparer.Ordinal) { folder.Id };
            var parentId = folder.ParentId;
            while (parentId is not null && seen.Add(parentId) && byId.TryGetValue(parentId, out var parent))
            {
                path.Add(parent.Name);
                parentId = parent.ParentId;
            }
            path.Reverse();
            result.Add(new { id, name = folder.Name, displayName = folder.Name, path = string.Join('/', path),
                folder.Total, folder.Unread, wellKnown = known });
        }
        return new { folders = result };
    }

    public async Task<object> ListAsync(MailboxSession session, string folder, MessageQuery query, string? cursor,
        bool search, CancellationToken token)
    {
        var folders = search && folder == "all"
            ? await gateway.ListFoldersAsync(session.Credential, token).ConfigureAwait(false) : null;
        var folderRef = folders is null ? await FolderAsync(session, folder, token).ConfigureAwait(false) : query.Folder;
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { folder, query, search })));
        var offset = 0;
        if (cursor is not null)
        {
            var state = await ids.ResolveAsync(session.UserId, cursor, token).ConfigureAwait(false);
            if (state is null || !state.StartsWith(fingerprint + ":", StringComparison.Ordinal)
                || !int.TryParse(state.AsSpan(fingerprint.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out offset))
            {
                throw new ExchangeException(ExchangeFailure.Validation);
            }
        }
        var found = new List<(MessageSummary Item, string Folder)>();
        var total = 0;
        int? next;
        if (folders is null)
        {
            var page = await gateway.FindMessagesAsync(session.Credential, query with { Folder = folderRef, Offset = offset }, token)
                .ConfigureAwait(false);
            var folderName = search && !folderRef.IsDistinguished
                ? (await gateway.ListFoldersAsync(session.Credential, token).ConfigureAwait(false))
                    .FirstOrDefault(item => item.Id == folderRef.Id)?.Name ?? folder
                : folderRef.Id;
            found.AddRange(page.Items.Select(item => (item, folderName)));
            total = page.TotalInView;
            next = page.NextOffset;
        }
        else
        {
            var needed = checked(offset + query.Limit + 1);
            if (needed > 2501)
            {
                throw new ExchangeException(ExchangeFailure.Validation);
            }
            foreach (var entry in folders.Where(entry => entry.Total > 0))
            {
                var pageOffset = 0;
                var read = 0;
                do
                {
                    var page = await gateway.FindMessagesAsync(session.Credential, query with
                    {
                        Folder = new FolderReference(entry.Id, false), Offset = pageOffset, Limit = Math.Min(50, needed - read)
                    }, token).ConfigureAwait(false);
                    if (pageOffset == 0)
                    {
                        total += page.TotalInView;
                    }
                    found.AddRange(page.Items.Select(item => (item, entry.Name)));
                    read += page.Items.Count;
                    pageOffset = page.NextOffset ?? -1;
                } while (pageOffset >= 0 && read < needed);
            }
            var ordered = found.OrderByDescending(pair => pair.Item.Received).ThenBy(pair => pair.Item.Id, StringComparer.Ordinal)
                .Skip(offset).Take(query.Limit + 1).ToArray();
            next = ordered.Length > query.Limit ? offset + query.Limit : null;
            found = ordered.Take(query.Limit).ToList();
        }
        var items = new List<object>();
        foreach (var (item, name) in found)
        {
            if (search && ((query.Since is { } since && item.Received < since) || (query.Until is { } until && item.Received > until)))
            {
                continue;
            }
            var received = Local(session, item.Received);
            var data = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = await ShortAsync(session, "m", item.Id, token).ConfigureAwait(false),
                ["threadId"] = await OptionalShortAsync(session, "t", item.ConversationId, token).ConfigureAwait(false),
                ["from"] = Person(item.From), ["subject"] = item.Subject, ["preview"] = BodyRenderer.Prefix(item.Preview, 250),
                ["received"] = received, ["receivedJalali"] = PersianDate.Format(received),
                ["isRead"] = item.IsRead, ["hasAttachments"] = item.HasAttachments,
                ["importance"] = item.Importance.ToString().ToLowerInvariant()
            };
            if (search)
            {
                data["folderName"] = name;
            }
            items.Add(data);
        }
        var result = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["folder"] = folder, ["items"] = items, ["totalInView"] = total
        };
        if (next.HasValue)
        {
            result["nextCursor"] = await ShortAsync(session, "p",
                fingerprint + ":" + next.Value.ToString(CultureInfo.InvariantCulture), token).ConfigureAwait(false);
        }
        return result;
    }

    public async Task<object> MessageAsync(MailboxSession session, string id, string format, int maximum,
        bool markAsRead, CancellationToken token)
    {
        var full = await ResolveAsync(session, id, "m", token).ConfigureAwait(false);
        var detail = await gateway.GetMessageAsync(session.Credential, full,
            format == "unique" ? BodyFormat.Unique : BodyFormat.Html, token).ConfigureAwait(false);
        if (markAsRead && !detail.Summary.IsRead)
        {
            await gateway.SetReadStateAsync(session.Credential, full, detail.Summary.ChangeKey, true, token).ConfigureAwait(false);
        }
        var received = Local(session, detail.Summary.Received);
        var attachments = new List<object>();
        foreach (var attachment in detail.Attachments)
        {
            attachments.Add(new { id = await ShortAsync(session, "a", attachment.Id, token).ConfigureAwait(false),
                attachment.Name, attachment.ContentType, attachment.SizeBytes });
        }
        return new { id = await ShortAsync(session, "m", full, token).ConfigureAwait(false),
            threadId = await OptionalShortAsync(session, "t", detail.Summary.ConversationId, token).ConfigureAwait(false),
            from = Person(detail.Summary.From), to = detail.To.Select(Person), cc = detail.Cc.Select(Person),
            detail.Summary.Subject, received, receivedJalali = PersianDate.Format(received),
            importance = detail.Summary.Importance.ToString().ToLowerInvariant(), detail.IsMeetingRequest, attachments,
            body = BodyRenderer.Render(detail.BodyHtml, format, maximum) };
    }

    public async Task<object> ThreadAsync(MailboxSession session, string? threadId, string? messageId, int length, int limit,
        CancellationToken token)
    {
        var conversationId = threadId is not null
            ? await ResolveAsync(session, threadId, "t", token).ConfigureAwait(false)
            : (await gateway.GetMessageAsync(session.Credential,
                await ResolveAsync(session, messageId!, "m", token).ConfigureAwait(false), BodyFormat.Unique, token)
                .ConfigureAwait(false)).Summary.ConversationId;
        if (conversationId is null)
        {
            throw new ExchangeException(ExchangeFailure.NotFound);
        }
        var thread = await gateway.GetConversationAsync(session.Credential, conversationId, limit, token).ConfigureAwait(false);
        var messages = new List<object>();
        foreach (var message in thread)
        {
            var received = Local(session, message.Summary.Received);
            messages.Add(new { id = await ShortAsync(session, "m", message.Summary.Id, token).ConfigureAwait(false),
                from = Person(message.Summary.From), received, receivedJalali = PersianDate.Format(received),
                body = BodyRenderer.Render(message.BodyHtml, "unique", length) });
        }
        var participants = thread.SelectMany(message => message.To.Concat(message.Cc).Append(message.Summary.From))
            .OfType<MailboxAddress>().DistinctBy(person => person.Email ?? person.Name, StringComparer.OrdinalIgnoreCase)
            .Select(Person);
        return new { threadId = await ShortAsync(session, "t", conversationId, token).ConfigureAwait(false),
            subject = thread.Count == 0 ? "" : thread[0].Summary.Subject, participants, messages };
    }

    public async Task<AttachmentData> AttachmentAsync(MailboxSession session, string id, int maximumBytes, CancellationToken token)
    {
        var full = await ResolveAsync(session, id, "a", token).ConfigureAwait(false);
        return await gateway.GetAttachmentAsync(session.Credential, full, maximumBytes, token).ConfigureAwait(false);
    }

    public async Task<object> EventsAsync(MailboxSession session, DateTimeOffset start, DateTimeOffset endTime,
        string responseFilter, int limit, CancellationToken token)
    {
        var events = await gateway.GetCalendarViewAsync(session.Credential, start, endTime, limit, token).ConfigureAwait(false);
        var result = new List<object>();
        foreach (var summary in events.Where(item => responseFilter == "all" || Response(item.MyResponse) == responseFilter))
        {
            var detail = summary.Organizer?.Email is null || summary.AttendeesCount is null
                ? await gateway.GetEventAsync(session.Credential, summary.Id, false, token).ConfigureAwait(false) : null;
            result.Add(await EventSummaryAsync(session, detail?.Summary ?? summary, token).ConfigureAwait(false));
        }
        return new { events = result };
    }

    public async Task<object> EventAsync(MailboxSession session, string id, int maxChars, CancellationToken token)
    {
        var invitation = id.StartsWith("m_", StringComparison.Ordinal);
        var full = await ResolveAsync(session, id, invitation ? "m" : "e", token).ConfigureAwait(false);
        var detail = await gateway.GetEventAsync(session.Credential, full, invitation, token).ConfigureAwait(false);
        var result = await EventSummaryAsync(session, detail.Summary, token).ConfigureAwait(false);
        result["attendees"] = detail.Attendees.Select(attendee => new { attendee.Address.Name,
            attendee.Address.Email, external = External(attendee.Address.Email), attendee.Type, attendee.Response });
        result["body"] = BodyRenderer.Render(detail.Body, "text", maxChars);
        result["onlineMeetingUrl"] = Uri.TryCreate(detail.OnlineMeetingUrl, UriKind.Absolute, out var url) && url.Scheme == "https"
            ? url.AbsoluteUri : null;
        result["recurrence"] = detail.Recurrence;
        result["reminderMinutes"] = detail.ReminderMinutes;
        return result;
    }

    public async Task<object> DirectoryAsync(MailboxSession session, string query, int limit, CancellationToken token)
    {
        var entries = await gateway.ResolveNamesAsync(session.Credential, query, token).ConfigureAwait(false);
        return new { results = entries.Take(limit).Select(entry => new
            { entry.Address.Name, entry.Address.Email, entry.Title, entry.Department, entry.Phone }) };
    }

    public async ValueTask<string> ResolveAsync(MailboxSession session, string id, string prefix, CancellationToken token)
    {
        if (id.Length >= 2 && id[1] == '_')
        {
            if (id[0].ToString() != prefix)
            {
                throw new ExchangeException(ExchangeFailure.NotFound);
            }
            return await ids.ResolveAsync(session.UserId, id, token).ConfigureAwait(false)
                ?? throw new ExchangeException(ExchangeFailure.NotFound);
        }
        return id;
    }

    public ValueTask<string> ShortAsync(MailboxSession session, string prefix, string value, CancellationToken token) =>
        ids.GetOrCreateAsync(session.UserId, prefix, value, token);

    public async ValueTask<FolderReference> FolderAsync(MailboxSession session, string folder, CancellationToken token)
    {
        var normalized = folder.StartsWith("f_", StringComparison.Ordinal) ? folder[2..] : folder;
        return WellKnown.Contains(normalized, StringComparer.Ordinal)
            ? new FolderReference(normalized, true)
            : new FolderReference(await ResolveAsync(session, folder, "f", token).ConfigureAwait(false), false);
    }

    public static DateTimeOffset Local(MailboxSession session, DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, session.TimeZone);

    public static object? Person(MailboxAddress? address) => address is null ? null
        : new { address.Name, address.Email, external = External(address.Email) };

    public static bool External(string? email) => email is { Length: > 0 }
        && !email.EndsWith("@example.test", StringComparison.OrdinalIgnoreCase);

    private async ValueTask<string?> OptionalShortAsync(MailboxSession session, string prefix, string? id, CancellationToken token) =>
        id is null ? null : await ShortAsync(session, prefix, id, token).ConfigureAwait(false);

    private async Task<Dictionary<string, object?>> EventSummaryAsync(MailboxSession session, EventSummary item, CancellationToken token)
    {
        var start = Local(session, item.Start);
        var end = Local(session, item.End);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = await ShortAsync(session, "e", item.Id, token).ConfigureAwait(false), ["subject"] = item.Subject,
            ["start"] = start, ["end"] = end, ["startJalali"] = PersianDate.Format(start), ["endJalali"] = PersianDate.Format(end),
            ["isAllDay"] = item.IsAllDay, ["location"] = item.Location, ["organizer"] = Person(item.Organizer),
            ["myResponse"] = Response(item.MyResponse), ["isRecurring"] = item.IsRecurring, ["isOnline"] = item.IsOnline,
            ["attendeesCount"] = item.AttendeesCount ?? 0, ["showAs"] = item.ShowAs?.ToLowerInvariant()
        };
    }

    private static string Response(string? value) => value switch
    {
        "Organizer" => "organizer", "Accept" => "accepted", "Tentative" => "tentative", "Decline" => "declined",
        _ => "notResponded"
    };
}
