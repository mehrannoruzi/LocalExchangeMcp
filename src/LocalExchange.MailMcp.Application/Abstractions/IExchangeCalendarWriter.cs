using LocalExchange.MailMcp.Application.Exchange;

namespace LocalExchange.MailMcp.Application.Abstractions;

public sealed record CalendarChange(string? Subject, DateTimeOffset? Start, DateTimeOffset? End, string? Location,
    string? Html, bool? IsAllDay, int? ReminderMinutes, string? ShowAs, string[]? Required, string[]? Optional);

public interface IExchangeCalendarWriter
{
    Task<IReadOnlyList<string?>> AvailabilityAsync(EwsCredential credential, string[] attendees,
        DateTimeOffset start, DateTimeOffset endTime, int interval, CancellationToken cancellationToken);
    Task<EventDetail> GetSeriesAsync(EwsCredential credential, string occurrenceId, CancellationToken cancellationToken);
    Task<ItemVersion> CreateEventAsync(EwsCredential credential, CalendarChange change, bool notify, CancellationToken cancellationToken);
    Task<ItemVersion> UpdateEventAsync(EwsCredential credential, ItemVersion item, CalendarChange change, bool notify, CancellationToken cancellationToken);
    Task CancelEventAsync(EwsCredential credential, ItemVersion item, string? html, bool notify, CancellationToken cancellationToken);
    Task RespondAsync(EwsCredential credential, ItemVersion item, string response, string? html, bool notify, CancellationToken cancellationToken);
}

public interface IActionPayloadProtector
{
    string Protect(string payload);
    string Unprotect(string payload);
}
