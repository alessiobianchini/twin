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
        public List<CalendarEvent> Events { get; } = [];
        public List<(DateTimeOffset From, DateTimeOffset To)> EventQueries { get; } = [];
        public List<(string To, string Subject, string Body)> Sent { get; } = [];

        public Task<IReadOnlyList<CalendarEvent>> ListEventsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken)
        {
            EventQueries.Add((fromUtc, toUtc));
            return Task.FromResult<IReadOnlyList<CalendarEvent>>(Events);
        }

        public Task SendEmailAsync(string to, string subject, string body, CancellationToken cancellationToken)
        {
            Sent.Add((to, subject, body));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<EmailSummary>> ListEmailsAsync(bool unreadOnly, int max, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<EmailDetail> GetEmailAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<TaskItem>> ListTasksAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TaskItem> CreateTaskAsync(string title, DateOnly? due, CancellationToken cancellationToken) => throw new NotSupportedException();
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
        personal.Events.Add(new("Palestra", Now.AddHours(10), Now.AddHours(11), false, null));
        var work = new FakeProvider();
        work.Events.Add(new("Standup", Now.AddHours(1), Now.AddHours(1.25), false, "Teams"));

        var json = await Tools(new FakeRegistry((Personal, personal), (Work, work))).ListEventsAsync();

        using var doc = JsonDocument.Parse(json);
        var events = doc.RootElement.EnumerateArray().ToList();
        Assert.Equal(["Standup", "Palestra"], events.Select(e => e.GetProperty("subject").GetString()));
        Assert.Equal("lavoro", events[0].GetProperty("account").GetString());
        Assert.StartsWith("2026-12-21T10:00:00+01:00", events[0].GetProperty("start").GetString());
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
}
