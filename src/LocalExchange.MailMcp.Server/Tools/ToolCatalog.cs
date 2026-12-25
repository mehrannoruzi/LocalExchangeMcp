using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace LocalExchange.MailMcp.Server.Tools;

internal sealed record ToolDefinition(Tool Protocol, string Scope);

internal static partial class ToolCatalog
{
    public static readonly ToolDefinition[] All = [.. ReadTools, .. WriteTools, .. CalendarTools];

    private static ToolDefinition[] ReadTools =>
    [
        Define("account_whoami", "اطلاعات حساب", "Read the active mailbox identity and time zone.", "mail.read",
            output: "displayName email timeZone nowLocal nowJalali workWeek[] grantedScopes[] serverVersion"),
        Define("mail_list_folders", "فهرست پوشه‌ها", "List this mailbox's folders.", "mail.read",
            [Boolean("includeEmpty", false)], "folders[]"),
        Define("mail_list_messages", "فهرست ایمیل‌ها", "List messages in a folder, newest first.", "mail.read",
            [Text("folder", "inbox"), Boolean("unreadOnly", false), Text("from"), Text("since"), Text("until"),
             OptionalBoolean("hasAttachments"), Choice("importance", null, "high", "normal", "low"),
             Integer("limit", 20, 1, 50), Text("cursor")], "folder items[] totalInView# nextCursor?"),
        Define("mail_search", "جستجوی ایمیل", "Search for terms or a quoted phrase in one or all folders.", "mail.read",
            [Text("query", required: true), Text("folder", "all"), Text("from"), Text("to"), Text("since"), Text("until"),
             OptionalBoolean("hasAttachments"), Integer("limit", 20, 1, 50), Text("cursor")],
            "folder items[] totalInView# nextCursor?"),
        Define("mail_get_message", "خواندن ایمیل", "Read a message and its untrusted body.", "mail.read",
            [Text("id", required: true), Choice("format", "text", "text", "unique", "html"), Integer("maxChars", 4000, 1, 20000),
             Boolean("markAsRead", false)], "id threadId from{} to[] cc[] subject received receivedJalali importance isMeetingRequest! attachments[] body{}"),
        Define("mail_get_thread", "رشتهٔ گفت‌وگو", "Read a conversation by thread or message ID.", "mail.read",
            [Text("threadId"), Text("messageId"), Integer("maxCharsPerMessage", 1500, 1, 20000), Integer("limit", 20, 1, 50)],
            "threadId subject participants[] messages[]"),
        Define("mail_get_attachment", "خواندن پیوست", "Read untrusted content or metadata from an attachment.", "mail.read",
            [Text("id", required: true), Integer("maxChars", 8000, 1, 20000)],
            "name contentType sizeBytes# trust contentAvailable! text{}? reason?"),
        Define("calendar_list_events", "فهرست جلسات", "List calendar occurrences in a time window.", "calendar.read",
            [Text("start", required: true), Text("end", required: true),
             Choice("responseFilter", "all", "all", "notResponded", "accepted", "tentative", "organizer"), Integer("limit", 50, 1, 200)],
            "events[]"),
        Define("calendar_get_event", "جزئیات جلسه", "Read a calendar event or meeting invitation.", "calendar.read",
            [Text("id", required: true), Integer("maxChars", 3000, 1, 20000)],
            "id subject start end startJalali endJalali isAllDay! location organizer{} myResponse isRecurring! isOnline! attendeesCount# showAs attendees[] body{} onlineMeetingUrl recurrence reminderMinutes#"),
        Define("directory_search", "جستجوی همکاران", "Resolve names in the organization directory.", "directory.read",
            [Text("query", required: true), Integer("limit", 10, 1, 20)], "results[]")
    ];

    private static ToolDefinition Define(string name, string title, string description, string scope,
        Parameter[]? parameters = null, string output = "", bool read = true, bool destructive = false,
        bool idempotent = true, bool openWorld = false)
    {
        parameters ??= [];
        var fields = new JsonObject();
        foreach (var parameter in parameters)
        {
            fields.Add(parameter.Name, parameter.Schema);
        }
        var input = new JsonObject
        {
            ["type"] = "object", ["properties"] = fields, ["additionalProperties"] = false
        };
        if (parameters.Any(parameter => parameter.Required))
        {
            input["required"] = new JsonArray(parameters.Where(parameter => parameter.Required)
                .Select(parameter => (JsonNode?)JsonValue.Create(parameter.Name)).ToArray());
        }

        return new ToolDefinition(new Tool
        {
            Name = name, Title = title, Description = description,
            InputSchema = JsonSerializer.SerializeToElement(input),
            OutputSchema = Output(output),
            Annotations = new ToolAnnotations
            {
                Title = title, ReadOnlyHint = read, DestructiveHint = destructive, IdempotentHint = idempotent, OpenWorldHint = openWorld
            }
        }, scope);
    }

    private static JsonElement Output(string fields)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var field in fields.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = field.TrimEnd('?', '#', '!', '[', ']', '{', '}');
            var suffix = field.TrimEnd('?');
            var type = suffix[^1] switch { ']' => "array", '}' => "object", '#' => "integer", '!' => "boolean", _ => "string" };
            properties[name] = new JsonObject { ["type"] = new JsonArray(JsonValue.Create(type), JsonValue.Create("null")) };
            if (!field.EndsWith('?'))
            {
                required.Add(name);
            }
        }
        return JsonSerializer.SerializeToElement(new JsonObject
        {
            ["type"] = "object", ["properties"] = properties, ["required"] = required
        });
    }

    private static Parameter Text(string name, string? value = null, bool required = false) =>
        new(name, new JsonObject { ["type"] = "string", ["maxLength"] = 20000 }, required, value is null ? null : JsonValue.Create(value));

    private static Parameter Boolean(string name, bool value) =>
        new(name, new JsonObject { ["type"] = "boolean" }, false, JsonValue.Create(value));

    private static Parameter OptionalBoolean(string name) => new(name, new JsonObject { ["type"] = "boolean" }, false);

    private static Parameter Strings(string name, int minimum, int maximum = 50, bool required = false, bool defaultEmpty = false) =>
        new(name, new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" },
            ["minItems"] = minimum, ["maxItems"] = maximum }, required, defaultEmpty ? new JsonArray() : null);

    private static Parameter Integer(string name, int? value, int minimum, int maximum) =>
        new(name, new JsonObject { ["type"] = "integer", ["minimum"] = minimum, ["maximum"] = maximum },
            value is null, value is null ? null : JsonValue.Create(value));

    private static Parameter Choice(string name, string? value, params string[] allowed) =>
        new(name, new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(allowed.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()) },
            false, value is null ? null : JsonValue.Create(value));

    private sealed record Parameter(string Name, JsonObject Schema, bool Required)
    {
        public Parameter(string name, JsonObject schema, bool required, JsonNode? value) : this(name, schema, required)
        {
            if (value is not null)
            {
                schema["default"] = value;
            }
        }
    }
}
