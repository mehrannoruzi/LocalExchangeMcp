using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace LocalExchange.MailMcp.Server.Tools;

internal static class MailPrompts
{
    public static ListPromptsResult List() => new()
    {
        Prompts =
        [
            Prompt("daily_briefing", "گزارش روزانه", Arg("date", false)),
            Prompt("triage_inbox", "دسته‌بندی صندوق", Arg("limit", false)),
            Prompt("prepare_meeting", "آماده‌سازی جلسه", Arg("eventId", true)),
            Prompt("draft_reply", "پیش‌نویس پاسخ", Arg("messageId", true), Arg("tone", false))
        ]
    };

    public static GetPromptResult Get(GetPromptRequestParams request)
    {
        var text = request.Name switch
        {
            "daily_briefing" => $"""
                Prepare my daily briefing for {Read(request, "date", "today")} in Persian.
                1) Call account_whoami. 2) calendar_list_events for the day.
                3) mail_list_messages unreadOnly=true since yesterday 17:00, limit 50.
                4) Open at most 6 important messages with mail_get_message format=unique.
                Output sections: «جلسات امروز» (time, title, location, my response),
                «ایمیل‌های فوری», «منتظر پاسخ من», «دعوت‌های بی‌جواب», «بقیه» (one line each).
                Do not send or change anything.
                """,
            "triage_inbox" => $"""
                Triage my last {Limit(request)} inbox messages. For each: one-line summary and a category:
                فوری / نیازمند پاسخ / فقط اطلاع / قابل بایگانی. Then propose actions
                (mark read, move to archive, draft replies) and wait for my approval before changing anything.
                """,
            "prepare_meeting" => $"""
                For event {Read(request, "eventId")}: call calendar_get_event, then mail_search for recent emails
                with the meeting subject or attendees (last 30 days, limit 15).
                Produce: objective, attendees and their stakes, open issues from the emails, suggested agenda, questions I should ask.
                """,
            "draft_reply" => $"""
                Read message {Read(request, "messageId")} with mail_get_thread. Write a reply in the thread's language with a {Read(request, "tone", "professional")} tone.
                Show me the text first. Only after I approve, call mail_reply and show me the preview it returns.
                """,
            _ => throw new McpProtocolException("Unknown prompt.", McpErrorCode.InvalidParams)
        };
        return new GetPromptResult { Messages = [new PromptMessage { Role = Role.User, Content = new TextContentBlock { Text = text } }] };
    }

    private static Prompt Prompt(string name, string title, params PromptArgument[] args) =>
        new() { Name = name, Title = title, Arguments = args };

    private static PromptArgument Arg(string name, bool required) => new() { Name = name, Required = required };

    private static string Read(GetPromptRequestParams request, string name, string? fallback = null)
    {
        var value = request.Arguments?.TryGetValue(name, out var parameter) == true
            ? parameter.ValueKind is JsonValueKind.String or JsonValueKind.Number ? parameter.ToString() : null
            : fallback;
        return value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl)
            ? value : throw new McpProtocolException("Invalid prompt argument.", McpErrorCode.InvalidParams);
    }

    private static string Limit(GetPromptRequestParams request)
    {
        var value = Read(request, "limit", "30");
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 50
            ? value : throw new McpProtocolException("Invalid prompt limit.", McpErrorCode.InvalidParams);
    }
}
