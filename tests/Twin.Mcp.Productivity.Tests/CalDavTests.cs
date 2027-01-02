using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using Twin.Mcp.Productivity.CalDav;

namespace Twin.Mcp.Productivity.Tests;

/// <summary>The CalDAV provider (iCloud-shaped server) driven through the real tools over a fake CalDAV server.</summary>
public class CalDavTests
{
    private static string Ics(params string[] lines) => string.Join("\r\n", lines);

    private const string DentistUid = "evt-1";
    private const string StandupUid = "evt-2";
    private const string HolidayUid = "evt-3";

    private static readonly string Dentist = Ics(
        "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Test//EN", "BEGIN:VEVENT",
        "UID:evt-1", "DTSTAMP:20270101T000000Z", "DTSTART:20270115T140000Z", "DTEND:20270115T150000Z",
        "SUMMARY:Dentist", "LOCATION:Main Street 1", "END:VEVENT", "END:VCALENDAR");

    private static readonly string Standup = Ics(
        "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Test//EN", "BEGIN:VEVENT",
        "UID:evt-2", "DTSTAMP:20270101T000000Z", "DTSTART:20270104T080000Z", "DTEND:20270104T083000Z",
        "RRULE:FREQ=WEEKLY", "SUMMARY:Standup", "END:VEVENT", "END:VCALENDAR");

    private static readonly string Holiday = Ics(
        "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Test//EN", "BEGIN:VEVENT",
        "UID:evt-3", "DTSTAMP:20270101T000000Z", "DTSTART;VALUE=DATE:20270115", "DTEND;VALUE=DATE:20270116",
        "SUMMARY:Holiday", "END:VEVENT", "END:VCALENDAR");

    private static readonly string BuyMilk = Ics(
        "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Test//EN", "BEGIN:VTODO",
        "UID:todo-1", "DTSTAMP:20270101T000000Z", "SUMMARY:Buy milk", "DUE;VALUE=DATE:20270201", "STATUS:NEEDS-ACTION",
        "END:VTODO", "END:VCALENDAR");

    private static readonly string DoneThing = Ics(
        "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Test//EN", "BEGIN:VTODO",
        "UID:todo-2", "DTSTAMP:20270101T000000Z", "SUMMARY:Done thing", "STATUS:COMPLETED",
        "END:VTODO", "END:VCALENDAR");

    /// <summary>A small iCloud-shaped CalDAV server: discovery, a query per collection, then GET/PUT/DELETE on resources.</summary>
    private sealed class FakeCalDav : HttpMessageHandler
    {
        public List<(string Method, string Path, string Body, bool IfMatch, bool IfNoneMatch)> Requests { get; } = [];
        public HttpStatusCode RootStatus { get; set; } = HttpStatusCode.OK;
        public Dictionary<string, string> Report { get; } = [];
        public Dictionary<string, string> Resources { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method.Method, path, body,
                request.Headers.Contains("If-Match"), request.Headers.Contains("If-None-Match")));

