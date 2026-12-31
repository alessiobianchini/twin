using System.Net;
using System.Text;
using System.Text.Json;
using Google.Apis.Calendar.v3;
using Google.Apis.Gmail.v1;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Tasks.v1;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Twin.Mcp.Productivity.Google;
using Twin.Mcp.Productivity.Microsoft;

namespace Twin.Mcp.Productivity.Tests;

/// <summary>create_event, move_event, create_task and create_draft through the real providers, over a fake HTTP server.</summary>
public class CalendarWriteTests
{
    private const string Dentist =
        """{"id":"e1","summary":"Dentist","start":{"dateTime":"2026-12-22T15:00:00+01:00"},"end":{"dateTime":"2026-12-22T15:30:00+01:00"},"organizer":{"self":true}}""";

    private static readonly AccountInfo Personal = new("personal", "google", "me@example.com");

    private sealed class FakeServer(string answer = "{}") : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, JsonElement? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            JsonElement? body = null;
            if (request.Content is not null)
            {
                var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                if (request.Content.Headers.ContentEncoding.Contains("gzip"))
                {
                    using var gzip = new System.IO.Compression.GZipStream(new MemoryStream(bytes), System.IO.Compression.CompressionMode.Decompress);
                    using var plain = new MemoryStream();
                    await gzip.CopyToAsync(plain, cancellationToken);
                    bytes = plain.ToArray();
                }

                body = JsonSerializer.Deserialize<JsonElement>(bytes);
            }

            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private sealed class OneAccount(AccountInfo account, IProductivityProvider provider) : IAccountRegistry
    {
        public Task<IReadOnlyList<AccountInfo>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AccountInfo>>([account]);

        public Task<IProductivityProvider> GetProviderAsync(AccountInfo target, CancellationToken cancellationToken) => Task.FromResult(provider);
    }

    private static ProductivityTools Tools(AccountInfo account, IProductivityProvider provider) =>
        new(new OneAccount(account, provider), Options.Create(new ProductivityOptions { TimeZone = "Europe/Rome" }), TimeProvider.System);

    private static ProductivityTools Google(FakeServer server)
    {
        var initializer = new BaseClientService.Initializer { HttpClientFactory = new FakeFactory(server) };
        return Tools(Personal, new GoogleProvider(new GmailService(initializer), new CalendarService(initializer), new TasksService(initializer), TimeZoneInfo.Utc));
    }

    private static DateTimeOffset Time(JsonElement? body, string property) =>
        body!.Value.GetProperty(property).GetProperty("dateTime").GetDateTimeOffset();

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public async Task An_event_is_created_at_the_users_local_time_and_lasts_one_hour()
    {
        var server = new FakeServer();

        var reply = await Google(server).CreateEventAsync("Dentist", "2026-12-22T15:00", location: "Main Street 1");

        var (method, path, body) = Assert.Single(server.Requests);
        Assert.Equal((HttpMethod.Post, "/calendar/v3/calendars/primary/events"), (method, path));
        Assert.Equal("Dentist", body!.Value.GetProperty("summary").GetString());
        Assert.Equal("Main Street 1", body.Value.GetProperty("location").GetString());
        Assert.Equal(Utc(12, 22, 14), Time(body, "start")); // Rome is UTC+1 in winter
        Assert.Equal(Utc(12, 22, 15), Time(body, "end"));
        Assert.Contains("2026-12-22T15:00:00+01:00", reply);
    }

    [Fact]
    public async Task Summer_time_and_an_explicit_end_are_respected()
    {
        var server = new FakeServer();

        await Google(server).CreateEventAsync("Dentist", "2026-07-01T15:00", "2026-07-01T17:30");

        var body = Assert.Single(server.Requests).Body;
        Assert.Equal((Utc(7, 1, 13), Utc(7, 1, 15, 30)), (Time(body, "start"), Time(body, "end")));
    }

