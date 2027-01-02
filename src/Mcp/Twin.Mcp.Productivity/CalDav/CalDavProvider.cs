using System.Text;
using ModelContextProtocol;

namespace Twin.Mcp.Productivity.CalDav;

/// <summary>
/// A read/write calendar and task account over CalDAV (iCloud and any standard CalDAV server). It has no email.
/// Events that repeat, that span the whole day or that involve other people are read but not changed here;
/// the tool layer adds those guards from <see cref="EventDetail"/>, and recurring events are refused below.
/// </summary>
internal sealed class CalDavProvider(CalDavClient client) : IProductivityProvider
{
    private IReadOnlyList<CalDavCalendar>? _calendars;

    public async Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
    {
        List<CalendarEvent> events = [];
        foreach (var calendar in (await CalendarsAsync(cancellationToken)).Where(c => c.HasEvents))
        {
            foreach (var resource in await client.QueryAsync(calendar.Href, "VEVENT", fromUtc, toUtc, cancellationToken))
            {
                var id = EncodeEvent(resource.Href);
                foreach (var occurrence in IcsCodec.ReadEventOccurrences(resource.Ics, fromUtc, toUtc))
                {
                    events.Add(new CalendarEvent(id, occurrence.Subject, occurrence.StartUtc, occurrence.EndUtc, occurrence.IsAllDay, occurrence.Location));
                }
            }
        }

        return events;
    }

    public async Task<EventDetail> GetEventAsync(string id, CancellationToken cancellationToken)
    {
        var resource = await client.GetAsync(DecodeEvent(id), cancellationToken);
        var facts = IcsCodec.ReadEventFacts(resource.Ics)
            ?? throw new McpException("This calendar item is not an event.");
        if (facts.IsRecurring)
        {
            throw new McpException("This event repeats, or is one occurrence of a repeating event: the user must change it in the calendar app.");
        }

        return new EventDetail(id, facts.Subject, facts.StartUtc, facts.EndUtc, facts.IsAllDay, facts.HasOtherPeople);
    }

    public async Task CreateEventAsync(string subject, DateTimeOffset startUtc, DateTimeOffset endUtc, string? location, CancellationToken cancellationToken)
    {
        var calendar = await EventCalendarAsync(cancellationToken);
        var uid = Guid.NewGuid().ToString("N");
        var ics = IcsCodec.BuildEvent(uid, subject, startUtc, endUtc, location);
        await client.PutAsync(Child(calendar.Href, uid), ics, ifMatch: null, ifNoneMatch: true, cancellationToken);
    }

    public async Task MoveEventAsync(string id, DateTimeOffset startUtc, DateTimeOffset endUtc, CancellationToken cancellationToken)
    {
        var href = DecodeEvent(id);
        var resource = await client.GetAsync(href, cancellationToken);
        await client.PutAsync(href, IcsCodec.MoveEvent(resource.Ics, startUtc, endUtc), resource.ETag, ifNoneMatch: false, cancellationToken);
    }

    public async Task CancelEventAsync(string id, CancellationToken cancellationToken)
    {
        var href = DecodeEvent(id);
        var resource = await client.GetAsync(href, cancellationToken);
        await client.DeleteAsync(href, resource.ETag, cancellationToken);
    }

    public async Task<IReadOnlyList<TaskItem>> ListTasksAsync(CancellationToken cancellationToken)
    {
        List<TaskItem> tasks = [];
        foreach (var calendar in (await CalendarsAsync(cancellationToken)).Where(c => c.HasTodos))
        {
            foreach (var resource in await client.QueryAsync(calendar.Href, "VTODO", fromUtc: null, toUtc: null, cancellationToken))
            {
                foreach (var todo in IcsCodec.ReadTodos(resource.Ics).Where(t => !t.Completed))
                {
                    tasks.Add(new TaskItem(EncodeTask(calendar.Href, resource.Href), todo.Title, calendar.DisplayName, todo.Due));
                }
            }
        }

        return tasks;
    }

    public async Task<TaskItem> CreateTaskAsync(string title, DateOnly? due, CancellationToken cancellationToken)
    {
        var calendar = await TaskCalendarAsync(cancellationToken);
        var uid = Guid.NewGuid().ToString("N");
        var href = Child(calendar.Href, uid);
        await client.PutAsync(href, IcsCodec.BuildTodo(uid, title, due), ifMatch: null, ifNoneMatch: true, cancellationToken);
        return new TaskItem(EncodeTask(calendar.Href, href), title, calendar.DisplayName, due);
    }