            return request.Method.Method switch
            {
                "PROPFIND" when path == "/" && RootStatus != HttpStatusCode.OK => Status(RootStatus),
                "PROPFIND" when path == "/" => Xml(Single("/", $"<d:current-user-principal><d:href>/principal/</d:href></d:current-user-principal>")),
                "PROPFIND" when path == "/principal/" => Xml(Single("/principal/", "<c:calendar-home-set><d:href>/calendars/</d:href></c:calendar-home-set>")),
                "PROPFIND" when path == "/calendars/" => Xml(Calendars()),
                "REPORT" => Xml(Report.TryGetValue(path, out var report) ? report : ""),
                "GET" => Resources.TryGetValue(path, out var ics) ? Ical(ics) : Status(HttpStatusCode.NotFound),
                "PUT" => Status(HttpStatusCode.Created),
                "DELETE" => Status(HttpStatusCode.NoContent),
                _ => Status(HttpStatusCode.MethodNotAllowed),
            };
        }

        private static HttpResponseMessage Status(HttpStatusCode code) => new(code);

        private static HttpResponseMessage Xml(string inner)
        {
            var doc = $"""<d:multistatus xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav">{inner}</d:multistatus>""";
            return new HttpResponseMessage((HttpStatusCode)207) { Content = new StringContent(doc, Encoding.UTF8, "application/xml") };
        }

        private static HttpResponseMessage Ical(string ics)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ics, Encoding.UTF8, "text/calendar") };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return response;
        }

        private static string Single(string href, string prop) =>
            $"<d:response><d:href>{href}</d:href><d:propstat><d:prop>{prop}</d:prop></d:propstat></d:response>";

        private static string Calendars() =>
            Collection("/calendars/home/", "Home", "VEVENT") + Collection("/calendars/reminders/", "Reminders", "VTODO");

        private static string Collection(string href, string name, string component) =>
            $"""
            <d:response><d:href>{href}</d:href><d:propstat><d:prop>
              <d:displayname>{name}</d:displayname>
              <d:resourcetype><d:collection/><c:calendar/></d:resourcetype>
              <c:supported-calendar-component-set><c:comp name="{component}"/></c:supported-calendar-component-set>
            </d:prop></d:propstat></d:response>
            """;

        public static string Resource(string href, string ics) =>
            $"<d:response><d:href>{href}</d:href><d:propstat><d:prop><d:getetag>\"v1\"</d:getetag><c:calendar-data>{ics}</c:calendar-data></d:prop></d:propstat></d:response>";
    }

    private sealed class OneClient(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler);
    }

    private sealed class OneAccount(AccountInfo account, IProductivityProvider provider) : IAccountRegistry
    {
        public Task<IReadOnlyList<AccountInfo>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AccountInfo>>([account]);

        public Task<IProductivityProvider> GetProviderAsync(AccountInfo target, CancellationToken cancellationToken) => Task.FromResult(provider);
    }

    private static ProductivityTools Tools(FakeCalDav server)
    {
        var options = Options.Create(new ProductivityOptions
        {
            TimeZone = "Europe/Rome",
            CalDav = [new() { Name = "icloud", Url = "https://dav.test/", Username = "me@icloud.com", Password = "app-pw" }],
        });
        var provider = new CalDavAccounts(new OneClient(server), options).GetProvider("icloud");
        return new ProductivityTools(new OneAccount(new AccountInfo("icloud", "caldav", "me@icloud.com"), provider), options, TimeProvider.System);
    }

    private static JsonElement[] Events(string json) => [.. JsonSerializer.Deserialize<JsonElement[]>(json)!];



    [Fact]
    public async Task Single_recurring_and_all_day_events_are_listed_in_the_window()
    {
        var server = new FakeCalDav();
        server.Report["/calendars/home/"] =
            FakeCalDav.Resource("/calendars/home/evt-1.ics", Dentist) +
            FakeCalDav.Resource("/calendars/home/evt-2.ics", Standup) +
            FakeCalDav.Resource("/calendars/home/evt-3.ics", Holiday);

        var events = Events(await Tools(server).ListEventsAsync("2027-01-04", 21));

        Assert.Equal(3, events.Count(e => e.GetProperty("subject").GetString() == "Standup")); // Mondays 5, 12, 19 Jan
        var dentist = Assert.Single(events, e => e.GetProperty("subject").GetString() == "Dentist");
        Assert.Equal("2027-01-15T15:00:00+01:00", dentist.GetProperty("start").GetString()); // 14:00Z in Rome winter
        Assert.Equal("Main Street 1", dentist.GetProperty("location").GetString());
        var holiday = Assert.Single(events, e => e.GetProperty("subject").GetString() == "Holiday");
        Assert.True(holiday.GetProperty("allDay").GetBoolean());
    }

    [Fact]
    public async Task An_event_is_created_at_the_users_local_time()
    {
        var server = new FakeCalDav();

        await Tools(server).CreateEventAsync("Dentist", "2027-01-15T15:00", location: "Main Street 1");

        var put = Assert.Single(server.Requests, r => r.Method == "PUT");
        Assert.StartsWith("/calendars/home/", put.Path);
        Assert.True(put.IfNoneMatch); // created only if it is not already there
        Assert.Contains("SUMMARY:Dentist", put.Body);
        Assert.Contains("LOCATION:Main Street 1", put.Body);
        Assert.Contains("20270115T140000Z", put.Body); // 15:00 Rome winter = 14:00 UTC
    }

    [Fact]
    public async Task A_non_recurring_event_is_moved_with_If_Match()
    {
        var server = new FakeCalDav();
        server.Report["/calendars/home/"] = FakeCalDav.Resource("/calendars/home/evt-1.ics", Dentist);
        server.Resources["/calendars/home/evt-1.ics"] = Dentist;
        var tools = Tools(server);
        var id = Events(await tools.ListEventsAsync("2027-01-15", 1)).Single().GetProperty("id").GetString()!;

        await tools.MoveEventAsync(id, "Dentist", "2027-01-16T16:00");

        var put = Assert.Single(server.Requests, r => r.Method == "PUT");
        Assert.True(put.IfMatch);
        Assert.Contains("20270116T150000Z", put.Body); // 16:00 Rome = 15:00 UTC
        Assert.Contains("20270116T160000Z", put.Body); // keeps its one hour
    }

    [Fact]
    public async Task A_recurring_event_is_not_moved()
    {
        var server = new FakeCalDav();
        server.Report["/calendars/home/"] = FakeCalDav.Resource("/calendars/home/evt-2.ics", Standup);
        server.Resources["/calendars/home/evt-2.ics"] = Standup;
        var tools = Tools(server);
        var id = Events(await tools.ListEventsAsync("2027-01-04", 1)).First().GetProperty("id").GetString()!;

        await Assert.ThrowsAsync<McpException>(() => tools.MoveEventAsync(id, "Standup", "2027-01-16T16:00"));

        Assert.DoesNotContain(server.Requests, r => r.Method is "PUT" or "DELETE");
    }

    [Fact]
    public async Task An_event_is_deleted_after_its_title_and_start_are_checked()
    {
        var server = new FakeCalDav();
        server.Report["/calendars/home/"] = FakeCalDav.Resource("/calendars/home/evt-1.ics", Dentist);
        server.Resources["/calendars/home/evt-1.ics"] = Dentist;
        var tools = Tools(server);
        var id = Events(await tools.ListEventsAsync("2027-01-15", 1)).Single().GetProperty("id").GetString()!;

        await tools.CancelEventAsync(id, "Dentist", "2027-01-15T15:00");

        Assert.Equal("/calendars/home/evt-1.ics", Assert.Single(server.Requests, r => r.Method == "DELETE").Path);
    }

    [Fact]
    public async Task Only_open_tasks_are_listed_with_their_list_and_due_date()
    {
        var server = new FakeCalDav();
        server.Report["/calendars/reminders/"] =
            FakeCalDav.Resource("/calendars/reminders/todo-1.ics", BuyMilk) +
            FakeCalDav.Resource("/calendars/reminders/todo-2.ics", DoneThing);

        var tasks = Events(await Tools(server).ListTasksAsync());

        var task = Assert.Single(tasks);
        Assert.Equal("Buy milk", task.GetProperty("title").GetString());
        Assert.Equal("Reminders", task.GetProperty("list").GetString());
        Assert.Equal("2027-02-01", task.GetProperty("due").GetString());
    }

    [Fact]
    public async Task A_task_is_created_as_a_VTODO()
    {
        var server = new FakeCalDav();

        await Tools(server).CreateTaskAsync("Pay the bill", "2027-02-15");

        var put = Assert.Single(server.Requests, r => r.Method == "PUT");
        Assert.StartsWith("/calendars/reminders/", put.Path);
        Assert.Contains("BEGIN:VTODO", put.Body);
        Assert.Contains("SUMMARY:Pay the bill", put.Body);
        Assert.Contains("20270215", put.Body);
    }

    [Fact]
    public async Task A_task_is_completed()
    {
        var server = new FakeCalDav();
        server.Report["/calendars/reminders/"] = FakeCalDav.Resource("/calendars/reminders/todo-1.ics", BuyMilk);
        server.Resources["/calendars/reminders/todo-1.ics"] = BuyMilk;
        var tools = Tools(server);
        var id = Events(await tools.ListTasksAsync()).Single().GetProperty("id").GetString()!;

        await tools.CompleteTaskAsync(id, "Buy milk");

        var put = Assert.Single(server.Requests, r => r.Method == "PUT");
        Assert.True(put.IfMatch);
        Assert.Contains("STATUS:COMPLETED", put.Body);
    }

    [Fact]
    public async Task A_calendar_account_has_no_email()
    {
        var server = new FakeCalDav();
        var tools = Tools(server);

        Assert.Equal("[]", await tools.ListEmailsAsync());
        await Assert.ThrowsAsync<McpException>(() => tools.ReadEmailAsync("icloud", "any-id"));
        await Assert.ThrowsAsync<McpException>(() => tools.SendEmailAsync("jane@example.com", "Hi", "Body"));
    }

    [Fact]
    public async Task A_rejected_app_password_is_explained()
    {
        var server = new FakeCalDav { RootStatus = HttpStatusCode.Unauthorized };

        var error = await Assert.ThrowsAsync<McpException>(() => Tools(server).ListEventsAsync("2027-01-15", 1));

        Assert.Contains("app-specific password", error.Message);
    }
}
