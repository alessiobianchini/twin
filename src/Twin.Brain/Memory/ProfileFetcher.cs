using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Twin.Brain.Documents;

namespace Twin.Brain.Memory;

public sealed record ProfileResult(string Url, bool Ok, string Message, string? Text);

/// <summary>
/// Reads public pages: profiles the user gave, and pages for the read_page tool. Reading is limited to public https pages: the
/// connection itself refuses non-public addresses (so a redirect or a DNS trick cannot reach the user's network), size and time are capped, and nothing is sent but a GET.
/// </summary>
public sealed class ProfileFetcher(IHttpClientFactory httpClientFactory, IPageRenderer? renderer = null)
{
    public const string HttpClientName = "profiles";
    private const int MaxBytes = 2_000_000;
    private const int ProfileMaxChars = 20_000;
    private const int PageMaxChars = 200_000;
    private static readonly TimeSpan PdfTimeout = TimeSpan.FromSeconds(60);

    /// <summary>A page with less text than this is tried again with its scripts run, when a browser is configured.</summary>
    private const int ThinPageChars = 200;

    /// <summary>The client for <see cref="HttpClientName"/>: the socket connects only to public addresses.</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.All, // the Stack Exchange API always answers compressed
        MaxAutomaticRedirections = 3,
        ConnectTimeout = TimeSpan.FromSeconds(8),
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            var allowed = addresses.Where(ProfileLinks.IsPublicAddress).ToArray();
            if (allowed.Length == 0)
            {
                throw new HttpRequestException("The address is not a public website.");
            }

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    public async Task<ProfileResult> FetchAsync(string rawUrl, CancellationToken ct)
    {
        var link = ProfileLinks.Classify(rawUrl);
        if (link.Kind is ProfileKind.Invalid or ProfileKind.NeedsLogin)
        {
            return new(rawUrl, false, link.Message ?? "Not readable.", null);
        }

        try
        {
            var http = httpClientFactory.CreateClient(HttpClientName);
            string text;
            if (link.Kind == ProfileKind.GitHub)
            {
                var user = link.GitHubUser!;
                var profile = await GetAsync(http, $"https://api.github.com/users/{user}", "application/vnd.github+json", ct);
                if (profile is null)
                {
                    return new(rawUrl, false, "GitHub has no public profile with that name (or its rate limit is reached: try later).", null);
                }

                var repos = await GetAsync(http, $"https://api.github.com/users/{user}/repos?per_page=100&sort=pushed", "application/vnd.github+json", ct);
                var readme = await GetAsync(http, $"https://api.github.com/repos/{user}/{user}/readme", "application/vnd.github.raw+json", ct);
                text = ProfileLinks.GitHubToText(profile, repos, readme);
            }
            else if (link.Kind == ProfileKind.GitLab)
            {
                var user = Uri.EscapeDataString(link.Account!);
                var found = await GetAsync(http, $"https://gitlab.com/api/v4/users?username={user}", "application/json", ct);
                var id = found is null ? null : GitLabUserId(found);
                if (id is null || ProfileLinks.GitLabToText(found!, null) is null)
                {
                    return new(rawUrl, false, "GitLab has no public profile with that name.", null);
                }

                // The lookup by name gives only the id and name; the bio, job and location are in the user's own record.
                var details = await GetAsync(http, $"https://gitlab.com/api/v4/users/{id}", "application/json", ct);
                var projects = await GetAsync(http, $"https://gitlab.com/api/v4/users/{id}/projects?per_page=50&order_by=last_activity_at", "application/json", ct);
                text = ProfileLinks.GitLabToText(details is not null && details.TrimStart().StartsWith('{') ? "[" + details + "]" : found!, projects)!;
            }
            else if (link.Kind == ProfileKind.StackOverflow)
            {
                // The filter asks for the default user fields plus about_me.
                var answer = await GetAsync(http, $"https://api.stackexchange.com/2.3/users/{link.Account}?site=stackoverflow&filter=!SyjNqbwGU2NWZ1y5pj", "application/json", ct);
                text = answer is null ? "" : ProfileLinks.StackOverflowToText(answer);
                if (text.Length == 0)
                {
                    return new(rawUrl, false, "Stack Overflow has no public profile with that id (or its rate limit is reached: try later).", null);
                }
            }
            else if (link.Kind == ProfileKind.Mastodon)
            {
                // The server named in the link answers; if it is not a Mastodon-compatible server the link is read as an ordinary page.
                var account = await GetAsync(http, $"https://{link.Uri!.IdnHost}/api/v1/accounts/lookup?acct={Uri.EscapeDataString(link.Account!)}", "application/json", ct);
                text = account is not null && account.TrimStart().StartsWith('{') ? ProfileLinks.MastodonToText(account) : "";
                if (text.Length == 0)
                {
                    var page = await GetAsync(http, link.Uri!.ToString(), "text/html,text/plain;q=0.8", ct);
                    text = page is null ? "" : ProfileLinks.HtmlToText(page);
                }
            }
            else
            {
                return await ReadPageAsync(http, rawUrl, link.Uri!, "Twin-profile-import", ProfileMaxChars, ct);
            }

            return Result(rawUrl, text);
        }
        catch (Exception ex) when (IsUnreachable(ex, ct))
        {
            return Unreachable(rawUrl, ex);
        }
    }

