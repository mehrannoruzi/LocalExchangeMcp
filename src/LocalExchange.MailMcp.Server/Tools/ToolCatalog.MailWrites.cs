namespace LocalExchange.MailMcp.Server.Tools;

internal static partial class ToolCatalog
{
    private const string PendingEnvelope = "status confirmationId expiresAt action preview{} warnings[] instruction";

    private static ToolDefinition[] WriteTools =>
    [
        Define("mail_mark_read", "تغییر وضعیت خواندن", "Mark messages read or unread.", "mail.write",
            [Strings("ids", 1, 100, true), Boolean("isRead", true)], "updated# failed[]", read: false),
        Define("mail_move", "انتقال ایمیل‌ها", "Move messages to a mailbox folder.", "mail.write",
            [Strings("ids", 1, 100, true), Text("destination", required: true)], "moved[] failed[]", read: false, idempotent: false),
        Define("mail_delete", "انتقال به سطل زباله", "Move messages to Deleted Items.", "mail.write",
            [Strings("ids", 1, required: true)], "deleted# failed[] recoverable!", read: false, destructive: true),
        Define("mail_create_draft", "ساخت پیش‌نویس", "Save an email draft in this mailbox.", "mail.write",
            DraftParameters(false), "draftId savedTo preview{}", read: false, idempotent: false),
        Define("mail_send", "ارسال ایمیل", "Prepare an email and return its preview for explicit confirmation.", "mail.send",
            DraftParameters(true), PendingEnvelope, read: false, idempotent: false),
        Define("mail_send_draft", "ارسال پیش‌نویس", "Preview a draft and request explicit confirmation to send it.", "mail.send",
            [Text("draftId", required: true)], PendingEnvelope, read: false, idempotent: false),
        Define("mail_reply", "پاسخ به ایمیل", "Prepare a reply to a message for explicit confirmation.", "mail.send",
            [Text("messageId", required: true), Text("body", required: true), Boolean("replyAll", false), Strings("addCc", 0, defaultEmpty: true)],
            PendingEnvelope, read: false, idempotent: false),
        Define("mail_forward", "فوروارد ایمیل", "Prepare a forward to named recipients for explicit confirmation.", "mail.send",
            [Text("messageId", required: true), Strings("to", 1, required: true), Strings("cc", 0, defaultEmpty: true), Text("body", "")],
            PendingEnvelope, read: false, idempotent: false),
        Define("action_confirm", "تأیید و اجرای عملیات", "Execute the previously previewed action after explicit user approval.", "",
            [Text("confirmationId", required: true)], "status sentAt? sentAtJalali? eventId? invitationsSent#? notified#?",
            read: false, destructive: true, openWorld: true),
        Define("action_cancel", "لغو تأیید", "Cancel an action that is awaiting approval.", "mail.write",
            [Text("confirmationId", required: true), Boolean("keepDraft", false)], "status draftKept!", read: false),
        Define("action_list_pending", "عملیات منتظر", "List this client's actions awaiting approval.", "mail.read", output: "pending[]")
    ];

    private static Parameter[] DraftParameters(bool send) =>
        [Strings("to", send ? 1 : 0, required: send, defaultEmpty: !send),
         Strings("cc", 0, defaultEmpty: true), Strings("bcc", 0, defaultEmpty: true), Text("subject", required: true),
         Text("body", required: true), Choice("importance", "normal", "high", "normal", "low"), Boolean("includeSignature", true)];
}
