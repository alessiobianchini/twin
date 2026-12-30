using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Twin.Mcp.Productivity;

/// <summary>
/// MCP tools over every linked account. The annotations drive the Brain's policy (ADR-0001, Security):
/// ReadOnly → read; not ReadOnly and Destructive → dangerous (confirmation); otherwise write.
/// OpenWorld on a read tool marks its output as untrusted external content.
/// </summary>
[McpServerToolType]
public sealed class ProductivityTools(IAccountRegistry registry, IOptions<ProductivityOptions> options, TimeProvider time, ILogger<ProductivityTools>? logger = null)
{
    private const int MaxDays = 31;
    private const int MaxEmails = 50;
    public const long MaxAttachmentBytes = 10_000_000;
    public const int MaxSentEmails = 200;
    public const int MaxSentBodyChars = 20_000;
    private static readonly TimeSpan SentEmailsTimeout = TimeSpan.FromSeconds(90); // under the 100 seconds the Brain's HTTP client waits
    private const string DateFormat = "yyyy-MM-dd";
    private static readonly string[] LocalTimeFormats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"];
    private static readonly TimeSpan DefaultEventLength = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    [McpServerTool(Name = "list_accounts", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Lists the linked email/calendar/task accounts.")]
    public async Task<string> ListAccountsAsync(CancellationToken cancellationToken = default) =>
        Serialize(await registry.ListAsync(cancellationToken));

    [McpServerTool(Name = "list_events", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Lists calendar events of the linked accounts for one or more days, in the user's time zone.")]
    public async Task<string> ListEventsAsync(
        [Description("First day, yyyy-MM-dd. Default: today.")] string? startDate = null,
        [Description("Number of days, 1-31. Default: 1.")] int days = 1,
        [Description("Account name. Default: all accounts.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        if (days is < 1 or > MaxDays)
        {
            throw new McpException($"days must be between 1 and {MaxDays}.");
        }

        var firstDay = startDate is null ? Today() : ParseDate(startDate, nameof(startDate));
        var fromUtc = LocalMidnightUtc(firstDay);
        var toUtc = LocalMidnightUtc(firstDay.AddDays(days));

        var results = await ForEachAccountAsync(account, (provider, ct) => provider.ListEventsAsync(fromUtc, toUtc, ct), cancellationToken);
        return Serialize(results
            .SelectMany(r => r.Items.Select(e => new
            {
                account = r.Account.Name,
                id = e.Id,
                subject = e.Subject,
                start = Local(e.Start),
                end = Local(e.End),
                allDay = e.IsAllDay,
                location = e.Location,
                sortKey = e.Start,
            }))
            .OrderBy(e => e.sortKey)
            .Select(e => new { e.account, e.id, e.subject, e.start, e.end, e.allDay, e.location }));
    }

    [McpServerTool(Name = "create_event", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Creates an event in the calendar of one linked Google account. It invites nobody. For tomorrow or a weekday, get the current date first.")]
    public async Task<string> CreateEventAsync(
        [Description("Title.")] string subject,
        [Description("Start in the user's time zone, yyyy-MM-ddTHH:mm.")] string start,
        [Description("End in the user's time zone, yyyy-MM-ddTHH:mm. Default: one hour after the start.")] string? end = null,
        [Description("Place. Optional.")] string? location = null,
        [Description("Account. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new McpException("subject must not be empty.");
        }

        var startUtc = ParseLocalTime(start, nameof(start));
        var endUtc = end is null ? startUtc + DefaultEventLength : ParseLocalTime(end, nameof(end));
        RequireOrder(startUtc, endUtc);

        var (target, writer) = await CalendarWriterAsync(account, cancellationToken);
        await CallAsync(target, async () =>
        {
            await writer.CreateEventAsync(subject, startUtc, endUtc, location, cancellationToken);
            return true;
        });
        return $"Event '{subject}' created in '{target.Name}': {Local(startUtc)} to {Local(endUtc)}.";
    }

    [McpServerTool(Name = "move_event", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true)]
    [Description("Moves an event of a linked Google account to another time. Get its id and title from list_events first.")]
    public async Task<string> MoveEventAsync(
        [Description("Event id, as returned by list_events.")] string id,
        [Description("Current title, exactly as returned by list_events: the user sees it when asked to confirm.")] string subject,
        [Description("New start in the user's time zone, yyyy-MM-ddTHH:mm.")] string start,
        [Description("New end in the user's time zone, yyyy-MM-ddTHH:mm. Default: the event keeps its length.")] string? end = null,
        [Description("Account. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var startUtc = ParseLocalTime(start, nameof(start));
        DateTimeOffset? newEnd = end is null ? null : ParseLocalTime(end, nameof(end));

        var (target, writer) = await CalendarWriterAsync(account, cancellationToken);
        var current = await OwnEventAsync(target, writer, id, subject, cancellationToken);
        if (current.IsAllDay)
        {
            throw new McpException("This is an all-day event: the user must move it in the calendar app.");
        }

        var endUtc = newEnd ?? startUtc + (current.End - current.Start);
        RequireOrder(startUtc, endUtc);
        await CallAsync(target, async () =>
        {
            await writer.MoveEventAsync(id, startUtc, endUtc, cancellationToken);
            return true;
        });
        return $"Event '{subject}' moved in '{target.Name}': {Local(startUtc)} to {Local(endUtc)}.";
    }

    [McpServerTool(Name = "cancel_event", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true)]
    [Description("Deletes one event of a linked Google account. Get its id, title and start from list_events first.")]
    public async Task<string> CancelEventAsync(
        [Description("Event id, as returned by list_events.")] string id,
        [Description("Title, exactly as returned by list_events: the user sees it when asked to confirm.")] string subject,
        [Description("Start in the user's time zone, yyyy-MM-ddTHH:mm, as returned by list_events: the user sees it when asked to confirm.")] string start,
        [Description("Account. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var (target, writer) = await CalendarWriterAsync(account, cancellationToken);
        var current = await OwnEventAsync(target, writer, id, subject, cancellationToken);

        // Several events can share a title, a weekly one for instance: the day the user read must be the right one too.
        var actual = Local(current.Start);
        if (start.Trim().Length < 16 || !actual.StartsWith(start.Trim()[..16], StringComparison.Ordinal))
        {
            throw new McpException($"Nothing was deleted: this event starts at {actual}. If it is the right one, call again with that start.");
        }

        await CallAsync(target, async () =>
        {
            await writer.CancelEventAsync(id, cancellationToken);
            return true;
        });
        return $"Event '{subject}' of {actual} deleted from '{target.Name}'.";
    }

    /// <summary>The event, once it is known to be the one the user read about and nobody else's.</summary>
    private async Task<EventDetail> OwnEventAsync(AccountInfo target, ICalendarWriter writer, string id, string subject, CancellationToken cancellationToken)
    {
        var current = await CallAsync(target, () => writer.GetEventAsync(id, cancellationToken));
        if (!string.Equals(current.Subject.Trim(), subject.Trim(), StringComparison.Ordinal))
        {
            throw new McpException("The event with this id has another title, so nothing was changed. Call list_events again and use the id and title it returns.");
        }

        return current.HasOtherPeople
            ? throw new McpException("Other people are in this event, and changing it would reach them too: the user must do it in the calendar app.")
            : current;
    }

    [McpServerTool(Name = "list_emails", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Lists the most recent inbox emails of the linked accounts, newest first.")]
    public async Task<string> ListEmailsAsync(
        [Description("Only unread emails. Default: true.")] bool unreadOnly = true,
        [Description("Maximum number of emails, 1-50. Default: 10.")] int max = 10,
        [Description("Account name. Default: all accounts.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        max = Math.Clamp(max, 1, MaxEmails);
        var results = await ForEachAccountAsync(account, (provider, ct) => provider.ListEmailsAsync(unreadOnly, max, ct), cancellationToken);
        return EmailList(results, max);
    }

    [McpServerTool(Name = "search_emails", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Searches the emails the user received, read or not, newest first. Give at least words or a sender.")]
    public async Task<string> SearchEmailsAsync(
        [Description("Words the email must contain. Plain words, no search operators.")] string? words = null,
        [Description("Sender: part of the name or of the address.")] string? from = null,
        [Description("First day, yyyy-MM-dd. Optional.")] string? since = null,
        [Description("Last day (included), yyyy-MM-dd. Optional.")] string? until = null,
        [Description("Maximum number of emails, 1-50. Default: 10.")] int max = 10,
        [Description("Account name. Default: all accounts.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var query = new EmailQuery(
            PlainWords(words),
            PlainWords(from),
            since is null ? null : ParseDate(since, nameof(since)),
            until is null ? null : ParseDate(until, nameof(until)));
        if (query.Words.Count + query.From.Count == 0)
        {
            throw new McpException("Give at least words or a sender to search for.");
        }

        if (query.Until < query.Since)
        {
            throw new McpException("until must not be before since.");
        }

        max = Math.Clamp(max, 1, MaxEmails);
        var results = await ForEachAccountAsync(account, (provider, ct) => provider.SearchEmailsAsync(query, max, ct), cancellationToken);
        return EmailList(results, max);
    }

    /// <summary>
    /// Splits into plain words for a mail search. Whatever could be a search operator is taken out (":", quotes, brackets, a leading
    /// "-", capital OR/AND/NOT): the text may come from an email the model has read.
    /// </summary>
    private static IReadOnlyList<string> PlainWords(string? text) =>
        [.. new string([.. (text ?? "").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || "@._-+'".Contains(c, StringComparison.Ordinal) ? c : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.TrimStart('-', '+'))
            .Where(word => word.Any(char.IsLetterOrDigit))];

    private string EmailList(IEnumerable<(AccountInfo Account, IReadOnlyList<EmailSummary> Items)> results, int max) =>
        Serialize(results
            .SelectMany(r => r.Items.Select(m => (r.Account, Mail: m)))
            .OrderByDescending(x => x.Mail.ReceivedAt)
            .Take(max)
            .Select(x => new
            {
                account = x.Account.Name,
                id = x.Mail.Id,
                from = x.Mail.From,
                subject = x.Mail.Subject,
                received = Local(x.Mail.ReceivedAt),
                isRead = x.Mail.IsRead,
                preview = x.Mail.Preview,
            }));

    [McpServerTool(Name = "read_email", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Reads the full text of one email returned by list_emails or search_emails, and lists its attachments.")]
    public async Task<string> ReadEmailAsync(
        [Description("Account name, as returned with the email.")] string account,
        [Description("Email id, as returned by list_emails or search_emails.")] string id,
        CancellationToken cancellationToken = default)
    {
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        var provider = await registry.GetProviderAsync(target, cancellationToken);
        var mail = await CallAsync(target, () => provider.GetEmailAsync(id, cancellationToken));
        return Serialize(new { account = target.Name, mail.Id, mail.From, mail.Subject, received = Local(mail.ReceivedAt), mail.Body,
            attachments = (mail.Attachments ?? []).Select((a, i) => new { number = i + 1, a.Name, a.Type, a.Size }) });
    }

    [McpServerTool(Name = "get_email_attachment", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Returns one attachment of an email as base64. Used by read_attachment in the Brain, not offered to the assistant.")]
    public async Task<string> GetEmailAttachmentAsync(
        [Description("Account name, as returned with the email.")] string account,
        [Description("Email id, as returned by list_emails or search_emails.")] string id,
        [Description("Number of the attachment, as returned by read_email.")] int number,
        CancellationToken cancellationToken = default)
    {
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        var provider = await registry.GetProviderAsync(target, cancellationToken);
        var files = (await CallAsync(target, () => provider.GetEmailAsync(id, cancellationToken))).Attachments ?? [];
        if (number < 1 || number > files.Count)
        {
            throw new McpException(files.Count == 0 ? "This email has no attachments." : $"This email has {files.Count} attachments: number must be between 1 and {files.Count}.");
        }

        var file = files[number - 1];
        if (file.Size > MaxAttachmentBytes)
        {
            throw new McpException($"The attachment is too large: at most {MaxAttachmentBytes / 1_000_000} MB are read.");
        }

        var content = await CallAsync(target, () => provider.GetAttachmentAsync(id, file, cancellationToken))
            ?? throw new McpException("This attachment is not a file (for example another email, or a link to a file in the cloud), so it cannot be read.");
        return Serialize(new { file.Name, content });
    }

    [McpServerTool(Name = "list_sent_emails", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Lists emails the user sent from one account, with their text. Used by the memory import, not for the assistant to browse the mailbox.")]
    public async Task<string> ListSentEmailsAsync(
        [Description("Account name. Required when several accounts are linked.")] string? account,
        [Description("First day, yyyy-MM-dd.")] string from,
        [Description("Last day (included), yyyy-MM-dd.")] string to,
        [Description("Maximum number of emails, 1-200. Default: 50.")] int max = 50,
        CancellationToken cancellationToken = default)
    {
        var firstDay = ParseDate(from, nameof(from));
        var lastDay = ParseDate(to, nameof(to));
        if (lastDay < firstDay)
        {
            throw new McpException("to must not be before from.");
        }

        max = Math.Clamp(max, 1, MaxSentEmails);
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        var provider = await registry.GetProviderAsync(target, cancellationToken);

        // The whole read is bounded in time, whatever the mailbox size.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SentEmailsTimeout);
        var mails = await CallAsync(target, () =>
            provider.ListSentEmailsAsync(LocalMidnightUtc(firstDay), LocalMidnightUtc(lastDay.AddDays(1)), max, timeout.Token));
        return Serialize(mails.Take(max).Select(m => new
        {
            account = target.Name,
            id = m.Id,
            date = Local(m.SentAt),
            subject = m.Subject,
            body = m.Body.Length <= MaxSentBodyChars ? m.Body : m.Body[..MaxSentBodyChars],
        }));
    }

    [McpServerTool(Name = "send_email", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Sends a new plain-text email from one linked account. To answer an email use reply_email.")]
    public async Task<string> SendEmailAsync(
        [Description("Recipient email address.")] string to,
        [Description("Subject.")] string subject,
        [Description("Plain-text body.")] string body,
        [Description("Account to send from. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        var provider = await registry.GetProviderAsync(target, cancellationToken);
        await CallAsync(target, async () =>
        {
            await provider.SendEmailAsync(to, subject, body, cancellationToken);
            return true;
        });
        return $"Email sent from '{target.Name}' to {to}.";
    }

    [McpServerTool(Name = "reply_email", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Answers an email in its own conversation, to its sender only.")]
    public async Task<string> ReplyEmailAsync(
        [Description("Id of the email to answer, as returned by list_emails or search_emails.")] string id,
        [Description("Address the answer goes to: the sender's. The user sees it when asked to confirm.")] string to,
        [Description("Subject of the email being answered, exactly as returned. The user sees it when asked to confirm.")] string subject,
        [Description("Plain-text answer, without quoting the email.")] string body,
        [Description("Account the email is in. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var (target, provider) = await ReplyProviderAsync(id, to, subject, account, cancellationToken);
        await CallAsync(target, async () =>
        {
            await provider.ReplyAsync(id, body, cancellationToken);
            return true;
        });
        return $"Reply sent from '{target.Name}' to {to}.";
    }

    [McpServerTool(Name = "draft_reply", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Saves an answer to an email as a draft in its own conversation, in a linked Google account. Nothing is sent.")]
    public async Task<string> DraftReplyAsync(
        [Description("Id of the email to answer, as returned by list_emails or search_emails.")] string id,
        [Description("Address the answer goes to: the sender's. The user sees it when asked to confirm.")] string to,
        [Description("Subject of the email being answered, exactly as returned. The user sees it when asked to confirm.")] string subject,
        [Description("Plain-text answer, without quoting the email.")] string body,
        [Description("Account the email is in. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var (target, provider) = await ReplyProviderAsync(id, to, subject, account, cancellationToken);
        if (provider is not IDraftWriter writer)
        {
            throw NoDrafts(target);
        }

        await CallAsync(target, async () =>
        {
            await writer.DraftReplyAsync(id, body, cancellationToken);
            return true;
        });
        return $"Reply to {to} saved as a draft in '{target.Name}', not sent.";
    }

    /// <summary>The account of the email, once the recipient and the subject the user reads are found to be the real ones.</summary>
    private async Task<(AccountInfo Target, IProductivityProvider Provider)> ReplyProviderAsync(
        string id, string to, string subject, string? account, CancellationToken cancellationToken)
    {
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        var provider = await registry.GetProviderAsync(target, cancellationToken);
        var original = await CallAsync(target, () => provider.GetReplyTargetAsync(id, cancellationToken));
        if (original.To is null)
        {
            throw new McpException("This email does not ask for answers at exactly one address: the user must answer it in the mail app.");
        }

        if (!string.Equals(original.To, to.Trim(), StringComparison.OrdinalIgnoreCase) || !string.Equals(original.Subject.Trim(), subject.Trim(), StringComparison.Ordinal))
        {
            throw new McpException($"Nothing was written: an answer to this email goes to {original.To} and its subject is \"{original.Subject}\". If this is the right email, call again with exactly these.");
        }

        return (target, provider);
    }

    private static McpException NoDrafts(AccountInfo target) =>
        new($"Twin can save drafts only in Google mailboxes for now: '{target.Name}' is a {target.Provider} account.");

    [McpServerTool(Name = "create_draft", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Saves a plain-text email as a draft in the mailbox of one linked Google account. Nothing is sent: the user finishes and sends it from Gmail.")]
    public async Task<string> CreateDraftAsync(
        [Description("Subject.")] string subject,
        [Description("Plain-text body.")] string body,
        [Description("Recipient email address. Optional.")] string? to = null,
        [Description("Account. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        if (await registry.GetProviderAsync(target, cancellationToken) is not IDraftWriter writer)
        {
            throw NoDrafts(target);
        }

        await CallAsync(target, async () =>
        {
            await writer.CreateDraftAsync(to, subject, body, cancellationToken);
            return true;
        });
        return $"Draft '{subject}' saved in '{target.Name}', not sent.";
    }

    [McpServerTool(Name = "list_tasks", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Lists open tasks of the linked accounts.")]
    public async Task<string> ListTasksAsync(
        [Description("Account name. Default: all accounts.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var results = await ForEachAccountAsync(account, (provider, ct) => provider.ListTasksAsync(ct), cancellationToken);
        return Serialize(results.SelectMany(r => r.Items.Select(t => new
        {
            account = r.Account.Name,
            t.Id,
            t.Title,
            list = t.ListName,
            due = t.Due?.ToString(DateFormat, CultureInfo.InvariantCulture),
        })));
    }

    [McpServerTool(Name = "create_task", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Creates a task in the default task list of one linked account.")]
    public async Task<string> CreateTaskAsync(
        [Description("Task title.")] string title,
        [Description("Due date, yyyy-MM-dd. Optional.")] string? dueDate = null,
        [Description("Account. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var due = dueDate is null ? (DateOnly?)null : ParseDate(dueDate, nameof(dueDate));
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        var provider = await registry.GetProviderAsync(target, cancellationToken);
        var task = await CallAsync(target, () => provider.CreateTaskAsync(title, due, cancellationToken));
        return $"Task '{task.Title}' created in '{target.Name}' ({task.ListName}).";
    }

    [McpServerTool(Name = "complete_task", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Marks a task as done, or open again. Get its id and title from list_tasks first.")]
    public async Task<string> CompleteTaskAsync(
        [Description("Task id, as returned by list_tasks.")] string id,
        [Description("Title, exactly as returned by list_tasks: the user sees it when asked to confirm.")] string title,
        [Description("False to open a finished task again. Default: true.")] bool done = true,
        [Description("Account. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var target = await ChangeTaskAsync(id, title, new TaskChange(Completed: done), account, cancellationToken);
        return $"Task '{title}' in '{target.Name}' is now {(done ? "done" : "open again")}.";
    }

    [McpServerTool(Name = "update_task", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Changes the title or the due date of a task. Get its id and title from list_tasks first.")]
    public async Task<string> UpdateTaskAsync(
        [Description("Task id, as returned by list_tasks.")] string id,
        [Description("Current title, exactly as returned by list_tasks: the user sees it when asked to confirm.")] string title,
        [Description("New title. Default: unchanged.")] string? newTitle = null,
        [Description("New due date, yyyy-MM-dd. Default: unchanged.")] string? dueDate = null,
        [Description("Account. Required when several accounts are linked.")] string? account = null,
        CancellationToken cancellationToken = default)
    {
        var change = new TaskChange(string.IsNullOrWhiteSpace(newTitle) ? null : newTitle.Trim(), dueDate is null ? null : ParseDate(dueDate, nameof(dueDate)));
        if (change is { Title: null, Due: null })
        {
            throw new McpException("Give a new title or a new due date.");
        }

        var target = await ChangeTaskAsync(id, title, change, account, cancellationToken);
        return $"Task '{title}' changed in '{target.Name}'.";
    }

    private async Task<AccountInfo> ChangeTaskAsync(string id, string title, TaskChange change, string? account, CancellationToken cancellationToken)
    {
        if (id.Split('/') is not [{ Length: > 0 }, { Length: > 0 }])
        {
            throw new McpException("This is not a task id: call list_tasks and use the id it returns.");
        }

        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        var provider = await registry.GetProviderAsync(target, cancellationToken);
        var current = await CallAsync(target, () => provider.GetTaskAsync(id, cancellationToken));

        // The user confirmed by reading the title, so it must belong to the task that changes.
        if (!string.Equals(current.Title.Trim(), title.Trim(), StringComparison.Ordinal))
        {
            throw new McpException("The task with this id has another title, so nothing was changed. Call list_tasks again and use the id and title it returns.");
        }

        await CallAsync(target, async () =>
        {
            await provider.UpdateTaskAsync(id, change, cancellationToken);
            return true;
        });
        return target;
    }

    private async Task<List<(AccountInfo Account, IReadOnlyList<T> Items)>> ForEachAccountAsync<T>(
        string? account,
        Func<IProductivityProvider, CancellationToken, Task<IReadOnlyList<T>>> query,
        CancellationToken cancellationToken)
    {
        var accounts = AccountSelector.ForRead(await registry.ListAsync(cancellationToken), account);

        // The registry uses one DbContext, which allows no concurrent queries: resolve providers one by one,
        // then query the accounts in parallel.
        List<(AccountInfo Account, IProductivityProvider Provider)> targets = [];
        foreach (var a in accounts)
        {
            targets.Add((a, await registry.GetProviderAsync(a, cancellationToken)));
        }

        var results = await Task.WhenAll(targets.Select(async t => (t.Account, await CallAsync(t.Account, () => query(t.Provider, cancellationToken)))));
        return [.. results];
    }

    private async Task<(AccountInfo Account, ICalendarWriter Writer)> CalendarWriterAsync(string? account, CancellationToken cancellationToken)
    {
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        return await registry.GetProviderAsync(target, cancellationToken) is ICalendarWriter writer
            ? (target, writer)
            : throw new McpException($"Twin can change only Google calendars for now: '{target.Name}' is a {target.Provider} account, whose calendar it can only read.");
    }

    /// <summary>Runs one provider call; a failure reaches the model as a sentence it can pass on, that says at least whose fault it is.</summary>
    private async Task<T> CallAsync<T>(AccountInfo account, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception ex) when (ProviderErrors.Explain(account.Name, ex) is { } explanation)
        {
            throw new McpException(explanation, ex);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or McpException))
        {
            logger?.LogError(ex, "A call for account {Account} failed", account.Name);
            throw new McpException(ProviderErrors.Unexpected(account.Name, ex), ex);
        }
    }

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), _zone).DateTime);

    private DateTimeOffset LocalMidnightUtc(DateOnly day) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), _zone), TimeSpan.Zero);

    private string Local(DateTimeOffset utc) =>
        TimeZoneInfo.ConvertTime(utc, _zone).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private static DateOnly ParseDate(string value, string parameter) =>
        DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new McpException($"{parameter} must be a date in the format {DateFormat}.");

    private DateTimeOffset ParseLocalTime(string value, string parameter)
    {
        if (!DateTime.TryParseExact(value, LocalTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            throw new McpException($"{parameter} must be a date and time in the user's time zone, like 2026-01-31T15:00.");
        }

        return _zone.IsInvalidTime(local)
            ? throw new McpException($"{parameter} does not exist: the clocks go forward at that time.")
            : new(TimeZoneInfo.ConvertTimeToUtc(local, _zone), TimeSpan.Zero);
    }

    private static void RequireOrder(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start)
        {
            throw new McpException("end must be after start.");
        }
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
}