    [Theory]
    [InlineData("tomorrow at 3", null)]
    [InlineData("2026-12-22", null)]
    [InlineData("2026-12-22T15:00", "2026-12-22T15:00")]
    [InlineData("2026-12-22T15:00", "later")]
    [InlineData("2026-03-29T02:30", null)] // the clocks skip this hour in Rome
    public async Task A_wrong_time_is_reported_to_the_model_and_nothing_is_created(string start, string? end)
    {
        var server = new FakeServer();

        await Assert.ThrowsAsync<McpException>(() => Google(server).CreateEventAsync("Dentist", start, end));

        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_task_is_created_with_its_due_date()
    {
        var server = new FakeServer("""{"id":"x1","title":"Pay the bill","due":"2026-12-31T00:00:00.000Z"}""");

        await Google(server).CreateTaskAsync("Pay the bill", "2026-12-31");

        var (method, _, body) = server.Requests[^1];
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("Pay the bill", body!.Value.GetProperty("title").GetString());
        Assert.Equal("2026-12-31T00:00:00.000Z", body.Value.GetProperty("due").GetString());
    }

    [Fact]
    public async Task A_draft_is_saved_and_nothing_is_sent()
    {
        var server = new FakeServer("""{"id":"d1"}""");

        var reply = await Google(server).CreateDraftAsync("Lunch", "Thursday at one?", "jane@example.com");

        var (method, path, body) = Assert.Single(server.Requests);
        Assert.Equal((HttpMethod.Post, "/gmail/v1/users/me/drafts"), (method, path));
        Assert.Equal(GoogleMime.BuildRawMessage("jane@example.com", "Lunch", "Thursday at one?"), body!.Value.GetProperty("message").GetProperty("raw").GetString());
        Assert.Contains("not sent", reply);
    }

    [Theory]
    [InlineData("jane@example.com")]
    [InlineData(null)]
    public async Task A_microsoft_draft_is_saved_and_nothing_is_sent(string? to)
    {
        var server = new FakeServer();

        await Microsoft(server).CreateDraftAsync("Lunch", "Thursday?", to);

        var (method, path, body) = Assert.Single(server.Requests);
        Assert.Equal((HttpMethod.Post, "/v1.0/me/messages"), (method, path));
        Assert.Equal("Lunch", body!.Value.GetProperty("subject").GetString());
        Assert.Equal("Thursday?", body.Value.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal(to is null ? [] : [to], body.Value.GetProperty("toRecipients").EnumerateArray().Select(r => r.GetProperty("emailAddress").GetProperty("address").GetString()));
    }

    [Fact]
    public async Task An_event_without_a_title_is_not_created()
    {
        var server = new FakeServer();

        await Assert.ThrowsAsync<McpException>(() => Google(server).CreateEventAsync(" ", "2026-12-22T15:00"));

        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_moved_event_keeps_its_length_and_only_its_times_are_sent()
    {
        var server = new FakeServer(Dentist);

        await Google(server).MoveEventAsync("e1", "Dentist", "2026-12-23T16:00");

        Assert.Equal([HttpMethod.Get, HttpMethod.Patch], server.Requests.Select(r => r.Method));
        var (_, path, body) = server.Requests[1];
        Assert.Equal("/calendar/v3/calendars/primary/events/e1", path);
        Assert.Equal((Utc(12, 23, 15), Utc(12, 23, 15, 30)), (Time(body, "start"), Time(body, "end")));
        Assert.Equal(["end", "start"], body!.Value.EnumerateObject().Select(p => p.Name).Order());
    }

    // The user confirms by reading the title: it must be the one of the event that moves.
    [Fact]
    public async Task An_event_with_another_title_is_not_moved()
    {
        var server = new FakeServer(Dentist);

        await Assert.ThrowsAsync<McpException>(() => Google(server).MoveEventAsync("e1", "Gym", "2026-12-23T16:00"));

        Assert.Equal(HttpMethod.Get, Assert.Single(server.Requests).Method);
    }

    [Theory]
    [InlineData("""{"id":"e1","summary":"Dentist","start":{"date":"2026-12-22"},"end":{"date":"2026-12-23"}}""")]
    [InlineData("""{"id":"e1","summary":"Dentist","start":{"dateTime":"2026-12-22T15:00:00Z"},"end":{"dateTime":"2026-12-22T16:00:00Z"},"attendees":[{"self":true},{"email":"jane@example.com"}]}""")]
    [InlineData("""{"id":"e1","summary":"Dentist","start":{"dateTime":"2026-12-22T15:00:00Z"},"end":{"dateTime":"2026-12-22T16:00:00Z"},"organizer":{"email":"jane@example.com"}}""")]
    public async Task All_day_events_and_events_with_other_people_are_left_to_the_calendar_app(string answer)
    {
        var server = new FakeServer(answer);

        await Assert.ThrowsAsync<McpException>(() => Google(server).MoveEventAsync("e1", "Dentist", "2026-12-23T16:00"));

        Assert.Equal(HttpMethod.Get, Assert.Single(server.Requests).Method);
    }

    private const string MicrosoftDentist = """
        {"id":"e1","subject":"Dentist","start":{"dateTime":"2026-12-22T14:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-22T14:30:00.0000000","timeZone":"UTC"},"isAllDay":false,"isOrganizer":true,"attendees":[]}
        """;

    private static ProductivityTools Microsoft(FakeServer server) =>
        Tools(new("work", "microsoft", "me@work.example"), new GraphProvider(new GraphServiceClient(new HttpClient(server))));

    private static (string?, string?) GraphTime(JsonElement? body, string property) =>
        (body!.Value.GetProperty(property).GetProperty("dateTime").GetString(), body.Value.GetProperty(property).GetProperty("timeZone").GetString());

    [Fact]
    public async Task A_microsoft_event_is_created_at_the_users_local_time_and_invites_nobody()
    {
        var server = new FakeServer();

        await Microsoft(server).CreateEventAsync("Dentist", "2026-12-22T15:00", location: "Main Street 1");

        var (method, path, body) = Assert.Single(server.Requests);
        Assert.Equal((HttpMethod.Post, "/v1.0/me/events"), (method, path));
        Assert.Equal("Dentist", body!.Value.GetProperty("subject").GetString());
        Assert.Equal("Main Street 1", body.Value.GetProperty("location").GetProperty("displayName").GetString());
        Assert.Equal(("2026-12-22T14:00:00", "UTC"), GraphTime(body, "start"));
        Assert.Equal(("2026-12-22T15:00:00", "UTC"), GraphTime(body, "end"));
        Assert.False(body.Value.TryGetProperty("attendees", out _));
    }

    [Fact]
    public async Task A_microsoft_event_is_moved_and_only_its_times_are_sent()
    {
        var server = new FakeServer(MicrosoftDentist);

        await Microsoft(server).MoveEventAsync("e1", "Dentist", "2026-12-23T16:00");

        Assert.Equal([HttpMethod.Get, HttpMethod.Patch], server.Requests.Select(r => r.Method));
        var (_, path, body) = server.Requests[1];
        Assert.Equal("/v1.0/me/events/e1", path);
        Assert.Equal(("2026-12-23T15:00:00", "UTC"), GraphTime(body, "start"));
        Assert.Equal(("2026-12-23T15:30:00", "UTC"), GraphTime(body, "end"));
        Assert.Equal(["end", "start"], body!.Value.EnumerateObject().Select(p => p.Name).Where(n => !n.StartsWith('@')).Order());
    }

    [Fact]
    public async Task An_own_microsoft_event_is_deleted_after_its_title_and_start_are_checked()
    {
        var server = new FakeServer(MicrosoftDentist);
        var tools = Microsoft(server);

        await Assert.ThrowsAsync<McpException>(() => tools.CancelEventAsync("e1", "Gym", "2026-12-22T15:00"));
        await Assert.ThrowsAsync<McpException>(() => tools.CancelEventAsync("e1", "Dentist", "2026-12-29T15:00"));
        Assert.All(server.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));

        await tools.CancelEventAsync("e1", "Dentist", "2026-12-22T15:00");

        Assert.Equal((HttpMethod.Delete, "/v1.0/me/events/e1"), (server.Requests[^1].Method, server.Requests[^1].Path));
    }

    [Theory]
    [InlineData("\"isOrganizer\":true", "\"isOrganizer\":false")]
    [InlineData("\"attendees\":[]", "\"attendees\":[{\"emailAddress\":{\"address\":\"jane@example.com\"}}]")]
    [InlineData("\"isOrganizer\":true,", "")] // not known: treated as someone else's
    public async Task A_microsoft_event_with_other_people_is_left_to_the_calendar_app(string own, string shared)
    {
        var server = new FakeServer(MicrosoftDentist.Replace(own, shared));
        var tools = Microsoft(server);

        await Assert.ThrowsAsync<McpException>(() => tools.MoveEventAsync("e1", "Dentist", "2026-12-23T16:00"));
        await Assert.ThrowsAsync<McpException>(() => tools.CancelEventAsync("e1", "Dentist", "2026-12-22T15:00"));

        Assert.All(server.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Theory]
    [InlineData("2026-12-22T15:00")]
    [InlineData("2026-12-22T15:00:00+01:00")] // as list_events writes it
    public async Task An_own_event_is_deleted(string start)
    {
        var server = new FakeServer(Dentist);

        await Google(server).CancelEventAsync("e1", "Dentist", start);

        Assert.Equal([HttpMethod.Get, HttpMethod.Delete], server.Requests.Select(r => r.Method));
        Assert.Equal("/calendar/v3/calendars/primary/events/e1", server.Requests[1].Path);
    }

    [Theory]
    [InlineData(Dentist, "Gym", "2026-12-22T15:00")]
    [InlineData(Dentist, "Dentist", "2026-12-29T15:00")]
    [InlineData(Dentist, "Dentist", "2026")]
    [InlineData("""{"id":"e1","summary":"Dentist","start":{"dateTime":"2026-12-22T15:00:00+01:00"},"end":{"dateTime":"2026-12-22T16:00:00+01:00"},"organizer":{"email":"jane@example.com"}}""", "Dentist", "2026-12-22T15:00")]
    public async Task Nothing_is_deleted_unless_it_is_the_event_the_user_read_and_nobody_elses(string answer, string subject, string start)
    {
        var server = new FakeServer(answer);

        await Assert.ThrowsAsync<McpException>(() => Google(server).CancelEventAsync("e1", subject, start));

        Assert.Equal(HttpMethod.Get, Assert.Single(server.Requests).Method);
    }

    [Theory]
    [InlineData(nameof(ProductivityTools.CancelEventAsync))]
    [InlineData(nameof(ProductivityTools.CreateEventAsync))]
    [InlineData(nameof(ProductivityTools.MoveEventAsync))]
    public void Calendar_changes_always_need_confirmation(string method)
    {
        var attribute = (McpServerToolAttribute)Attribute.GetCustomAttribute(typeof(ProductivityTools).GetMethod(method)!, typeof(McpServerToolAttribute))!;

        Assert.False(attribute.ReadOnly);
        Assert.True(attribute.Destructive);
    }
}
