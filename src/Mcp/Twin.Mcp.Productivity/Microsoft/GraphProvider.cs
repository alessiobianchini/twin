using Microsoft.Graph;
using Microsoft.Graph.Me.SendMail;
using Microsoft.Graph.Models;

namespace Twin.Mcp.Productivity.Microsoft;

/// <summary>Microsoft 365 / Outlook.com account through Microsoft Graph (delegated permissions).</summary>
public sealed class GraphProvider(GraphServiceClient graph) : IProductivityProvider
{
    private const int MaxPageSize = 50;
    private const string Untitled = "(untitled)";
    private static readonly string[] SummaryFields = ["id", "from", "subject", "receivedDateTime", "isRead", "bodyPreview"];

    // Ask Graph for UTC so every DateTimeTimeZone value can be parsed the same way.
    private const string PreferUtc = "outlook.timezone=\"UTC\"";

    public async Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
    {
        var page = await graph.Me.CalendarView.GetAsync(request =>
        {
            request.QueryParameters.StartDateTime = fromUtc.UtcDateTime.ToString("o");
            request.QueryParameters.EndDateTime = toUtc.UtcDateTime.ToString("o");
            request.QueryParameters.Select = ["id", "subject", "start", "end", "isAllDay", "location"];
            request.QueryParameters.Orderby = ["start/dateTime"];
            request.QueryParameters.Top = 100;
            request.Headers.Add("Prefer", PreferUtc);
        }, cancellationToken);

        return [.. (page?.Value ?? []).Select(e => new CalendarEvent(
            e.Id ?? "",
            e.Subject ?? Untitled,
            ParseUtc(e.Start),
            ParseUtc(e.End),
            e.IsAllDay ?? false,
            string.IsNullOrWhiteSpace(e.Location?.DisplayName) ? null : e.Location.DisplayName))];
    }

    public async Task<EventDetail> GetEventAsync(string id, CancellationToken cancellationToken)
    {
        var e = await graph.Me.Events[id].GetAsync(request =>
        {
            request.QueryParameters.Select = ["id", "subject", "start", "end", "isAllDay", "isOrganizer", "attendees"];
            request.Headers.Add("Prefer", PreferUtc);
        }, cancellationToken) ?? throw new InvalidOperationException($"Event {id} not found.");

        return new EventDetail(id, e.Subject ?? Untitled, ParseUtc(e.Start), ParseUtc(e.End), e.IsAllDay ?? false,
            e.IsOrganizer != true || e.Attendees is { Count: > 0 });
    }

    public Task CreateEventAsync(string subject, DateTimeOffset startUtc, DateTimeOffset endUtc, string? location, CancellationToken cancellationToken)
    {
        var created = new Event { Subject = subject, Start = At(startUtc), End = At(endUtc) };
        if (location is not null)
        {
            created.Location = new Location { DisplayName = location };
        }

        return graph.Me.Events.PostAsync(created, cancellationToken: cancellationToken);
    }

    public Task CancelEventAsync(string id, CancellationToken cancellationToken) =>
        graph.Me.Events[id].DeleteAsync(cancellationToken: cancellationToken);

    public Task MoveEventAsync(string id, DateTimeOffset startUtc, DateTimeOffset endUtc, CancellationToken cancellationToken) =>
        graph.Me.Events[id].PatchAsync(new Event { Start = At(startUtc), End = At(endUtc) }, cancellationToken: cancellationToken);

