using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using IcalEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace Twin.Mcp.Productivity.CalDav;

/// <summary>
/// The only place that touches Ical.Net. It turns the iCalendar text of a CalDAV resource into plain values and back,
/// so the provider and the tests never depend on the library.
/// </summary>
internal static class IcsCodec
{
    internal sealed record EventOccurrence(string Subject, DateTimeOffset StartUtc, DateTimeOffset EndUtc, bool IsAllDay, string? Location);

    /// <param name="HasOtherPeople">The event has attendees or an organiser: changing it would reach them.</param>
    /// <param name="IsRecurring">The event repeats or is one instance of a series: Twin does not change these.</param>
    internal sealed record EventFacts(string Subject, DateTimeOffset StartUtc, DateTimeOffset EndUtc, bool IsAllDay, bool HasOtherPeople, bool IsRecurring);

    internal sealed record TodoFacts(string Uid, string Title, DateOnly? Due, bool Completed);

    private static readonly TimeSpan DefaultEventLength = TimeSpan.FromHours(1);

    /// <summary>Every occurrence of every event in the resource that starts before <paramref name="toUtc"/> and ends after <paramref name="fromUtc"/>.</summary>
    public static IEnumerable<EventOccurrence> ReadEventOccurrences(string ics, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var calendar = Load(ics);
        foreach (var calendarEvent in calendar.Events)
        {
            if (calendarEvent.Start is not { } start)
            {
                continue;
            }

            var subject = calendarEvent.Summary ?? "(no title)";
            var location = string.IsNullOrWhiteSpace(calendarEvent.Location) ? null : calendarEvent.Location;
            var allDay = calendarEvent.IsAllDay;

            if (calendarEvent.RecurrenceRule is not null)
            {
                // Expand a little past the window, then keep only the occurrences that really fall in it: the library's own
                // range query treats the edges in ways that differ by version, so the window is applied here instead.
                var from = ToCalDateTime(fromUtc.AddDays(-1));
                var to = ToCalDateTime(toUtc.AddDays(1));
                var length = calendarEvent.End is { } masterEnd ? ToUtc(masterEnd) - ToUtc(start) : DefaultEventLength;
                foreach (var occurrence in calendarEvent.GetOccurrences(from).TakeWhileBefore(to))
                {
                    if (occurrence.Period.StartTime is not { } occStart)
                    {
                        continue;
                    }

                    var occStartUtc = ToUtc(occStart);
                    var occEndUtc = occStartUtc + length;
                    if (occStartUtc < toUtc && occEndUtc > fromUtc)
                    {
                        yield return new EventOccurrence(subject, occStartUtc, occEndUtc, allDay, location);
                    }
                }

                continue;
            }

            var startUtc = ToUtc(start);
            var endUtc = calendarEvent.End is { } dtEnd ? ToUtc(dtEnd) : startUtc + DefaultEventLength;
            if (startUtc < toUtc && endUtc > fromUtc)
            {
                yield return new EventOccurrence(subject, startUtc, endUtc, allDay, location);
            }
        }
    }

    /// <returns>Null when the resource holds no event.</returns>
    public static EventFacts? ReadEventFacts(string ics)
    {
        var calendar = Load(ics);
        if (calendar.Events.FirstOrDefault() is not { Start: { } start } calendarEvent)
        {
            return null;
        }

        var endUtc = calendarEvent.End is { } dtEnd ? ToUtc(dtEnd) : ToUtc(start) + DefaultEventLength;
        var hasOtherPeople = calendarEvent.Attendees is { Count: > 0 } || calendarEvent.Organizer is not null;
        var isRecurring = calendarEvent.RecurrenceRule is not null || calendarEvent.RecurrenceIdentifier is not null;
        return new EventFacts(calendarEvent.Summary ?? "(no title)", ToUtc(start), endUtc, calendarEvent.IsAllDay, hasOtherPeople, isRecurring);
    }

