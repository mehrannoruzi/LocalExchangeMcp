using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Content;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Application.Mail;

namespace LocalExchange.MailMcp.Application.Calendar;

public sealed record CalendarCommand(string Action, string? Id, CalendarChange? Change, string? Response,
    string? Note, bool Notify, string Occurrence = "this", string[]? Add = null, string[]? Remove = null);

public sealed class CalendarScheduler(IExchangeGateway read, IExchangeCalendarWriter write, MailboxReader reader,
    PendingActions actions, IActionPayloadProtector protector)
{
    public async Task<object> FreeSlotsAsync(MailboxSession session, string[] people, int minutes, DateTimeOffset start,
        DateTimeOffset end, string workStart, string workEnd, string[] workDays, int max, CancellationToken token)
    {
        if (end <= start || end - start > TimeSpan.FromDays(42)
            || !TimeOnly.TryParseExact(workStart, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var opens)
            || !TimeOnly.TryParseExact(workEnd, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var closes)
            || opens >= closes || workDays.Any(day => !Enum.GetNames<DayOfWeek>().Any(name => name.StartsWith(day, StringComparison.Ordinal))
                || day.Length < 3))
        {
            throw new ExchangeException(ExchangeFailure.Validation);
        }
        var account = await read.GetMailboxInfoAsync(session.Credential, token).ConfigureAwait(false);
        var attendees = Addresses(people.Append(account.Email));
        const int interval = 15;
        var availability = await write.AvailabilityAsync(session.Credential, attendees, start, end, interval, token).ConfigureAwait(false);
        if (availability.Count != attendees.Length)
        {
            throw new ExchangeException(ExchangeFailure.Unexpected);
        }
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var slots = new List<(DateTimeOffset Start, DateTimeOffset End, string[] Conflicts, bool AllFree)>();
        var duration = TimeSpan.FromMinutes(minutes);
        var slotsPerMeeting = (minutes + interval - 1) / interval;
        for (var index = 0; start.AddMinutes(index * interval) + duration <= end; index++)
        {
            token.ThrowIfCancellationRequested();
            var beginning = MailboxReader.Local(session, start.AddMinutes(index * interval));
            var ending = MailboxReader.Local(session, beginning + duration);
            var day = beginning.DayOfWeek.ToString();
            if (beginning.Date != ending.Date || !workDays.Any(workDay => day.StartsWith(workDay, StringComparison.Ordinal))
                || TimeOnly.FromDateTime(beginning.DateTime) < opens || TimeOnly.FromDateTime(ending.DateTime) > closes)
            {
                continue;
            }
            var conflicts = new List<string>();
            var unknownHere = false;
            for (var participant = 0; participant < attendees.Length; participant++)
            {
                var data = availability[participant];
                if (data is null || data.Length < index + slotsPerMeeting
                    || data.AsSpan(index, slotsPerMeeting).ContainsAnyExcept("0123"))
                {
                    unknown.Add(attendees[participant]);
                    unknownHere = true;
                }
                else if (data.AsSpan(index, slotsPerMeeting).ContainsAnyExcept('0'))
                {
                    conflicts.Add(attendees[participant]);
                }
            }
            slots.Add((beginning, ending, conflicts.ToArray(), !unknownHere && conflicts.Count == 0));
        }
        return new { suggestions = slots.OrderByDescending(slot => slot.AllFree).ThenBy(slot => slot.Conflicts.Length)
            .ThenBy(slot => slot.Start).Take(max).Select(slot => new { slot.Start, slot.End, startJalali = PersianDate.Format(slot.Start),
                endJalali = PersianDate.Format(slot.End), slot.AllFree, slot.Conflicts }),
            unknownAvailability = unknown.Order(StringComparer.OrdinalIgnoreCase) };
    }

    public async Task<object> PrepareAsync(MailboxSession session, CalendarCommand command, CancellationToken token)
    {
        EventDetail? current = null;
        if (command.Id is not null)
        {
            var invitation = command.Action == "respond_meeting" && command.Id.StartsWith("m_", StringComparison.Ordinal);
            var id = await reader.ResolveAsync(session, command.Id, invitation ? "m" : "e", token).ConfigureAwait(false);
            current = await LoadEventAsync(session, id, invitation, command.Occurrence, token).ConfigureAwait(false);
            if (command.Action != "respond_meeting" && current.Summary.MyResponse != "Organizer"
                && (current.Attendees.Count > 0 || current.Summary.Organizer is not null))
            {
                throw new ExchangeException(ExchangeFailure.NotOrganizer);
            }
            if (command.Action == "respond_meeting" && current.Summary.MyResponse == "Organizer")
            {
                throw new ExchangeException(ExchangeFailure.Validation);
            }
            command = command with { Id = current.Summary.Id };
        }
        if (command.Change is { } change)
        {
            var start = change.Start ?? current?.Summary.Start;
            var end = change.End ?? current?.Summary.End;
            if (start is null || end is null || end <= start || change.Subject is { Length: > 255 }
                || change.Subject is not null && string.IsNullOrWhiteSpace(change.Subject)
                || (change.IsAllDay == true && (MailboxReader.Local(session, start.Value).TimeOfDay != TimeSpan.Zero
                    || MailboxReader.Local(session, end.Value).TimeOfDay != TimeSpan.Zero)))
            {
                throw new ExchangeException(ExchangeFailure.Validation);
            }
            if (command.Action == "update_event" && (command.Add is { Length: > 0 } || command.Remove is { Length: > 0 }))
            {
                var removed = Addresses(command.Remove ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var optional = current!.Attendees.Where(person => person.Type == "optional").Select(person => person.Address.Email)
                    .OfType<string>().Where(email => !removed.Contains(email)).ToArray();
                var required = current.Attendees.Where(person => person.Type == "required").Select(person => person.Address.Email)
                    .OfType<string>().Where(email => !removed.Contains(email)).Concat(command.Add ?? []);
                change = change with { Optional = optional, Required = Addresses(required).Except(optional, StringComparer.OrdinalIgnoreCase).ToArray() };
            }
            else if (command.Action == "create_event")
            {
                var required = Addresses(change.Required ?? []);
                change = change with { Required = required, Optional = Addresses(change.Optional ?? []).Except(required, StringComparer.OrdinalIgnoreCase).ToArray() };
            }
            command = command with { Change = change };
        }
        var newAttendees = command.Change is { Required: not null } roster
            ? roster.Required.Concat(roster.Optional ?? []).ToArray()
            : current?.Attendees.Select(item => item.Address.Email).OfType<string>().ToArray() ?? [];
        if ((command.Action == "create_event" && newAttendees.Length == 0)
            || (command.Action == "respond_meeting" && !command.Notify))
        {
            return await ApplyAsync(session, command with { Notify = false }, current, token).ConfigureAwait(false);
        }
        var startAt = command.Change?.Start ?? current?.Summary.Start;
        var endAt = command.Change?.End ?? current?.Summary.End;
        var preview = new
        {
            subject = command.Change?.Subject ?? current?.Summary.Subject, start = startAt, end = endAt,
            startJalali = startAt is { } startValue ? PersianDate.Format(MailboxReader.Local(session, startValue)) : null,
            endJalali = endAt is { } endValue ? PersianDate.Format(MailboxReader.Local(session, endValue)) : null,
            location = command.Change?.Location ?? current?.Summary.Location, attendees = newAttendees,
            response = command.Response, message = command.Note,
            before = current is null ? null : new { current.Summary.Subject, current.Summary.Start, current.Summary.End,
                current.Summary.Location, attendees = current.Attendees.Select(person => person.Address.Email) },
            after = command.Change is null ? null : new { command.Change.Subject, command.Change.Start, command.Change.End,
                command.Change.Location, bodyPreview = command.Change.Html is null ? null :
                    BodyRenderer.Render(command.Change.Html, "text", 500).Text, command.Change.ReminderMinutes,
                requiredAttendees = command.Change.Required, optionalAttendees = command.Change.Optional }
        };
        return await actions.PrepareAsync(session, command.Action, "calendar.write",
            protector.Protect(JsonSerializer.Serialize(command)), current is null ? "" : Fingerprint(current), preview,
            newAttendees.Where(MailboxReader.External).Select(address => "یک شرکت‌کننده خارج از سازمان است: " + address).ToArray(),
            token).ConfigureAwait(false);
    }

    public async Task<object> ConfirmAsync(MailboxSession session, PendingAction pending, CancellationToken token)
    {
        CalendarCommand command;
        try
        {
            command = JsonSerializer.Deserialize<CalendarCommand>(protector.Unprotect(pending.Target))
                ?? throw new ExchangeException(ExchangeFailure.PreviewChanged);
        }
        catch (CryptographicException)
        {
            throw new ExchangeException(ExchangeFailure.ConfirmationExpired);
        }
        EventDetail? current = null;
        if (command.Id is { } id)
        {
            current = await read.GetEventAsync(session.Credential, id, false, token).ConfigureAwait(false);
            if (current.Summary.ChangeKey is null || Fingerprint(current) != pending.Fingerprint)
            {
                throw new ExchangeException(ExchangeFailure.PreviewChanged);
            }
        }
        return await ApplyAsync(session, command, current, token).ConfigureAwait(false);
    }

    private async Task<EventDetail> LoadEventAsync(MailboxSession session, string id, bool invitation, string occurrence, CancellationToken token)
    {
        var item = await read.GetEventAsync(session.Credential, id, invitation, token).ConfigureAwait(false);
        return occurrence == "series" && item.ExchangeType is "Occurrence" or "Exception"
            ? await write.GetSeriesAsync(session.Credential, item.Summary.Id, token).ConfigureAwait(false)
            : item;
    }

    private async Task<object> ApplyAsync(MailboxSession session, CalendarCommand command, EventDetail? current, CancellationToken token)
    {
        try
        {
            var item = current is null ? null : new ItemVersion(current.Summary.Id, current.Summary.ChangeKey);
            switch (command.Action)
            {
                case "create_event":
                    var created = await write.CreateEventAsync(session.Credential, command.Change!, command.Notify, token).ConfigureAwait(false);
                    var eventId = await reader.ShortAsync(session, "e", created.Id, token).ConfigureAwait(false);
                    return command.Notify
                        ? new { status = "created", eventId, invitationsSent = command.Change!.Required!.Length + command.Change.Optional!.Length }
                        : (object)new { status = "created", eventId };
                case "update_event":
                    var updated = await write.UpdateEventAsync(session.Credential, item!, command.Change!, command.Notify, token).ConfigureAwait(false);
                    return new { status = "updated", eventId = await reader.ShortAsync(session, "e", updated.Id, token).ConfigureAwait(false) };
                case "cancel_event":
                    await write.CancelEventAsync(session.Credential, item!, NoteHtml(command.Note), current!.Attendees.Count > 0, token)
                        .ConfigureAwait(false);
                    return new { status = "cancelled", notified = current.Attendees.Count };
                case "respond_meeting":
                    await write.RespondAsync(session.Credential, item!, command.Response!, NoteHtml(command.Note), command.Notify, token)
                        .ConfigureAwait(false);
                    return new { status = command.Notify ? "responded" : "recorded" };
                default:
                    throw new ExchangeException(ExchangeFailure.Validation);
            }
        }
        catch (ExchangeException error) when (error.Failure == ExchangeFailure.Conflict)
        {
            throw new ExchangeException(ExchangeFailure.PreviewChanged);
        }
    }

    private static string? NoteHtml(string? value) => value is null ? null : MailboxWriter.Html(value);

    private static string[] Addresses(IEnumerable<string> values)
    {
        var addresses = values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (addresses.Any(address => !MailAddress.TryCreate(address, out var parsed)
            || !parsed.Address.Equals(address, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ExchangeException(ExchangeFailure.Validation);
        }
        return addresses;
    }

    private static string Fingerprint(EventDetail item) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(item)));
}
