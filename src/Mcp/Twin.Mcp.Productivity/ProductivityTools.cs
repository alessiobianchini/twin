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
public sealed class ProductivityTools(IAccountRegistry registry, IOptions<ProductivityOptions> options, TimeProvider time)
{
    private const int MaxDays = 31;
    private const int MaxEmails = 50;
    public const int MaxSentEmails = 200;
    public const int MaxSentBodyChars = 20_000;
    private static readonly TimeSpan SentEmailsTimeout = TimeSpan.FromSeconds(90); // under the 100 seconds the Brain's HTTP client waits
    private const string DateFormat = "yyyy-MM-dd";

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
                subject = e.Subject,
                start = Local(e.Start),
                end = Local(e.End),
                allDay = e.IsAllDay,
                location = e.Location,
                sortKey = e.Start,
            }))
            .OrderBy(e => e.sortKey)
            .Select(e => new { e.account, e.subject, e.start, e.end, e.allDay, e.location }));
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
        return Serialize(results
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
    }

    [McpServerTool(Name = "read_email", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Reads the full text of one email returned by list_emails.")]
    public async Task<string> ReadEmailAsync(
        [Description("Account name, as returned by list_emails.")] string account,
        [Description("Email id, as returned by list_emails.")] string id,
        CancellationToken cancellationToken = default)
    {
        var target = AccountSelector.ForWrite(await registry.ListAsync(cancellationToken), account);
        var provider = await registry.GetProviderAsync(target, cancellationToken);
        var mail = await CallAsync(target, () => provider.GetEmailAsync(id, cancellationToken));
        return Serialize(new { account = target.Name, mail.Id, mail.From, mail.Subject, received = Local(mail.ReceivedAt), mail.Body });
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
    [Description("Sends a plain-text email from one linked account.")]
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

    /// <summary>Runs one provider call; a refusal with a known cause reaches the model as a sentence it can pass on.</summary>
    private static async Task<T> CallAsync<T>(AccountInfo account, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception ex) when (ProviderErrors.Explain(account.Name, ex) is { } explanation)
        {
            throw new McpException(explanation, ex);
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

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
}
