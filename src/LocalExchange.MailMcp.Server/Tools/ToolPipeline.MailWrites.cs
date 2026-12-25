using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Calendar;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Application.Mail;

namespace LocalExchange.MailMcp.Server.Tools;

internal sealed partial class ToolPipeline
{
    private async Task<object> ExecuteWriteAsync(string name, ToolArguments args, MailboxSession session, CancellationToken token)
    {
        var writer = services.GetRequiredService<MailboxWriter>();
        var actions = services.GetRequiredService<PendingActions>();
        switch (name)
        {
            case "mail_mark_read":
            case "mail_move":
            case "mail_delete":
                return await writer.BatchAsync(session, name, args.Strings("ids"), args.Bool("isRead"),
                    args.Optional("destination"), token).ConfigureAwait(false);
            case "mail_create_draft":
            case "mail_send":
            case "mail_send_draft":
            case "mail_reply":
            case "mail_forward":
                var action = name switch
                {
                    "mail_create_draft" => "draft", "mail_reply" => "reply", "mail_forward" => "forward", _ => "send_email"
                };
                return await writer.DraftAsync(session, action, args.Optional("draftId"), args.Optional("messageId"),
                    args.Strings("to"), name == "mail_reply" ? args.Strings("addCc") : args.Strings("cc"), args.Strings("bcc"),
                    args.Optional("subject") ?? "", args.Optional("body") ?? "", args.Optional("importance") ?? "normal",
                    args.Bool("replyAll"), args.Bool("includeSignature")
                        ? configuration[$"MailboxSignatures:{session.UserId:N}"] : null, token).ConfigureAwait(false);
            case "action_confirm":
                var pending = await actions.TakeAsync(session, args.String("confirmationId"), false, token).ConfigureAwait(false);
                return pending.Scope == "mail.send"
                    ? await writer.ConfirmAsync(session, pending, token).ConfigureAwait(false)
                    : await services.GetRequiredService<CalendarScheduler>().ConfirmAsync(session, pending, token).ConfigureAwait(false);
            case "action_cancel":
                var cancelled = await actions.TakeAsync(session, args.String("confirmationId"), true, token).ConfigureAwait(false);
                return await writer.CancelAsync(session, cancelled, args.Bool("keepDraft"), token).ConfigureAwait(false);
            case "action_list_pending":
                return await actions.ListAsync(session, token).ConfigureAwait(false);
            default:
                return await CalendarAsync(name, session, args, token).ConfigureAwait(false);
        }
    }
}
