using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Calendar;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Application.Mail;

namespace LocalExchange.MailMcp.Server.Tools;

internal sealed partial class ToolPipeline
{
    private Task<object> CalendarAsync(string name, MailboxSession session, ToolArguments args, CancellationToken token)
    {
        var calendar = services.GetRequiredService<CalendarScheduler>();
        if (name == "calendar_find_free_slots")
        {
            return calendar.FreeSlotsAsync(session, args.Strings("attendees"), args.Int("durationMinutes"),
                args.Date("windowStart", session.TimeZone)!.Value, args.Date("windowEnd", session.TimeZone)!.Value,
                args.String("workHoursStart"), args.String("workHoursEnd"), args.Strings("workDays"),
                args.Int("maxSuggestions"), token);
        }
        CalendarChange? change = null;
        if (name is "calendar_create_event" or "calendar_update_event")
        {
            var body = args.Optional("body");
            change = new CalendarChange(args.Optional("subject"), args.Date("start", session.TimeZone),
                args.Date("end", session.TimeZone), args.Optional("location"), body is null ? null : MailboxWriter.Html(body),
                args.MaybeBool("isAllDay"), args.MaybeInt("reminderMinutes"), args.Optional("showAs"),
                name == "calendar_create_event" ? args.Strings("attendees") : null,
                name == "calendar_create_event" ? args.Strings("optionalAttendees") : null);
            if (name == "calendar_update_event" && change is { Subject: null, Start: null, End: null,
                Location: null, Html: null, ReminderMinutes: null }
                && args.Strings("addAttendees").Length == 0 && args.Strings("removeAttendees").Length == 0)
            {
                throw new ExchangeException(ExchangeFailure.Validation);
            }
        }
        var command = new CalendarCommand(name switch
        {
            "calendar_create_event" => "create_event", "calendar_update_event" => "update_event",
            "calendar_cancel_event" => "cancel_event", "calendar_respond" => "respond_meeting",
            _ => throw new ExchangeException(ExchangeFailure.NotFound)
        }, args.Optional("id"), change, args.Optional("response"), args.Optional("message"),
            args.MaybeBool("sendResponse") ?? args.MaybeBool("notifyAttendees") ?? true,
            args.Optional("occurrence") ?? "this", args.Strings("addAttendees"), args.Strings("removeAttendees"));
        return calendar.PrepareAsync(session, command, token);
    }
}
