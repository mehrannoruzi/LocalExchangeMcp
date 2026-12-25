using System.Text.Json.Nodes;

namespace LocalExchange.MailMcp.Server.Tools;

internal static partial class ToolCatalog
{
    private static ToolDefinition[] CalendarTools =>
    [
        Define("calendar_find_free_slots", "زمان آزاد مشترک", "Find shared free/busy slots in the work week.", "calendar.read",
            [Strings("attendees", 1, 20, true), Integer("durationMinutes", null, 15, 480),
             Text("windowStart", required: true), Text("windowEnd", required: true), Text("workHoursStart", "08:00"),
             Text("workHoursEnd", "17:00"), WorkDays(), Integer("maxSuggestions", 5, 1, 50)], "suggestions[] unknownAvailability[]"),
        Define("calendar_create_event", "ساخت جلسه", "Create a private appointment or prepare an invitation for approval.", "calendar.write",
            [Text("subject", required: true), Text("start", required: true), Text("end", required: true),
             Strings("attendees", 0, defaultEmpty: true), Strings("optionalAttendees", 0, defaultEmpty: true),
             Text("location"), Text("body"), Boolean("isAllDay", false), Integer("reminderMinutes", 15, 0, 40320),
             Choice("showAs", "busy", "free", "tentative", "busy", "oof")],
            "status eventId? confirmationId? expiresAt? action? preview{}? warnings[]? instruction?", read: false, idempotent: false),
        Define("calendar_update_event", "ویرایش جلسه", "Preview a calendar update before applying it.", "calendar.write",
            [Text("id", required: true), Text("subject"), Text("start"), Text("end"), Text("location"), Text("body"),
             Integer("reminderMinutes", null, 0, 40320) with { Required = false },
             Strings("addAttendees", 0), Strings("removeAttendees", 0), Boolean("notifyAttendees", true),
             Choice("occurrence", "this", "this", "series")], PendingEnvelope, read: false, idempotent: false),
        Define("calendar_cancel_event", "لغو جلسه", "Preview a calendar cancellation for explicit approval.", "calendar.write",
            [Text("id", required: true), Text("message"), Choice("occurrence", "this", "this", "series")],
            PendingEnvelope, read: false, idempotent: false, destructive: true),
        Define("calendar_respond", "پاسخ به دعوت", "Record a private response or prepare a response to the organizer.", "calendar.write",
            [Text("id", required: true), Choice("response", null, "accept", "tentative", "decline") with { Required = true },
             Text("message"), Boolean("sendResponse", true)],
            "status confirmationId? expiresAt? action? preview{}? warnings[]? instruction?", read: false, idempotent: false)
    ];

    private static Parameter WorkDays()
    {
        var parameter = Strings("workDays", 1, 7);
        parameter.Schema["default"] = new JsonArray("Sat", "Sun", "Mon", "Tue", "Wed");
        return parameter;
    }
}
