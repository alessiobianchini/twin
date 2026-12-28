using Microsoft.Graph;
using Microsoft.Graph.Me.SendMail;
using Microsoft.Graph.Models;

namespace Twin.Mcp.Productivity.Microsoft;

/// <summary>Microsoft 365 / Outlook.com account through Microsoft Graph (delegated permissions).</summary>
public sealed class GraphProvider(GraphServiceClient graph) : IProductivityProvider
{
    // Ask Graph for UTC so every DateTimeTimeZone value can be parsed the same way.
    private const string PreferUtc = "outlook.timezone=\"UTC\"";

    public async Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
    {
        var page = await graph.Me.CalendarView.GetAsync(request =>
        {
            request.QueryParameters.StartDateTime = fromUtc.UtcDateTime.ToString("o");
            request.QueryParameters.EndDateTime = toUtc.UtcDateTime.ToString("o");
            request.QueryParameters.Select = ["subject", "start", "end", "isAllDay", "location"];
            request.QueryParameters.Orderby = ["start/dateTime"];
            request.QueryParameters.Top = 100;
            request.Headers.Add("Prefer", PreferUtc);
        }, cancellationToken);

        return [.. (page?.Value ?? []).Select(e => new CalendarEvent(
            e.Subject ?? "(untitled)",
            ParseUtc(e.Start),
            ParseUtc(e.End),
            e.IsAllDay ?? false,
            string.IsNullOrWhiteSpace(e.Location?.DisplayName) ? null : e.Location.DisplayName))];
    }

    public async Task<IReadOnlyList<EmailSummary>> ListEmailsAsync(bool unreadOnly, int max, CancellationToken cancellationToken)
    {
        var page = await graph.Me.MailFolders["inbox"].Messages.GetAsync(request =>
        {
            request.QueryParameters.Top = max;
            request.QueryParameters.Select = ["id", "from", "subject", "receivedDateTime", "isRead", "bodyPreview"];
            request.QueryParameters.Orderby = ["receivedDateTime desc"];
            if (unreadOnly)
            {
                request.QueryParameters.Filter = "isRead eq false";
            }
        }, cancellationToken);

        return [.. (page?.Value ?? []).Select(m => new EmailSummary(
            m.Id!,
            Sender(m),
            m.Subject ?? "",
            m.ReceivedDateTime ?? DateTimeOffset.MinValue,
            m.IsRead ?? false,
            m.BodyPreview ?? ""))];
    }

    public async Task<EmailDetail> GetEmailAsync(string id, CancellationToken cancellationToken)
    {
        var message = await graph.Me.Messages[id].GetAsync(request =>
        {
            request.QueryParameters.Select = ["id", "from", "subject", "receivedDateTime", "body"];
            request.Headers.Add("Prefer", "outlook.body-content-type=\"text\"");
        }, cancellationToken) ?? throw new InvalidOperationException($"Email {id} not found.");

        return new EmailDetail(message.Id!, Sender(message), message.Subject ?? "", message.ReceivedDateTime ?? DateTimeOffset.MinValue, message.Body?.Content ?? "");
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
            items.AddRange((tasks?.Value ?? []).Select(t => ToTaskItem(t, list.DisplayName ?? "")));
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
            DueDateTime = due is { } d ? new DateTimeTimeZone { DateTime = d.ToString("yyyy-MM-dd") + "T00:00:00", TimeZone = "UTC" } : null,
        }, cancellationToken: cancellationToken) ?? throw new InvalidOperationException("Graph returned no task.");

        return ToTaskItem(created, target.DisplayName ?? "");
    }

    private static TaskItem ToTaskItem(TodoTask task, string listName) =>
        new(task.Id!, task.Title ?? "", listName, task.DueDateTime?.DateTime is { } due ? DateOnly.FromDateTime(DateTime.Parse(due)) : null);

    private static string Sender(Message message) =>
        message.From?.EmailAddress is { } from ? $"{from.Name} <{from.Address}>" : "";

    private static DateTimeOffset ParseUtc(DateTimeTimeZone? value) =>
        value?.DateTime is { } text
            ? new DateTimeOffset(DateTime.SpecifyKind(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc))
            : DateTimeOffset.MinValue;
}
