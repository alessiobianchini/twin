using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Twin.Brain.Memory;

public enum ProfileKind { GitHub, GitLab, Mastodon, StackOverflow, Web, NeedsLogin, Invalid }

/// <param name="Message">Why a link cannot be read, or what to do instead.</param>
public sealed record ProfileLink(ProfileKind Kind, Uri? Uri, string? GitHubUser, string? Message, string? Account = null);

public static partial class ProfileLinks
{
    public const int MaxLinks = 10;

    /// <summary>A stranger wrote the page: one built to keep the expressions busy must not hold the turn.</summary>
    private const int MatchTimeoutMs = 2000;

    // Sites that show a profile only to signed-in visitors and forbid automated reading: Twin does not try. Their own data export is the way in.
    private static readonly string[] LoginWalled =
    [
        "facebook.com", "fb.com", "instagram.com", "linkedin.com", "x.com", "twitter.com", "threads.net", "tiktok.com",
        "google.com", "accounts.google.com", "plus.google.com", "myaccount.google.com", "apple.com", "microsoft.com", "live.com", "outlook.com",
    ];

    public static ProfileLink Classify(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri))
        {
            return new(ProfileKind.Invalid, null, null, "Not a valid link.");
        }

        if (PublicPageProblem(uri) is { } problem)
        {
            return new(ProfileKind.Invalid, null, null, problem);
        }

        var host = uri.IdnHost.ToLowerInvariant();
        if (LoginWalled.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal)))
        {
            return new(ProfileKind.NeedsLogin, uri, null,
                $"{host} shows profiles only to signed-in visitors and does not allow automated reading. Download your data from the site's settings and use Import instead.");
        }

        if (host is "github.com" or "www.github.com")
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 1 && GitHubUserName().IsMatch(segments[0]))
            {
                return new(ProfileKind.GitHub, uri, segments[0], null);
            }

            return new(ProfileKind.Invalid, null, null, "Use the link of a GitHub profile: https://github.com/<user>.");
        }

        if (host is "gitlab.com" or "www.gitlab.com")
        {
            var first = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return first is not null && GitLabUserName().IsMatch(first) && !GitLabReserved.Contains(first)
                ? new(ProfileKind.GitLab, uri, null, null, first)
                : new(ProfileKind.Invalid, null, null, "Use the link of a GitLab profile: https://gitlab.com/<user>.");
        }

        if (host is "stackoverflow.com" or "www.stackoverflow.com")
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 && parts[0] == "users" && StackOverflowId().IsMatch(parts[1])
                ? new(ProfileKind.StackOverflow, uri, null, null, parts[1])
                : new(ProfileKind.Invalid, null, null, "Use the link of a Stack Overflow profile: https://stackoverflow.com/users/<id>.");
        }

        // Mastodon-style profile links are https://<server>/@<user>. Medium uses the same shape for ordinary pages.
        if (uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } at && at.StartsWith('@') && MastodonUserName().IsMatch(at[1..])
            && host != "medium.com" && !host.EndsWith(".medium.com", StringComparison.Ordinal))
        {
            return new(ProfileKind.Mastodon, uri, null, null, at[1..]);
        }

        return new(ProfileKind.Web, uri, null, null);
    }

    /// <summary>Why an address is not one of a public website, or null. The connection checks again where the name leads.</summary>
    public static string? PublicPageProblem(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return "Only https links are read.";
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || (uri.Port != 443 && !uri.IsDefaultPort))
        {
            return "Links with credentials or a custom port are not read.";
        }

        return uri.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) || !uri.IdnHost.Contains('.') || IPAddress.TryParse(uri.IdnHost, out _)
            ? "Only public websites are read."
            : null;
    }

    private static readonly HashSet<string> GitLabReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "explore", "users", "groups", "projects", "dashboard", "help", "admin", "api", "search", "snippets", "-", "public", "assets",
    };

    /// <summary>True for an address a public website can have. Loopback, private, link-local, multicast and unspecified ranges are refused so a link cannot reach the user's own network.</summary>
    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6Multicast || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b6 = address.GetAddressBytes();
            return (b6[0] & 0xFE) != 0xFC; // fc00::/7 unique local
        }

        var b = address.GetAddressBytes();
        return !(b[0] == 10
            || b[0] == 127
            || b[0] == 0
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && b[1] is >= 64 and <= 127)
            || b[0] >= 224);
    }

    /// <summary>The readable text of a page: title, description and visible text, no scripts or styles, capped.</summary>
    public static string HtmlToText(string html, int maxChars = 20_000)
    {
        var title = Match(TitleTag(), html);
        var description = Match(MetaDescription(), html) ?? Match(MetaOgDescription(), html);
        var body = ScriptsAndStyles().Replace(html, " ");
        body = Comments().Replace(body, " ");
        body = Tags().Replace(body, " ");
        body = WebUtility.HtmlDecode(body);
        body = Whitespace().Replace(body, " ").Trim();

        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(title)) text.AppendLine(WebUtility.HtmlDecode(title.Trim()));
        if (!string.IsNullOrWhiteSpace(description)) text.AppendLine(WebUtility.HtmlDecode(description.Trim()));
        text.Append(body);
        return text.Length <= maxChars ? text.ToString() : text.ToString(0, maxChars);
    }

    /// <summary>The text of a GitHub profile from the public API answers (user, repositories, profile README).</summary>
    public static string GitHubToText(string userJson, string? reposJson, string? readme)
    {
        using var user = JsonDocument.Parse(userJson);
        var u = user.RootElement;
        var text = new StringBuilder();
        string? S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        text.AppendLine($"GitHub profile: {S(u, "login")}");
        foreach (var (label, key) in new[] { ("Name", "name"), ("Bio", "bio"), ("Company", "company"), ("Location", "location"), ("Website", "blog") })
        {
            if (S(u, key) is { Length: > 0 } value) text.AppendLine($"{label}: {value}");
        }

        if (u.TryGetProperty("public_repos", out var count) && count.ValueKind == JsonValueKind.Number)
        {
            text.AppendLine($"Public repositories: {count.GetInt32()}");
        }

        if (reposJson is not null)
        {
            using var repos = JsonDocument.Parse(reposJson);
            var lines = new List<string>();
            foreach (var r in repos.RootElement.EnumerateArray())
            {
                if (r.TryGetProperty("fork", out var fork) && fork.ValueKind == JsonValueKind.True) continue;
                var line = $"- {S(r, "name")}";
                if (S(r, "language") is { } lang) line += $" ({lang})";
                if (S(r, "description") is { Length: > 0 } d) line += $": {d}";
                lines.Add(line);
            }

            if (lines.Count > 0)
            {
                text.AppendLine("Own repositories:");
                foreach (var l in lines.Take(30)) text.AppendLine(l);
            }
        }

        if (!string.IsNullOrWhiteSpace(readme))
        {
            text.AppendLine("Profile README:");
            text.AppendLine(readme.Length <= 8000 ? readme : readme[..8000]);
        }

        return text.ToString();
    }

    /// <summary>The text of a GitLab profile from the public API answers (user lookup, own projects); null when GitLab has no such user.</summary>
    public static string? GitLabToText(string usersJson, string? projectsJson)
    {
        using var users = JsonDocument.Parse(usersJson);
        if (users.RootElement.ValueKind != JsonValueKind.Array || users.RootElement.GetArrayLength() == 0)
        {
            return null;
        }

        var u = users.RootElement[0];
        var text = new StringBuilder();
        string? S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        text.AppendLine($"GitLab profile: {S(u, "username")}");
        foreach (var (label, key) in new[] { ("Name", "name"), ("Bio", "bio"), ("Job title", "job_title"), ("Organization", "organization"), ("Location", "location"), ("Website", "website_url") })
        {
            if (S(u, key) is { Length: > 0 } value) text.AppendLine($"{label}: {value}");
        }

        if (projectsJson is not null)
        {
            using var projects = JsonDocument.Parse(projectsJson);
            var lines = new List<string>();
            foreach (var p in projects.RootElement.EnumerateArray())
            {
                if (p.TryGetProperty("forked_from_project", out var forked) && forked.ValueKind == JsonValueKind.Object) continue;
                var line = $"- {S(p, "name")}";
                if (S(p, "description") is { Length: > 0 } d) line += $": {d}";
                lines.Add(line);
            }

            if (lines.Count > 0)
            {
                text.AppendLine("Own projects:");
                foreach (var l in lines.Take(30)) text.AppendLine(l);
            }
        }

        return text.ToString();
    }

    /// <summary>The text of a Mastodon account from its public API answer (name, bio, profile fields), without markup.</summary>
    public static string MastodonToText(string accountJson)
    {
        using var account = JsonDocument.Parse(accountJson);
        var a = account.RootElement;
        string? S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string Plain(string? html) => Whitespace().Replace(WebUtility.HtmlDecode(Tags().Replace(html ?? "", " ")), " ").Trim();

        var text = new StringBuilder();
        text.AppendLine($"Mastodon profile: {S(a, "acct")}");
        if (S(a, "display_name") is { Length: > 0 } name) text.AppendLine($"Name: {name}");
        if (Plain(S(a, "note")) is { Length: > 0 } bio) text.AppendLine($"Bio: {bio}");
        if (a.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fields.EnumerateArray())
            {
                if (S(f, "name") is { Length: > 0 } key && Plain(S(f, "value")) is { Length: > 0 } value) text.AppendLine($"{key}: {value}");
            }
        }

        return text.ToString();
    }

    /// <summary>The text of a Stack Overflow user from the public API answer (name, location, about me, website); empty when there is no such user.</summary>
    public static string StackOverflowToText(string usersJson)
    {
        using var answer = JsonDocument.Parse(usersJson);
        if (!answer.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
        {
            return "";
        }

        var u = items[0];
        string? S(string name) => u.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string Plain(string? html) => Whitespace().Replace(WebUtility.HtmlDecode(Tags().Replace(html ?? "", " ")), " ").Trim();

        var text = new StringBuilder();
        text.AppendLine($"Stack Overflow profile: {WebUtility.HtmlDecode(S("display_name"))}");
        if (S("location") is { Length: > 0 } location) text.AppendLine($"Location: {WebUtility.HtmlDecode(location)}");
        if (Plain(S("about_me")) is { Length: > 0 } about) text.AppendLine($"About: {about}");
        if (S("website_url") is { Length: > 0 } website) text.AppendLine($"Website: {website}");
        return text.ToString();
    }

    private static string? Match(Regex regex, string input) => regex.Match(input) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,254}$")]
    private static partial Regex GitLabUserName();

    [GeneratedRegex(@"^[0-9]{1,10}$")]
    private static partial Regex StackOverflowId();

    [GeneratedRegex(@"^[A-Za-z0-9_]{1,30}$")]
    private static partial Regex MastodonUserName();

    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?$")]
    private static partial Regex GitHubUserName();

    [GeneratedRegex("<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline, MatchTimeoutMs)]
    private static partial Regex TitleTag();

    [GeneratedRegex("<meta[^>]+name=[\"']description[\"'][^>]+content=[\"'](.*?)[\"']", RegexOptions.IgnoreCase | RegexOptions.Singleline, MatchTimeoutMs)]
    private static partial Regex MetaDescription();

    [GeneratedRegex("<meta[^>]+property=[\"']og:description[\"'][^>]+content=[\"'](.*?)[\"']", RegexOptions.IgnoreCase | RegexOptions.Singleline, MatchTimeoutMs)]
    private static partial Regex MetaOgDescription();

    [GeneratedRegex("<(script|style|noscript|svg|head)\\b.*?</\\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline, MatchTimeoutMs)]
    private static partial Regex ScriptsAndStyles();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline, MatchTimeoutMs)]
    private static partial Regex Comments();

    [GeneratedRegex("<[^>]+>", RegexOptions.None, MatchTimeoutMs)]
    private static partial Regex Tags();

    [GeneratedRegex("\\s+")]
    private static partial Regex Whitespace();
}