    /// <summary>Reads any public page as text, also of the sites <see cref="FetchAsync"/> treats as profiles.</summary>
    public async Task<ProfileResult> FetchPageAsync(Uri page, CancellationToken ct)
    {
        if (ProfileLinks.PublicPageProblem(page) is { } problem)
        {
            return new(page.AbsoluteUri, false, problem, null);
        }

        try
        {
            return await ReadPageAsync(httpClientFactory.CreateClient(HttpClientName), page.AbsoluteUri, page, "Twin", PageMaxChars, ct);
        }
        catch (Exception ex) when (IsUnreachable(ex, ct))
        {
            return Unreachable(page.AbsoluteUri, ex);
        }
    }

    private async Task<ProfileResult> ReadPageAsync(HttpClient http, string rawUrl, Uri page, string userAgent, int maxChars, CancellationToken ct)
    {
        var body = await ReadBodyAsync(http, page.AbsoluteUri, "text/html,text/plain;q=0.8,application/pdf;q=0.5", allowPdf: true, ct, userAgent);
        if (body is null)
        {
            return new(rawUrl, false, "The page did not answer, needs a login, or is not text.", null);
        }

        string text;
        if (body.Value.Type == "application/pdf")
        {
            // A CV published as a PDF: read with the same extractor as the documents. A PDF cut at the size cap is not valid and fails.
            try
            {
                text = (await Task.Run(() => DocumentReader.ReadTextAsync("page.pdf", new MemoryStream(body.Value.Bytes), ct), ct).WaitAsync(PdfTimeout, ct)).Text;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException)
            {
                return new(rawUrl, false, ex is TimeoutException ? "Reading the PDF took too long." : ex.Message, null);
            }
        }
        else
        {
            text = ProfileLinks.HtmlToText(Encoding.UTF8.GetString(body.Value.Bytes), maxChars);
            if (text.Length < ThinPageChars && renderer is not null && await renderer.RenderAsync(page, ct) is { } rendered)
            {
                var renderedText = ProfileLinks.HtmlToText(rendered, maxChars);
                text = renderedText.Length > text.Length ? renderedText : text;
            }
        }

        return Result(rawUrl, text);
    }

    private static ProfileResult Result(string rawUrl, string text) =>
        string.IsNullOrWhiteSpace(text) || text.Length < 20
            ? new(rawUrl, false, "The page has no readable text (it may need JavaScript or a login).", null)
            : new(rawUrl, true, $"{text.Length:N0} characters read.", text);

    private static bool IsUnreachable(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or IOException or RegexMatchTimeoutException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private static ProfileResult Unreachable(string rawUrl, Exception ex) => new(rawUrl, false, ex switch
    {
        HttpRequestException { Message: var m } when m.Contains("public website") => "That address is not a public website.",
        RegexMatchTimeoutException => "The page is built in a way that cannot be read.",
        _ => "The page could not be reached.",
    }, null);

    private static string? GitLabUserId(string usersJson)
    {
        using var users = System.Text.Json.JsonDocument.Parse(usersJson);
        return users.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array && users.RootElement.GetArrayLength() > 0
            && users.RootElement[0].TryGetProperty("id", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.Number
                ? id.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)
                : null;
    }

    private static async Task<string?> GetAsync(HttpClient http, string url, string accept, CancellationToken ct) =>
        await ReadBodyAsync(http, url, accept, allowPdf: false, ct) is { } body ? Encoding.UTF8.GetString(body.Bytes) : null;

    private static async Task<(string Type, byte[] Bytes)?> ReadBodyAsync(HttpClient http, string url, string accept, bool allowPdf, CancellationToken ct, string userAgent = "Twin-profile-import")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", accept);
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var type = response.Content.Headers.ContentType?.MediaType ?? "";
        if (!((allowPdf && type == "application/pdf") || type.StartsWith("text/", StringComparison.Ordinal) || type.Contains("json", StringComparison.Ordinal) || type.Contains("xml", StringComparison.Ordinal)))
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes)
            {
                break; // a huge page is read only up to the cap
            }
        }

        return (type, buffer.GetBuffer().AsSpan(0, (int)Math.Min(buffer.Length, MaxBytes)).ToArray());
    }
}
