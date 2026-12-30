using System.Globalization;
using System.Net.Mail;
using Google.Apis.Calendar.v3;
using Google.Apis.Calendar.v3.Data;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Tasks.v1;
using GoogleTask = Google.Apis.Tasks.v1.Data.Task;

namespace Twin.Mcp.Productivity.Google;

/// <summary>Gmail, Google Calendar (primary calendar) and Google Tasks of one account.</summary>
public sealed class GoogleProvider(GmailService gmail, CalendarService calendar, TasksService tasks, TimeZoneInfo timeZone)
    : IProductivityProvider, ICalendarWriter, IDraftWriter
{
    private const string DefaultTaskList = "@default";
    private const int MaxPageSize = 100;
    private const string Untitled = "(untitled)";

    public async Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
    {
        var request = calendar.Events.List("primary");
        request.TimeMinDateTimeOffset = fromUtc;
        request.TimeMaxDateTimeOffset = toUtc;
        request.SingleEvents = true;
        request.OrderBy = EventsResource.ListRequest.OrderByEnum.StartTime;
        request.MaxResults = 100;
        var events = await request.ExecuteAsync(cancellationToken);

        return [.. (events.Items ?? []).Select(e => new CalendarEvent(
            e.Id ?? "",
            e.Summary ?? Untitled,
            ToUtc(e.Start),
            ToUtc(e.End),
            e.Start?.Date is not null,
            string.IsNullOrWhiteSpace(e.Location) ? null : e.Location))];
    }

    public async Task<EventDetail> GetEventAsync(string id, CancellationToken cancellationToken)
    {
        var e = await calendar.Events.Get("primary", id).ExecuteAsync(cancellationToken);
        return new EventDetail(
            e.Id,
            e.Summary ?? Untitled,
            ToUtc(e.Start),
            ToUtc(e.End),
            e.Start?.Date is not null,
            (e.Organizer is not null && e.Organizer.Self != true) || (e.Attendees?.Any(a => a.Self != true) ?? false));
    }

    public Task CreateEventAsync(string subject, DateTimeOffset startUtc, DateTimeOffset endUtc, string? location, CancellationToken cancellationToken) =>
        calendar.Events.Insert(new Event { Summary = subject, Location = location, Start = At(startUtc), End = At(endUtc) }, "primary")
            .ExecuteAsync(cancellationToken);

    public Task CancelEventAsync(string id, CancellationToken cancellationToken) =>
        calendar.Events.Delete("primary", id).ExecuteAsync(cancellationToken);

    public Task MoveEventAsync(string id, DateTimeOffset startUtc, DateTimeOffset endUtc, CancellationToken cancellationToken) =>
        calendar.Events.Patch(new Event { Start = At(startUtc), End = At(endUtc) }, "primary", id).ExecuteAsync(cancellationToken);

    private static EventDateTime At(DateTimeOffset utc) => new() { DateTimeDateTimeOffset = utc };

    public async Task<IReadOnlyList<EmailSummary>> ListEmailsAsync(bool unreadOnly, int max, CancellationToken cancellationToken)
    {
        var request = gmail.Users.Messages.List("me");
        request.LabelIds = "INBOX";
        request.MaxResults = max;
        if (unreadOnly)
        {
            request.Q = "is:unread";
        }

        return await SummariesAsync(request, cancellationToken);
    }

    private async Task<IReadOnlyList<EmailSummary>> SummariesAsync(UsersResource.MessagesResource.ListRequest request, CancellationToken cancellationToken)
    {
        var page = await request.ExecuteAsync(cancellationToken);
        List<EmailSummary> result = [];
        foreach (var item in page.Messages ?? [])
        {
            var get = gmail.Users.Messages.Get("me", item.Id);
            get.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Metadata;
            get.MetadataHeaders = new[] { "From", "Subject" };
            var message = await get.ExecuteAsync(cancellationToken);
            result.Add(new EmailSummary(
                message.Id,
                Header(message, "From"),
                Header(message, "Subject"),
                Received(message),
                !(message.LabelIds?.Contains("UNREAD") ?? false),
                message.Snippet ?? ""));
        }

        return result;
    }

    public Task<IReadOnlyList<EmailSummary>> SearchEmailsAsync(EmailQuery query, int max, CancellationToken cancellationToken)
    {
        List<string> terms = [.. query.Words];
        if (query.From.Count > 0)
        {
            terms.Add($"from:({string.Join(' ', query.From)})");
        }

        // Seconds, because Gmail reads a plain date in its own time zone.
        if (query.Since is { } since)
        {
            terms.Add($"after:{Midnight(since).ToUnixTimeSeconds()}");
        }

        if (query.Until is { } until)
        {
            terms.Add($"before:{Midnight(until.AddDays(1)).ToUnixTimeSeconds()}");
        }

        var request = gmail.Users.Messages.List("me");
        request.Q = string.Join(' ', [.. terms, "-in:sent", "-in:drafts"]);
        request.MaxResults = max;
        return SummariesAsync(request, cancellationToken);
    }

    public async Task<EmailDetail> GetEmailAsync(string id, CancellationToken cancellationToken)
    {
        var get = gmail.Users.Messages.Get("me", id);
        get.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Full;
        var message = await get.ExecuteAsync(cancellationToken);
        return new EmailDetail(
            message.Id,
            Header(message, "From"),
            Header(message, "Subject"),
            Received(message),
            GoogleMime.ExtractPlainText(message.Payload) ?? message.Snippet ?? "",
            [.. GoogleMime.Attachments(message.Payload)]);
    }

    public async Task<byte[]?> GetAttachmentAsync(string emailId, EmailAttachment attachment, CancellationToken cancellationToken) =>
        attachment.Content ?? GoogleMime.FromBase64Url((await gmail.Users.Messages.Attachments.Get("me", emailId, attachment.Id).ExecuteAsync(cancellationToken)).Data);

    public async Task<IReadOnlyList<SentEmail>> ListSentEmailsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, int max, CancellationToken cancellationToken)
    {
        List<SentEmail> result = [];
        string? pageToken = null;
        do
        {
            var request = gmail.Users.Messages.List("me");
            request.LabelIds = "SENT";
            request.Q = $"after:{fromUtc.ToUnixTimeSeconds()} before:{toUtc.ToUnixTimeSeconds()}";
            request.MaxResults = Math.Min(max - result.Count, MaxPageSize);
            request.PageToken = pageToken;
            var page = await request.ExecuteAsync(cancellationToken);
            foreach (var item in page.Messages ?? [])
            {
                if (result.Count >= max)
                {
                    break;
                }

                var get = gmail.Users.Messages.Get("me", item.Id);
                get.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Full;
                var message = await get.ExecuteAsync(cancellationToken);
                // Never the preview: it runs the user's words and the quoted ones together, and nothing could tell them apart.
                result.Add(new SentEmail(message.Id, Received(message), Header(message, "Subject"), GoogleMime.ExtractPlainText(message.Payload) ?? ""));
            }

            pageToken = page.NextPageToken;
        }
        while (pageToken is not null && result.Count < max);

        return result;
    }

    public Task SendEmailAsync(string to, string subject, string body, CancellationToken cancellationToken) =>
        gmail.Users.Messages.Send(new Message { Raw = GoogleMime.BuildRawMessage(to, subject, body) }, "me").ExecuteAsync(cancellationToken);

    public Task CreateDraftAsync(string? to, string subject, string body, CancellationToken cancellationToken) =>
        gmail.Users.Drafts.Create(new Draft { Message = new Message { Raw = GoogleMime.BuildRawMessage(to, subject, body) } }, "me").ExecuteAsync(cancellationToken);

    public async Task<ReplyTarget> GetReplyTargetAsync(string id, CancellationToken cancellationToken) => ToReplyTarget(await GetHeadersAsync(id, cancellationToken));

    public async Task ReplyAsync(string id, string body, CancellationToken cancellationToken) =>
        await gmail.Users.Messages.Send(await BuildReplyAsync(id, body, cancellationToken), "me").ExecuteAsync(cancellationToken);

    public async Task DraftReplyAsync(string id, string body, CancellationToken cancellationToken) =>
        await gmail.Users.Drafts.Create(new Draft { Message = await BuildReplyAsync(id, body, cancellationToken) }, "me").ExecuteAsync(cancellationToken);

    private Task<Message> GetHeadersAsync(string id, CancellationToken cancellationToken)
    {
        var get = gmail.Users.Messages.Get("me", id);
        get.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Metadata;
        return get.ExecuteAsync(cancellationToken);
    }

    private static ReplyTarget ToReplyTarget(Message message)
    {
        var header = Header(message, "Reply-To") is { Length: > 0 } replyTo ? replyTo : Header(message, "From");
        return new(MailAddress.TryCreate(header, out var address) ? address.Address : null, Header(message, "Subject"));
    }

    private async Task<Message> BuildReplyAsync(string id, string body, CancellationToken cancellationToken)
    {
        var original = await GetHeadersAsync(id, cancellationToken);
        var target = ToReplyTarget(original);
        var subject = target.Subject.StartsWith("Re:", StringComparison.OrdinalIgnoreCase) ? target.Subject : "Re: " + target.Subject;
        var raw = GoogleMime.BuildRawMessage(
            target.To ?? throw new InvalidOperationException("The email has no single address to answer."), subject, body,
            GoogleMime.MessageIds(Header(original, "Message-ID")), GoogleMime.MessageIds(Header(original, "References")));
        return new Message { ThreadId = original.ThreadId, Raw = raw };
    }

    public async Task<IReadOnlyList<TaskItem>> ListTasksAsync(CancellationToken cancellationToken)
    {
        var lists = await tasks.Tasklists.List().ExecuteAsync(cancellationToken);
        List<TaskItem> items = [];
        foreach (var list in lists.Items ?? [])
        {
            var request = tasks.Tasks.List(list.Id);
            request.ShowCompleted = false;
            request.MaxResults = 100;
            var page = await request.ExecuteAsync(cancellationToken);
            items.AddRange((page.Items ?? []).Select(t => ToTaskItem(t, list.Id, list.Title ?? "")));
        }

        return items;
    }

    public async Task<TaskItem> CreateTaskAsync(string title, DateOnly? due, CancellationToken cancellationToken)
    {
        var list = await tasks.Tasklists.Get(DefaultTaskList).ExecuteAsync(cancellationToken);
        var created = await tasks.Tasks.Insert(new GoogleTask
        {
            Title = title,
            Due = DueText(due),
        }, list.Id).ExecuteAsync(cancellationToken);
        return ToTaskItem(created, list.Id, list.Title ?? "");
    }

    public async Task<TaskItem> GetTaskAsync(string id, CancellationToken cancellationToken)
    {
        var (list, task) = SplitTaskId(id);
        return ToTaskItem(await tasks.Tasks.Get(list, task).ExecuteAsync(cancellationToken), list, "");
    }

    public Task UpdateTaskAsync(string id, TaskChange change, CancellationToken cancellationToken)
    {
        var (list, task) = SplitTaskId(id);
        return tasks.Tasks.Patch(new GoogleTask
        {
            Title = change.Title,
            Due = DueText(change.Due),
            Status = change.Completed switch { true => "completed", false => "needsAction", null => null },
        }, list, task).ExecuteAsync(cancellationToken);
    }

    private static (string List, string Task) SplitTaskId(string id) => id.Split('/') is [var list, var task] ? (list, task) : throw new ArgumentException("Not a task id.", nameof(id));

    // Google Tasks keeps only the date part of "due". DateOnly refuses any format with a time in it, so the time is added as text.
    private static string? DueText(DateOnly? due) => due is { } day ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00.000Z" : null;

    private static TaskItem ToTaskItem(GoogleTask task, string listId, string listName) =>
        new($"{listId}/{task.Id}", task.Title ?? "", listName,
            task.Due is { Length: >= 10 } due ? DateOnly.ParseExact(due[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture) : null);

    private DateTimeOffset ToUtc(EventDateTime? value)
    {
        if (value?.DateTimeDateTimeOffset is { } dateTime)
        {
            return dateTime.ToUniversalTime();
        }

        if (value?.Date is { } date)
        {
            // All-day event: midnight in the user's time zone.
            return Midnight(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        return DateTimeOffset.MinValue;
    }

    /// <summary>The start of a day in the user's time zone, in UTC.</summary>
    private DateTimeOffset Midnight(DateOnly day)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, timeZone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    private static string Header(Message message, string name) =>
        message.Payload?.Headers?.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value ?? "";

    private static DateTimeOffset Received(Message message) =>
        message.InternalDate is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : DateTimeOffset.MinValue;
}
