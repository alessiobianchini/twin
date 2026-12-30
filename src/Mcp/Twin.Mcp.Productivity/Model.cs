namespace Twin.Mcp.Productivity;

/// <param name="Name">Name chosen by the user, e.g. "personale", "lavoro".</param>
/// <param name="Provider">"microsoft" (M1), "google" (next slice).</param>
/// <param name="SignInExpired">Google refused to renew the sign-in: the user must link the account again.</param>
public sealed record AccountInfo(string Name, string Provider, string Username, bool SignInExpired = false);

public sealed record CalendarEvent(string Id, string Subject, DateTimeOffset Start, DateTimeOffset End, bool IsAllDay, string? Location);

/// <param name="HasOtherPeople">Someone else organises it or is invited: changing it would reach them too.</param>
public sealed record EventDetail(string Id, string Subject, DateTimeOffset Start, DateTimeOffset End, bool IsAllDay, bool HasOtherPeople);

public sealed record EmailSummary(string Id, string From, string Subject, DateTimeOffset ReceivedAt, bool IsRead, string Preview);

/// <summary>What to look for in received mail: every word must match. The days are in the user's time zone, both included.</summary>
/// <param name="Words">Words anywhere in the email; plain words only, no search operators.</param>
/// <param name="From">Words of the sender's name or address.</param>
public sealed record EmailQuery(IReadOnlyList<string> Words, IReadOnlyList<string> From, DateOnly? Since, DateOnly? Until);

public sealed record EmailDetail(string Id, string From, string Subject, DateTimeOffset ReceivedAt, string Body, IReadOnlyList<EmailAttachment>? Attachments = null);

/// <param name="Id">The provider's id; Gmail gives a new one at every read of the email.</param>
/// <param name="Name">File name, chosen by the sender.</param>
/// <param name="Content">Only when the provider sent it with the email, as Gmail does for small ones.</param>
public sealed record EmailAttachment(string Id, string Name, string Type, long Size, byte[]? Content = null);

/// <summary>Where an answer to an email goes.</summary>
/// <param name="To">The address the sender wants answers at (Reply-To), or the sender's; null when it is not exactly one address.</param>
/// <param name="Subject">Subject of the email being answered.</param>
public sealed record ReplyTarget(string? To, string Subject);

/// <summary>An email the user sent (plain text). Used only by the memory import, never offered to the agent.</summary>
public sealed record SentEmail(string Id, DateTimeOffset SentAt, string Subject, string Body);

/// <param name="Id">The provider's list id and task id, "list/task": both suites need the list to find a task.</param>
public sealed record TaskItem(string Id, string Title, string ListName, DateOnly? Due);

/// <summary>What to change in a task; null leaves it as it is.</summary>
public sealed record TaskChange(string? Title = null, DateOnly? Due = null, bool? Completed = null);

/// <summary>One linked account of one suite. All times are UTC.</summary>
public interface IProductivityProvider
{
    Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken);
    Task<IReadOnlyList<EmailSummary>> ListEmailsAsync(bool unreadOnly, int max, CancellationToken cancellationToken);
    Task<IReadOnlyList<EmailSummary>> SearchEmailsAsync(EmailQuery query, int max, CancellationToken cancellationToken);
    Task<EmailDetail> GetEmailAsync(string id, CancellationToken cancellationToken);

    /// <returns>Null when the attachment is not a file, for example another email or a link.</returns>
    Task<byte[]?> GetAttachmentAsync(string emailId, EmailAttachment attachment, CancellationToken cancellationToken);

    /// <summary>Emails in the Sent folder with <paramref name="fromUtc"/> &lt;= sent &lt; <paramref name="toUtc"/>, newest first, at most <paramref name="max"/>.</summary>
    Task<IReadOnlyList<SentEmail>> ListSentEmailsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, int max, CancellationToken cancellationToken);

    Task SendEmailAsync(string to, string subject, string body, CancellationToken cancellationToken);
    Task<ReplyTarget> GetReplyTargetAsync(string id, CancellationToken cancellationToken);

    /// <summary>Answers the email, in its conversation, to <see cref="ReplyTarget.To"/> only.</summary>
    Task ReplyAsync(string id, string body, CancellationToken cancellationToken);
    Task<IReadOnlyList<TaskItem>> ListTasksAsync(CancellationToken cancellationToken);
    Task<TaskItem> CreateTaskAsync(string title, DateOnly? due, CancellationToken cancellationToken);
    Task<TaskItem> GetTaskAsync(string id, CancellationToken cancellationToken);
    Task UpdateTaskAsync(string id, TaskChange change, CancellationToken cancellationToken);
}

/// <summary>A provider that can also change the calendar. Only Google for now. All times are UTC.</summary>
public interface ICalendarWriter
{
    Task<EventDetail> GetEventAsync(string id, CancellationToken cancellationToken);
    Task CreateEventAsync(string subject, DateTimeOffset startUtc, DateTimeOffset endUtc, string? location, CancellationToken cancellationToken);
    Task CancelEventAsync(string id, CancellationToken cancellationToken);
    Task MoveEventAsync(string id, DateTimeOffset startUtc, DateTimeOffset endUtc, CancellationToken cancellationToken);
}

/// <summary>A provider that can save a draft in the mailbox. Only Google for now.</summary>
public interface IDraftWriter
{
    Task CreateDraftAsync(string? to, string subject, string body, CancellationToken cancellationToken);

    /// <summary>Like <see cref="IProductivityProvider.ReplyAsync"/>, but saved and not sent.</summary>
    Task DraftReplyAsync(string id, string body, CancellationToken cancellationToken);
}

public interface IAccountRegistry
{
    Task<IReadOnlyList<AccountInfo>> ListAsync(CancellationToken cancellationToken);
    Task<IProductivityProvider> GetProviderAsync(AccountInfo account, CancellationToken cancellationToken);
}
