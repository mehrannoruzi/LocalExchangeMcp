using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Content;
using LocalExchange.MailMcp.Application.Exchange;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using Markdig;

namespace LocalExchange.MailMcp.Application.Mail;

public sealed record SendLimits(int MaxRecipients, int MaxSendsPerHour, string[] AllowedRecipientDomains, bool WarnExternal);

public sealed class MailboxWriter(IExchangeGateway read, IExchangeMailWriter write, MailboxReader reader,
    PendingActions actions, IRateWindow rate, TimeProvider clock, SendLimits policy)
{
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder().DisableHtml().Build();

    public async Task<object> BatchAsync(MailboxSession session, string operation, string[] ids, bool isRead, string? folder,
        CancellationToken token)
    {
        var destination = folder is null ? null : await reader.FolderAsync(session, folder, token).ConfigureAwait(false);
        var failed = new List<object>();
        var moved = new List<object>();
        var updated = 0;
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            try
            {
                var full = await reader.ResolveAsync(session, id, "m", token).ConfigureAwait(false);
                var item = await read.GetMessageAsync(session.Credential, full, BodyFormat.Text, token).ConfigureAwait(false);
                switch (operation)
                {
                    case "mail_mark_read":
                        if (item.Summary.IsRead != isRead)
                        {
                            await read.SetReadStateAsync(session.Credential, full, item.Summary.ChangeKey, isRead, token).ConfigureAwait(false);
                        }
                        break;
                    case "mail_move":
                        var newId = await write.MoveAsync(session.Credential, full, destination!, token).ConfigureAwait(false);
                        moved.Add(new { oldId = id, newId = await reader.ShortAsync(session, "m", newId, token).ConfigureAwait(false) });
                        break;
                    case "mail_delete":
                        await write.DeleteAsync(session.Credential, full, token).ConfigureAwait(false);
                        break;
                }
                updated++;
            }
            catch (ExchangeException error) when (error.Failure is not (ExchangeFailure.AuthExpired or ExchangeFailure.Unavailable))
            {
                failed.Add(new { id, code = error.Failure switch
                {
                    ExchangeFailure.NotFound => "NOT_FOUND", ExchangeFailure.AccessDenied => "ACCESS_DENIED",
                    ExchangeFailure.Conflict => "CONFLICT", ExchangeFailure.Validation => "VALIDATION", _ => "EWS_ERROR"
                } });
            }
        }
        return operation switch
        {
            "mail_move" => new { moved, failed },
            "mail_delete" => new { deleted = updated, failed, recoverable = true },
            _ => new { updated, failed }
        };
    }

    public async Task<object> DraftAsync(MailboxSession session, string action, string? draftId, string? sourceId,
        string[] to, string[] cc, string[] bcc, string subject, string body, string importance, bool replyAll,
        string? signatureHtml, CancellationToken token)
    {
        string id;
        if (draftId is not null)
        {
            var prefix = draftId.StartsWith("m_", StringComparison.Ordinal) ? "m" : "d";
            id = await reader.ResolveAsync(session, draftId, prefix, token).ConfigureAwait(false);
        }
        else
        {
            if (subject.Length > 255)
            {
                throw new ExchangeException(ExchangeFailure.Validation);
            }
            ValidateRecipients(to.Concat(cc).Concat(bcc), requireOne: action == "send_email");
            MessageDetail? source = null;
            if (sourceId is not null)
            {
                var full = await reader.ResolveAsync(session, sourceId, "m", token).ConfigureAwait(false);
                source = await read.GetMessageAsync(session.Credential, full, BodyFormat.Text, token).ConfigureAwait(false);
            }
            var created = await write.CreateDraftAsync(session.Credential, new DraftRequest(to, cc, bcc, subject, Html(body, signatureHtml),
                char.ToUpperInvariant(importance[0]) + importance[1..], source?.Summary.Id, source?.Summary.ChangeKey,
                action == "reply" ? (replyAll ? "ReplyAllToItem" : "ReplyToItem") : action == "forward" ? "ForwardItem" : null),
                token).ConfigureAwait(false);
            id = created.Id;
        }
        var draft = await LoadDraftAsync(session, id, token).ConfigureAwait(false);
        var isLocalDraft = action == "draft";
        var recipients = ValidateRecipients(Addresses(draft), requireOne: !isLocalDraft);
        var shortId = await reader.ShortAsync(session, "d", draft.Summary.Id, token).ConfigureAwait(false);
        var plain = BodyRenderer.Render(draft.BodyHtml, "text", 500);
        var preview = new { draftId = shortId, to = draft.To.Select(MailboxReader.Person), cc = draft.Cc.Select(MailboxReader.Person),
            bcc = draft.Bcc.Select(MailboxReader.Person), draft.Summary.Subject, bodyPreview = plain.Text,
            direction = IsRightToLeft(plain.Text) ? "rtl" : "ltr", attachmentsCount = draft.Attachments.Count };
        if (isLocalDraft)
        {
            return new { draftId = shortId, savedTo = "drafts", preview };
        }
        var warnings = policy.WarnExternal ? recipients.Where(MailboxReader.External)
            .Select(value => "یک گیرنده خارج از سازمان است: " + value).ToArray() : [];
        return await actions.PrepareAsync(session, action, "mail.send", id, Fingerprint(draft), preview, warnings, token).ConfigureAwait(false);
    }

    public async Task<object> ConfirmAsync(MailboxSession session, PendingAction request, CancellationToken token)
    {
        var draft = await LoadDraftAsync(session, request.Target, token).ConfigureAwait(false);
        if (!string.Equals(Fingerprint(draft), request.Fingerprint, StringComparison.Ordinal) || string.IsNullOrEmpty(draft.Summary.ChangeKey))
        {
            throw new ExchangeException(ExchangeFailure.PreviewChanged);
        }
        ValidateRecipients(Addresses(draft), requireOne: true);
        if (!await rate.TakeAsync("send", session.UserId.ToString("N"), policy.MaxSendsPerHour, TimeSpan.FromHours(1), token).ConfigureAwait(false))
        {
            throw new ExchangeException(ExchangeFailure.SendPolicy);
        }
        try
        {
            await write.SendDraftAsync(session.Credential, new ItemVersion(draft.Summary.Id, draft.Summary.ChangeKey), token).ConfigureAwait(false);
        }
        catch (ExchangeException error) when (error.Failure == ExchangeFailure.Conflict)
        {
            throw new ExchangeException(ExchangeFailure.PreviewChanged);
        }
        var sentAt = MailboxReader.Local(session, clock.GetUtcNow());
        return new { status = "sent", sentAt, sentAtJalali = PersianDate.Format(sentAt) };
    }

    public async Task<object> CancelAsync(MailboxSession session, PendingAction request, bool keep, CancellationToken token)
    {
        if (!keep && request.Scope == "mail.send")
        {
            await LoadDraftAsync(session, request.Target, token).ConfigureAwait(false);
            await write.DeleteAsync(session.Credential, request.Target, token).ConfigureAwait(false);
        }
        return new { status = "cancelled", draftKept = request.Scope == "mail.send" && keep };
    }

    private async Task<MessageDetail> LoadDraftAsync(MailboxSession session, string id, CancellationToken token)
    {
        var draft = await read.GetMessageAsync(session.Credential, id, BodyFormat.Html, token).ConfigureAwait(false);
        return draft.IsDraft ? draft : throw new ExchangeException(ExchangeFailure.NotFound);
    }

    private static IEnumerable<string> Addresses(MessageDetail item) =>
        item.To.Concat(item.Cc).Concat(item.Bcc).Select(person => person.Email ?? "");

    private string[] ValidateRecipients(IEnumerable<string> addresses, bool requireOne)
    {
        var recipients = addresses.Take(policy.MaxRecipients + 1).ToArray();
        if (recipients.Length > policy.MaxRecipients || (recipients.Length == 0 && requireOne))
        {
            throw new ExchangeException(ExchangeFailure.SendPolicy);
        }
        foreach (var address in recipients)
        {
            if (!MailAddress.TryCreate(address, out var parsed) || !parsed.Address.Equals(address, StringComparison.OrdinalIgnoreCase))
            {
                throw new ExchangeException(ExchangeFailure.Validation);
            }
            if (policy.AllowedRecipientDomains.Length != 0 &&
                !policy.AllowedRecipientDomains.Contains(parsed.Host, StringComparer.OrdinalIgnoreCase))
            {
                throw new ExchangeException(ExchangeFailure.SendPolicy);
            }
        }
        return recipients;
    }

    private static string Fingerprint(MessageDetail draft) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new { draft.Summary.ChangeKey, draft.Summary.Subject, draft.Summary.Importance, draft.To, draft.Cc, draft.Bcc,
            draft.BodyHtml, draft.Attachments })));

    public static string Html(string value, string? signatureHtml = null)
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Remove("img");
        sanitizer.AllowedAttributes.Remove("style");
        var rendered = sanitizer.Sanitize(Markdown.ToHtml(value, MarkdownPipeline));
        using var document = new HtmlParser().ParseDocument(rendered);
        var rtl = IsRightToLeft(document.Body?.TextContent ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(signatureHtml))
        {
            rendered += sanitizer.Sanitize(signatureHtml);
        }
        return rtl
            ? "<div dir=\"rtl\" style=\"font-family:Tahoma,'B Nazanin',Arial;font-size:11pt;text-align:right\">" + rendered + "</div>"
            : "<div dir=\"ltr\">" + rendered + "</div>";
    }

    private static bool IsRightToLeft(string value)
    {
        var letters = value.Count(char.IsLetter);
        var rtl = value.Count(c => c is >= '\u0600' and <= '\u06FF' && char.IsLetter(c));
        return letters > 0 && ((double)rtl / letters) > 0.3;
    }
}
