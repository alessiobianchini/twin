using System.Text.Json;
using Microsoft.Extensions.Options;
using ModelContextProtocol;

namespace Twin.Mcp.Productivity.Tests;

public class ProductivityToolsTests
{
    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeProvider : IProductivityProvider
    {
        public Exception? Failure { get; init; }
        public List<CalendarEvent> Events { get; } = [];
        public List<(DateTimeOffset From, DateTimeOffset To)> EventQueries { get; } = [];
        public List<(string To, string Subject, string Body)> Sent { get; } = [];

        public Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
        {
            EventQueries.Add((fromUtc, toUtc));
            if (Failure is not null)
            {
                throw Failure;
            }

            return Task.FromResult<IReadOnlyList<CalendarEvent>>(Events);
        }

        public List<SentEmail> SentMail { get; } = [];
        public List<(DateTimeOffset From, DateTimeOffset To, int Max)> SentQueries { get; } = [];

        public Task<IReadOnlyList<SentEmail>> ListSentEmailsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, int max, CancellationToken cancellationToken)
        {
            SentQueries.Add((fromUtc, toUtc, max));
            return Task.FromResult<IReadOnlyList<SentEmail>>(SentMail);
        }

        public Task SendEmailAsync(string to, string subject, string body, CancellationToken cancellationToken)
        {
            Sent.Add((to, subject, body));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<EmailSummary>> ListEmailsAsync(bool unreadOnly, int max, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<EmailSummary>> SearchEmailsAsync(EmailQuery query, int max, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<byte[]?> GetAttachmentAsync(string emailId, EmailAttachment attachment, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<EmailDetail> GetEmailAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<TaskItem>> ListTasksAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TaskItem> CreateTaskAsync(string title, DateOnly? due, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReplyTarget> GetReplyTargetAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ReplyAsync(string id, string body, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TaskItem> GetTaskAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task UpdateTaskAsync(string id, TaskChange change, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<EventDetail> GetEventAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CreateEventAsync(string subject, DateTimeOffset startUtc, DateTimeOffset endUtc, string? location, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CancelEventAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MoveEventAsync(string id, DateTimeOffset startUtc, DateTimeOffset endUtc, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CreateDraftAsync(string? to, string subject, string body, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DraftReplyAsync(string id, string body, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeRegistry(params (AccountInfo Account, FakeProvider Provider)[] accounts) : IAccountRegistry
    {
        public Task<IReadOnlyList<AccountInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AccountInfo>>([.. accounts.Select(a => a.Account)]);

        public Task<IProductivityProvider> GetProviderAsync(AccountInfo account, CancellationToken cancellationToken) =>
            Task.FromResult<IProductivityProvider>(accounts.Single(a => a.Account == account).Provider);
    }

    private static readonly AccountInfo Personal = new("personale", "microsoft", "me@outlook.com");
    private static readonly AccountInfo Work = new("lavoro", "microsoft", "me@work.example");

    // 2026-12-21 09:00 in Rome (UTC+1).
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    private static ProductivityTools Tools(IAccountRegistry registry) =>
        new(registry, Options.Create(new ProductivityOptions { TimeZone = "Europe/Rome" }), new FakeTime(Now));

    [Fact]
    public async Task Events_default_to_today_in_the_user_time_zone()
    {
        var provider = new FakeProvider();

        await Tools(new FakeRegistry((Personal, provider))).ListEventsAsync();

        var (from, to) = Assert.Single(provider.EventQueries);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 23, 0, 0, TimeSpan.Zero), from);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 23, 0, 0, TimeSpan.Zero), to);
    }

    [Fact]
    public async Task Events_of_all_accounts_are_merged_in_start_order_with_local_times()
    {
        var personal = new FakeProvider();
        personal.Events.Add(new("e2", "Palestra", Now.AddHours(10), Now.AddHours(11), false, null));
        var work = new FakeProvider();
        work.Events.Add(new("e1", "Standup", Now.AddHours(1), Now.AddHours(1.25), false, "Teams"));

        var json = await Tools(new FakeRegistry((Personal, personal), (Work, work))).ListEventsAsync();

        using var doc = JsonDocument.Parse(json);
        var events = doc.RootElement.EnumerateArray().ToList();
        Assert.Equal(["Standup", "Palestra"], events.Select(e => e.GetProperty("subject").GetString()));
        Assert.Equal("lavoro", events[0].GetProperty("account").GetString());
        Assert.Equal("e1", events[0].GetProperty("id").GetString());
        Assert.StartsWith("2026-12-21T10:00:00+01:00", events[0].GetProperty("start").GetString());
    }

    [Fact]
    public async Task A_refusal_with_a_known_cause_is_told_to_the_model()
    {
        var provider = new FakeProvider { Failure = ProviderErrorsTests.Google("calendar", System.Net.HttpStatusCode.Forbidden, "accessNotConfigured") };

        var error = await Assert.ThrowsAsync<McpException>(() => Tools(new FakeRegistry((Personal, provider))).ListEventsAsync());

        Assert.Contains("Google Calendar API is not enabled", error.Message);
    }

    [Fact]
    public async Task A_fault_of_twin_is_told_as_such_and_a_cancel_is_passed_on()
    {
        var broken = new FakeProvider { Failure = new FormatException("x") };
        var cancelled = new FakeProvider { Failure = new OperationCanceledException() };

        var error = await Assert.ThrowsAsync<McpException>(() => Tools(new FakeRegistry((Personal, broken))).ListEventsAsync());

        Assert.Contains("a fault in Twin", error.Message);
        await Assert.ThrowsAsync<OperationCanceledException>(() => Tools(new FakeRegistry((Personal, cancelled))).ListEventsAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public async Task Event_range_is_limited(int days) =>
        await Assert.ThrowsAsync<McpException>(() => Tools(new FakeRegistry((Personal, new FakeProvider()))).ListEventsAsync(days: days));

    [Fact]
    public async Task Invalid_start_date_is_reported_to_the_model() =>
        await Assert.ThrowsAsync<McpException>(() => Tools(new FakeRegistry((Personal, new FakeProvider()))).ListEventsAsync(startDate: "domani"));

    [Fact]
    public async Task Email_is_sent_from_the_only_linked_account()
    {
        var provider = new FakeProvider();

        await Tools(new FakeRegistry((Personal, provider))).SendEmailAsync("marco@example.com", "Ciao", "Arrivo");

        Assert.Equal(("marco@example.com", "Ciao", "Arrivo"), Assert.Single(provider.Sent));
    }

    [Fact]
    public async Task Email_needs_an_account_when_several_are_linked()
    {
        var personal = new FakeProvider();
        var work = new FakeProvider();

        await Assert.ThrowsAsync<McpException>(() =>
            Tools(new FakeRegistry((Personal, personal), (Work, work))).SendEmailAsync("marco@example.com", "Ciao", "Arrivo"));

        Assert.Empty(personal.Sent);
        Assert.Empty(work.Sent);
    }

    [Fact]
    public async Task Sent_emails_are_read_from_one_account_over_whole_local_days()
    {
        var provider = new FakeProvider();
        provider.SentMail.Add(new("m1", Now.AddHours(-3), "Ciao", "Testo"));

        var json = await Tools(new FakeRegistry((Personal, provider))).ListSentEmailsAsync("personale", "2026-12-01", "2026-12-03", 20);

        // Rome is UTC+1: the range is [Dec 1 00:00, Dec 4 00:00) local, so the end day is included.
        var query = Assert.Single(provider.SentQueries);
        Assert.Equal((new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 3, 23, 0, 0, TimeSpan.Zero), 20), query);
        using var doc = JsonDocument.Parse(json);
        var item = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal("m1", item.GetProperty("id").GetString());
        Assert.Equal("Testo", item.GetProperty("body").GetString());
        Assert.Equal("2026-12-21T06:00:00+01:00", item.GetProperty("date").GetString());
    }

    [Fact]
    public async Task Sent_emails_are_capped_at_the_hard_limit()
    {
        var provider = new FakeProvider();

        await Tools(new FakeRegistry((Personal, provider))).ListSentEmailsAsync("personale", "2026-12-01", "2026-12-03", 5000);

        Assert.Equal(ProductivityTools.MaxSentEmails, Assert.Single(provider.SentQueries).Max);
        Assert.Equal(200, ProductivityTools.MaxSentEmails);
    }

    [Fact]
    public async Task A_long_sent_email_body_is_cut()
    {
        var provider = new FakeProvider();
        provider.SentMail.Add(new("m1", Now, "Lungo", new string('x', ProductivityTools.MaxSentBodyChars + 500)));

        var json = await Tools(new FakeRegistry((Personal, provider))).ListSentEmailsAsync("personale", "2026-12-01", "2026-12-03");

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(ProductivityTools.MaxSentBodyChars, doc.RootElement[0].GetProperty("body").GetString()!.Length);
    }

    [Theory]
    [InlineData("2026-12-05", "2026-12-01")]
    [InlineData("ieri", "2026-12-01")]
    [InlineData("2026-12-01", "domani")]
    public async Task Invalid_sent_email_dates_are_reported_to_the_model(string from, string to)
    {
        var provider = new FakeProvider();

        await Assert.ThrowsAsync<McpException>(() => Tools(new FakeRegistry((Personal, provider))).ListSentEmailsAsync("personale", from, to));

        Assert.Empty(provider.SentQueries);
    }

    [Fact]
    public async Task Sent_emails_need_an_account_when_several_are_linked()
    {
        var personal = new FakeProvider();
        var work = new FakeProvider();

        await Assert.ThrowsAsync<McpException>(() =>
            Tools(new FakeRegistry((Personal, personal), (Work, work))).ListSentEmailsAsync(null, "2026-12-01", "2026-12-03"));

        Assert.Empty(personal.SentQueries);
        Assert.Empty(work.SentQueries);
    }

    [Fact]
    public async Task Sent_emails_tool_is_read_only()
    {
        var method = typeof(ProductivityTools).GetMethod(nameof(ProductivityTools.ListSentEmailsAsync))!;
        var attribute = (ModelContextProtocol.Server.McpServerToolAttribute)Attribute.GetCustomAttribute(method, typeof(ModelContextProtocol.Server.McpServerToolAttribute))!;

        Assert.Equal("list_sent_emails", attribute.Name);
        Assert.True(attribute.ReadOnly);
        Assert.True(attribute.OpenWorld);
        await Task.CompletedTask;
    }
}