    public async Task<TaskItem> GetTaskAsync(string id, CancellationToken cancellationToken)
    {
        var (calendarHref, resourceHref) = DecodeTask(id);
        var resource = await client.GetAsync(resourceHref, cancellationToken);
        var facts = IcsCodec.ReadTodoFacts(resource.Ics)
            ?? throw new McpException("This calendar item is not a task.");
        var listName = (await CalendarsAsync(cancellationToken)).FirstOrDefault(c => c.Href == calendarHref)?.DisplayName ?? "Reminders";
        return new TaskItem(id, facts.Title, listName, facts.Due);
    }

    public async Task UpdateTaskAsync(string id, TaskChange change, CancellationToken cancellationToken)
    {
        var (_, resourceHref) = DecodeTask(id);
        var resource = await client.GetAsync(resourceHref, cancellationToken);
        var ics = IcsCodec.ApplyTodoChange(resource.Ics, change.Title, change.Due, change.Completed);
        await client.PutAsync(resourceHref, ics, resource.ETag, ifNoneMatch: false, cancellationToken);
    }

    // CalDAV carries no email. The read lists stay empty so that listing across every account does not fail;
    // the rest are only reached once this account is chosen, and then say plainly why they cannot run.
    public Task<IReadOnlyList<EmailSummary>> ListEmailsAsync(bool unreadOnly, int max, CancellationToken cancellationToken) => Empty<EmailSummary>();

    public Task<IReadOnlyList<EmailSummary>> SearchEmailsAsync(EmailQuery query, int max, CancellationToken cancellationToken) => Empty<EmailSummary>();

    public Task<IReadOnlyList<SentEmail>> ListSentEmailsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, int max, CancellationToken cancellationToken) => Empty<SentEmail>();

    public Task<EmailDetail> GetEmailAsync(string id, CancellationToken cancellationToken) => NoEmail<EmailDetail>();

    public Task<byte[]?> GetAttachmentAsync(string emailId, EmailAttachment attachment, CancellationToken cancellationToken) => NoEmail<byte[]?>();

    public Task SendEmailAsync(string to, string subject, string body, CancellationToken cancellationToken) => NoEmail();

    public Task<ReplyTarget> GetReplyTargetAsync(string id, CancellationToken cancellationToken) => NoEmail<ReplyTarget>();

    public Task ReplyAsync(string id, string body, CancellationToken cancellationToken) => NoEmail();

    public Task CreateDraftAsync(string? to, string subject, string body, CancellationToken cancellationToken) => NoEmail();

    public Task DraftReplyAsync(string id, string body, CancellationToken cancellationToken) => NoEmail();

    private async Task<IReadOnlyList<CalDavCalendar>> CalendarsAsync(CancellationToken cancellationToken) =>
        _calendars ??= await client.DiscoverAsync(cancellationToken);

    private async Task<CalDavCalendar> EventCalendarAsync(CancellationToken cancellationToken) =>
        (await CalendarsAsync(cancellationToken)).FirstOrDefault(c => c.HasEvents)
        ?? throw new McpException("This account has no calendar that accepts events.");

    private async Task<CalDavCalendar> TaskCalendarAsync(CancellationToken cancellationToken) =>
        (await CalendarsAsync(cancellationToken)).FirstOrDefault(c => c.HasTodos)
        ?? throw new McpException("This account has no reminders list.");

    private static Uri Child(Uri collection, string uid)
    {
        var baseHref = collection.AbsoluteUri.EndsWith('/') ? collection.AbsoluteUri : collection.AbsoluteUri + "/";
        return new Uri(baseHref + uid + ".ics");
    }

    private static string EncodeEvent(Uri href) => Encode(href.AbsoluteUri);

    private static Uri DecodeEvent(string id) => new(Decode(id));

    private static string EncodeTask(Uri calendar, Uri resource) => Encode(calendar.AbsoluteUri) + "/" + Encode(resource.AbsoluteUri);

    private static (Uri Calendar, Uri Resource) DecodeTask(string id)
    {
        var parts = id.Split('/');
        if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
        {
            throw new McpException("This is not a task id: call list_tasks and use the id it returns.");
        }

        return (new Uri(Decode(parts[0])), new Uri(Decode(parts[1])));
    }

    private static string Encode(string value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Decode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
    }

    private static Task<IReadOnlyList<T>> Empty<T>() => Task.FromResult<IReadOnlyList<T>>([]);

    private static Task<T> NoEmail<T>() => throw new McpException("This is a calendar account (CalDAV): it has no email.");

    private static Task NoEmail() => throw new McpException("This is a calendar account (CalDAV): it has no email.");
}
