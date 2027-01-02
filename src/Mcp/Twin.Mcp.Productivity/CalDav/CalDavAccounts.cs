using Microsoft.Extensions.Options;

namespace Twin.Mcp.Productivity.CalDav;

/// <summary>
/// The CalDAV accounts configured for this install. They live in configuration, not the database: the app-specific password
/// never reaches the chat. Each builds its own <see cref="CalDavProvider"/> on demand over a short-lived HttpClient.
/// </summary>
public sealed class CalDavAccounts(IHttpClientFactory httpFactory, IOptions<ProductivityOptions> options)
{
    public const string ProviderName = "caldav";
    public const string HttpClientName = "caldav";

    public IReadOnlyList<AccountInfo> List() =>
        [.. options.Value.CalDav.Select(c => new AccountInfo(c.Name.Trim().ToLowerInvariant(), ProviderName, c.Username))];

    public IProductivityProvider GetProvider(string name)
    {
        var account = options.Value.CalDav.FirstOrDefault(c => string.Equals(c.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No CalDAV account named '{name}'.");
        return new CalDavProvider(new CalDavClient(httpFactory.CreateClient(HttpClientName), account.Url, account.Username, account.Password));
    }
}
