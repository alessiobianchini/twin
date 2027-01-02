using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace Twin.Mcp.Productivity.CalDav;

/// <summary>A CalDAV call the provider could not complete; the status is the server's, when there was one.</summary>
internal sealed class CalDavException(HttpStatusCode? status, string message) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>One calendar collection found on the server.</summary>
internal sealed record CalDavCalendar(Uri Href, string DisplayName, bool HasEvents, bool HasTodos);

/// <summary>One resource of a collection: its address, its iCalendar text, and the tag that guards an update.</summary>
internal sealed record CalDavResource(Uri Href, string Ics, string? ETag);

/// <summary>
/// A small CalDAV client: discovers the calendars of an account, reads events and tasks, and writes resources.
/// It speaks only to the one account it was built for, with the app-specific password sent on every request.
/// </summary>
internal sealed class CalDavClient(HttpClient http, string serverUrl, string username, string password)
{
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace Cal = "urn:ietf:params:xml:ns:caldav";
    private static readonly HttpMethod Propfind = new("PROPFIND");
    private static readonly HttpMethod Report = new("REPORT");
    private readonly Uri _root = new(serverUrl, UriKind.Absolute);
    private readonly AuthenticationHeaderValue _auth =
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));

    public async Task<IReadOnlyList<CalDavCalendar>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var principal = await FindHrefAsync(_root, 0, Prop(Dav + "current-user-principal"), Dav + "current-user-principal", cancellationToken)
            ?? throw new CalDavException(null, "The CalDAV server did not return a user principal.");
        var home = await FindHrefAsync(principal, 0, Prop(Cal + "calendar-home-set"), Cal + "calendar-home-set", cancellationToken)
            ?? throw new CalDavException(null, "The CalDAV server did not return a calendar home.");

        var body = Prop(Dav + "displayname", Dav + "resourcetype", Cal + "supported-calendar-component-set");
        var document = await PropfindAsync(home, 1, body, cancellationToken);

        List<CalDavCalendar> calendars = [];
        foreach (var response in document.Descendants(Dav + "response"))
        {
            var prop = response.Descendants(Dav + "prop").FirstOrDefault();
            if (prop is null || prop.Element(Dav + "resourcetype")?.Element(Cal + "calendar") is null)
            {
                continue;
            }

            var href = Resolve(home, response.Element(Dav + "href")?.Value);
            if (href is null)
            {
                continue;
            }

            var components = prop.Element(Cal + "supported-calendar-component-set")?.Elements(Cal + "comp")
                .Select(c => c.Attribute("name")?.Value).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            var name = prop.Element(Dav + "displayname")?.Value;
            calendars.Add(new CalDavCalendar(
                href,
                string.IsNullOrWhiteSpace(name) ? "Calendar" : name,
                components.Count == 0 || components.Contains("VEVENT"),
                components.Contains("VTODO")));
        }

        return calendars;
    }

    /// <summary>Resources of a collection whose component matches and, for events, that fall in the window.</summary>
    public async Task<IReadOnlyList<CalDavResource>> QueryAsync(
        Uri calendar, string component, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken)
    {
        var range = fromUtc is { } f && toUtc is { } t
            ? $"""<c:time-range start="{Stamp(f)}" end="{Stamp(t)}"/>"""
            : "";
        var body =
            $"""
            <c:calendar-query xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav">
              <d:prop><d:getetag/><c:calendar-data/></d:prop>
              <c:filter><c:comp-filter name="VCALENDAR"><c:comp-filter name="{component}">{range}</c:comp-filter></c:comp-filter></c:filter>
            </c:calendar-query>
            """;

        using var request = Build(Report, calendar, body, depth: "1");
        var document = await SendXmlAsync(request, cancellationToken);

        List<CalDavResource> resources = [];
        foreach (var response in document.Descendants(Dav + "response"))
        {
            var href = Resolve(calendar, response.Element(Dav + "href")?.Value);
            var data = response.Descendants(Cal + "calendar-data").FirstOrDefault()?.Value;
            if (href is not null && !string.IsNullOrWhiteSpace(data))
            {
                resources.Add(new CalDavResource(href, data, response.Descendants(Dav + "getetag").FirstOrDefault()?.Value));
            }
        }

        return resources;
    }

    public async Task<CalDavResource> GetAsync(Uri href, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, href);
        request.Headers.Authorization = _auth;
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureOkAsync(response, "read the item");
        var ics = await response.Content.ReadAsStringAsync(cancellationToken);
        return new CalDavResource(href, ics, response.Headers.ETag?.Tag);
    }

    public async Task PutAsync(Uri href, string ics, string? ifMatch, bool ifNoneMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, href)
        {
            Content = new StringContent(ics, Encoding.UTF8, "text/calendar"),
        };
        request.Headers.Authorization = _auth;
        if (ifNoneMatch)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        }
        else if (!string.IsNullOrEmpty(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureOkAsync(response, "save the item");
    }

    public async Task DeleteAsync(Uri href, string? ifMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, href);
        request.Headers.Authorization = _auth;
        if (!string.IsNullOrEmpty(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureOkAsync(response, "delete the item");
    }

    private async Task<Uri?> FindHrefAsync(Uri target, int depth, string body, XName property, CancellationToken cancellationToken)
    {
        var document = await PropfindAsync(target, depth, body, cancellationToken);
        var href = document.Descendants(property).FirstOrDefault()?.Element(Dav + "href")?.Value;
        return Resolve(target, href);
    }

    private async Task<XDocument> PropfindAsync(Uri target, int depth, string body, CancellationToken cancellationToken)
    {
        using var request = Build(Propfind, target, body, depth.ToString(CultureInfo.InvariantCulture));
        return await SendXmlAsync(request, cancellationToken);
    }

    private HttpRequestMessage Build(HttpMethod method, Uri target, string body, string depth)
    {
        var request = new HttpRequestMessage(method, target)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/xml"),
        };
        request.Headers.Authorization = _auth;
        request.Headers.TryAddWithoutValidation("Depth", depth);
        return request;
    }

    private async Task<XDocument> SendXmlAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureOkAsync(response, "reach the calendar");
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            return XDocument.Parse(text);
        }
        catch (System.Xml.XmlException exception)
        {
            throw new CalDavException(response.StatusCode, $"The CalDAV server sent an answer Twin could not read: {exception.Message}");
        }
    }

    private static async Task EnsureOkAsync(HttpResponseMessage response, string what)
    {
        if (response.IsSuccessStatusCode || (int)response.StatusCode == 207)
        {
            return;
        }

        // The body of an error is drained but not shown: it could echo calendar content.
        await response.Content.ReadAsByteArrayAsync();
        throw new CalDavException(response.StatusCode, $"The CalDAV server refused to {what} (HTTP {(int)response.StatusCode}).");
    }

    private static string Prop(params XName[] names) =>
        new XDocument(new XElement(Dav + "propfind",
            new XAttribute(XNamespace.Xmlns + "d", Dav.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "c", Cal.NamespaceName),
            new XElement(Dav + "prop", names.Select(n => new XElement(n))))).ToString();

    private static Uri? Resolve(Uri baseUri, string? href) =>
        string.IsNullOrWhiteSpace(href) ? null : new Uri(baseUri, href.Trim());

    private static string Stamp(DateTimeOffset utc) => utc.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
}