    public static string BuildEvent(string uid, string subject, DateTimeOffset startUtc, DateTimeOffset endUtc, string? location)
    {
        var calendarEvent = new IcalEvent
        {
            Uid = uid,
            Summary = subject,
            Start = ToCalDateTime(startUtc),
            End = ToCalDateTime(endUtc),
            DtStamp = ToCalDateTime(DateTimeOffset.UtcNow),
            Location = string.IsNullOrWhiteSpace(location) ? null : location,
        };
        return Serialize(calendarEvent);
    }

    /// <summary>Keeps every other property of the event; only its times change.</summary>
    public static string MoveEvent(string ics, DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        var calendar = Load(ics);
        var calendarEvent = calendar.Events.First();
        calendarEvent.Start = ToCalDateTime(startUtc);
        calendarEvent.End = ToCalDateTime(endUtc);
        calendarEvent.Sequence += 1;
        return Text(calendar);
    }

    public static IEnumerable<TodoFacts> ReadTodos(string ics)
    {
        foreach (var todo in Load(ics).Todos)
        {
            yield return ReadTodo(todo);
        }
    }

    /// <returns>Null when the resource holds no task.</returns>
    public static TodoFacts? ReadTodoFacts(string ics)
    {
        var todo = Load(ics).Todos.FirstOrDefault();
        return todo is null ? null : ReadTodo(todo);
    }

    public static string BuildTodo(string uid, string title, DateOnly? due)
    {
        var todo = new Todo
        {
            Uid = uid,
            Summary = title,
            DtStamp = ToCalDateTime(DateTimeOffset.UtcNow),
            Status = "NEEDS-ACTION",
            Due = due is { } date ? new CalDateTime(date.Year, date.Month, date.Day) : null,
        };
        return Serialize(todo);
    }

    public static string ApplyTodoChange(string ics, string? title, DateOnly? due, bool? completed)
    {
        var calendar = Load(ics);
        var todo = calendar.Todos.First();
        if (title is not null)
        {
            todo.Summary = title;
        }

        if (due is { } date)
        {
            todo.Due = new CalDateTime(date.Year, date.Month, date.Day);
        }

        if (completed is { } done)
        {
            todo.Status = done ? "COMPLETED" : "NEEDS-ACTION";
            todo.Completed = done ? ToCalDateTime(DateTimeOffset.UtcNow) : null;
            todo.PercentComplete = done ? 100 : 0;
        }

        return Text(calendar);
    }

    private static TodoFacts ReadTodo(Todo todo)
    {
        var completed = string.Equals(todo.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase) || todo.Completed is not null;
        var due = todo.Due is { } value ? value.Date : (DateOnly?)null;
        return new TodoFacts(todo.Uid ?? "", todo.Summary ?? "(no title)", due, completed);
    }

    private static string Serialize(ICalendarComponent component)
    {
        var calendar = new Calendar();
        calendar.Children.Add(component);
        return Text(calendar);
    }

    private static string Text(Calendar calendar) =>
        new CalendarSerializer().SerializeToString(calendar) ?? throw new InvalidOperationException("Ical.Net produced no text.");

    private static Calendar Load(string ics) =>
        Calendar.Load(ics) ?? throw new InvalidOperationException("The calendar data could not be read.");

    private static CalDateTime ToCalDateTime(DateTimeOffset utc)
    {
        var u = utc.UtcDateTime;
        return new CalDateTime(u.Year, u.Month, u.Day, u.Hour, u.Minute, u.Second, CalDateTime.UtcTzId);
    }

    private static DateTimeOffset ToUtc(CalDateTime value)
    {
        if (!value.HasTime)
        {
            return new DateTimeOffset(value.Date.Year, value.Date.Month, value.Date.Day, 0, 0, 0, TimeSpan.Zero);
        }

        return new DateTimeOffset(value.AsUtc, TimeSpan.Zero);
    }
}