    private static DateTimeTimeZone At(DateTimeOffset utc) =>
        new() { DateTime = utc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), TimeZone = "UTC" };

    public async Task<IReadOnlyList<EmailSummary>> ListEmailsAsync(bool unreadOnly, int max, CancellationToken cancellationToken)
    {
        var page = await graph.Me.MailFolders["inbox"].Messages.GetAsync(request =>
        {
            request.QueryParameters.Top = max;
            request.QueryParameters.Select = SummaryFields;
            request.QueryParameters.Orderby = ["receivedDateTime desc"];
            if (unreadOnly)
            {
                request.QueryParameters.Filter = "isRead eq false";
            }
        }, cancellationToken);

        return Summaries(page);
    }

    public async Task<IReadOnlyList<EmailSummary>> SearchEmailsAsync(EmailQuery query, int max, CancellationToken cancellationToken)
    {
        List<string> terms = [.. query.Words, .. query.From.Select(word => $"from:{word}")];
        if (query.Since is { } since)
        {
            terms.Add($"received>={Day(since)}");
        }

        if (query.Until is { } until)
        {
            terms.Add($"received<={Day(until)}");
        }

        // Only the inbox: Graph cannot leave the sent mail out of a search of the whole mailbox. Results come newest first.
        var page = await graph.Me.MailFolders["inbox"].Messages.GetAsync(request =>
        {
            request.QueryParameters.Search = $"\"{string.Join(" AND ", terms)}\"";
            request.QueryParameters.Top = max;
            request.QueryParameters.Select = SummaryFields;
        }, cancellationToken);

        return Summaries(page);
    }

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static IReadOnlyList<EmailSummary> Summaries(MessageCollectionResponse? page) =>
        [.. (page?.Value ?? []).Select(m => new EmailSummary(
            m.Id!,
            Sender(m),
            m.Subject ?? "",
            m.ReceivedDateTime ?? DateTimeOffset.MinValue,
            m.IsRead ?? false,
            m.BodyPreview ?? ""))];

    public async Task<EmailDetail> GetEmailAsync(string id, CancellationToken cancellationToken)
    {
        var message = await graph.Me.Messages[id].GetAsync(request =>
        {
            request.QueryParameters.Select = ["id", "from", "subject", "receivedDateTime", "body", "hasAttachments"];
            request.Headers.Add("Prefer", "outlook.body-content-type=\"text\"");
        }, cancellationToken) ?? throw new InvalidOperationException($"Email {id} not found.");

        return new EmailDetail(message.Id!, Sender(message), message.Subject ?? "", message.ReceivedDateTime ?? DateTimeOffset.MinValue, message.Body?.Content ?? "",
            message.HasAttachments == true ? await AttachmentsAsync(id, cancellationToken) : []);
    }

    public async Task<byte[]?> GetAttachmentAsync(string emailId, EmailAttachment attachment, CancellationToken cancellationToken) =>
        (await graph.Me.Messages[emailId].Attachments[attachment.Id].GetAsync(cancellationToken: cancellationToken) as FileAttachment)?.ContentBytes;

    private async Task<IReadOnlyList<EmailAttachment>> AttachmentsAsync(string emailId, CancellationToken cancellationToken)
    {
        var page = await graph.Me.Messages[emailId].Attachments.GetAsync(
            request => request.QueryParameters.Select = ["id", "name", "contentType", "size", "isInline"], cancellationToken);
        return [.. (page?.Value ?? [])
            .Where(a => a.IsInline != true || a.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
            .Select(a => new EmailAttachment(a.Id!, a.Name ?? "", a.ContentType ?? "", a.Size ?? 0))];
    }

    public async Task<IReadOnlyList<SentEmail>> ListSentEmailsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, int max, CancellationToken cancellationToken)
    {
        const string Format = "yyyy-MM-dd'T'HH:mm:ss'Z'";
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var messages = graph.Me.MailFolders["sentitems"].Messages;
        var page = await messages.GetAsync(request =>
        {
            request.QueryParameters.Top = Math.Min(max, MaxPageSize);
            request.QueryParameters.Select = ["id", "subject", "sentDateTime", "body"];
            request.QueryParameters.Orderby = ["sentDateTime desc"];
            request.QueryParameters.Filter =
                $"sentDateTime ge {fromUtc.UtcDateTime.ToString(Format, invariant)} and sentDateTime lt {toUtc.UtcDateTime.ToString(Format, invariant)}";
            request.Headers.Add("Prefer", "outlook.body-content-type=\"text\"");
        }, cancellationToken);

        List<SentEmail> result = [];
        while (page is not null)
        {
            foreach (var m in page.Value ?? [])
            {
                if (result.Count < max)
                {
                    result.Add(new SentEmail(m.Id!, m.SentDateTime ?? DateTimeOffset.MinValue, m.Subject ?? "", m.Body?.Content ?? ""));
                }
            }

            if (result.Count >= max || page.OdataNextLink is not { Length: > 0 } next)
            {
                break;
            }

            page = await messages.WithUrl(next).GetAsync(request => request.Headers.Add("Prefer", "outlook.body-content-type=\"text\""), cancellationToken);
        }

        return result;
    }

    public Task SendEmailAsync(string to, string subject, string body, CancellationToken cancellationToken) =>
        graph.Me.SendMail.PostAsync(new SendMailPostRequestBody
        {
            Message = new Message
            {
                Subject = subject,
                Body = new ItemBody { ContentType = BodyType.Text, Content = body },
                ToRecipients = [new Recipient { EmailAddress = new EmailAddress { Address = to } }],
            },
            SaveToSentItems = true,
        }, cancellationToken: cancellationToken);

    public async Task<ReplyTarget> GetReplyTargetAsync(string id, CancellationToken cancellationToken)
    {
        var message = await graph.Me.Messages[id].GetAsync(request => request.QueryParameters.Select = ["id", "from", "replyTo", "subject"], cancellationToken)
            ?? throw new InvalidOperationException($"Email {id} not found.");
        var to = message.ReplyTo is { Count: > 0 } replyTo ? (replyTo.Count == 1 ? replyTo[0] : null) : message.From;
        return new(to?.EmailAddress?.Address, message.Subject ?? "");
    }

    // Graph addresses the answer itself, by the same rule: Reply-To, or the sender.
    public Task ReplyAsync(string id, string body, CancellationToken cancellationToken) =>
        graph.Me.Messages[id].Reply.PostAsync(new global::Microsoft.Graph.Me.Messages.Item.Reply.ReplyPostRequestBody
        {
            Message = new Message { Body = new ItemBody { ContentType = BodyType.Text, Content = body } },
        }, cancellationToken: cancellationToken);

    // A message posted to the mailbox is a draft until it is sent.
    public Task CreateDraftAsync(string? to, string subject, string body, CancellationToken cancellationToken) =>
        graph.Me.Messages.PostAsync(new Message
        {
            Subject = subject,
            Body = new ItemBody { ContentType = BodyType.Text, Content = body },
            ToRecipients = to is null ? [] : [new Recipient { EmailAddress = new EmailAddress { Address = to } }],
        }, cancellationToken: cancellationToken);

    public Task DraftReplyAsync(string id, string body, CancellationToken cancellationToken) =>
        graph.Me.Messages[id].CreateReply.PostAsync(new global::Microsoft.Graph.Me.Messages.Item.CreateReply.CreateReplyPostRequestBody
        {
            Message = new Message { Body = new ItemBody { ContentType = BodyType.Text, Content = body } },
        }, cancellationToken: cancellationToken);

    public async Task<IReadOnlyList<TaskItem>> ListTasksAsync(CancellationToken cancellationToken)
    {
        var lists = await graph.Me.Todo.Lists.GetAsync(cancellationToken: cancellationToken);
        List<TaskItem> items = [];
        foreach (var list in lists?.Value ?? [])
        {
            var tasks = await graph.Me.Todo.Lists[list.Id].Tasks.GetAsync(request =>
            {
                request.QueryParameters.Filter = "status ne 'completed'";
                request.QueryParameters.Top = 100;
            }, cancellationToken);
            items.AddRange((tasks?.Value ?? []).Select(t => ToTaskItem(t, list.Id!, list.DisplayName ?? "")));
        }

        return items;
    }

    public async Task<TaskItem> CreateTaskAsync(string title, DateOnly? due, CancellationToken cancellationToken)
    {
        var lists = await graph.Me.Todo.Lists.GetAsync(cancellationToken: cancellationToken);
        var target = lists?.Value?.FirstOrDefault(l => l.WellknownListName == WellknownListName.DefaultList)
            ?? lists?.Value?.FirstOrDefault()
            ?? throw new InvalidOperationException("The account has no task list.");

        var created = await graph.Me.Todo.Lists[target.Id].Tasks.PostAsync(new TodoTask
        {
            Title = title,
            DueDateTime = due is { } d ? DueTime(d) : null,
        }, cancellationToken: cancellationToken) ?? throw new InvalidOperationException("Graph returned no task.");

        return ToTaskItem(created, target.Id!, target.DisplayName ?? "");
    }

    public async Task<TaskItem> GetTaskAsync(string id, CancellationToken cancellationToken)
    {
        var (list, task) = SplitTaskId(id);
        var found = await graph.Me.Todo.Lists[list].Tasks[task].GetAsync(cancellationToken: cancellationToken) ?? throw new InvalidOperationException("Graph returned no task.");
        return ToTaskItem(found, list, "");
    }

    public Task UpdateTaskAsync(string id, TaskChange change, CancellationToken cancellationToken)
    {
        var (list, task) = SplitTaskId(id);
        // Graph sends every property that was set, null ones too: set only what changes.
        var body = new TodoTask();
        if (change.Title is { } title)
        {
            body.Title = title;
        }

        if (change.Due is { } due)
        {
            body.DueDateTime = DueTime(due);
        }

        if (change.Completed is { } completed)
        {
            body.Status = completed ? global::Microsoft.Graph.Models.TaskStatus.Completed : global::Microsoft.Graph.Models.TaskStatus.NotStarted;
        }

        return graph.Me.Todo.Lists[list].Tasks[task].PatchAsync(body, cancellationToken: cancellationToken);
    }

    private static (string List, string Task) SplitTaskId(string id) => id.Split('/') is [var list, var task] ? (list, task) : throw new ArgumentException("Not a task id.", nameof(id));

    private static DateTimeTimeZone DueTime(DateOnly day) =>
        new() { DateTime = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + "T00:00:00", TimeZone = "UTC" };

    private static TaskItem ToTaskItem(TodoTask task, string listId, string listName) =>
        new($"{listId}/{task.Id}", task.Title ?? "", listName, task.DueDateTime?.DateTime is { } due ? DateOnly.FromDateTime(DateTime.Parse(due)) : null);

    private static string Sender(Message message) =>
        message.From?.EmailAddress is { } from ? $"{from.Name} <{from.Address}>" : "";

    private static DateTimeOffset ParseUtc(DateTimeTimeZone? value) =>
        value?.DateTime is { } text
            ? new DateTimeOffset(DateTime.SpecifyKind(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc))
            : DateTimeOffset.MinValue;
}
