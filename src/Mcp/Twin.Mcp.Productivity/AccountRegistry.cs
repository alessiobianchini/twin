using Twin.Mcp.Productivity.CalDav;
using Twin.Mcp.Productivity.Data;
using Twin.Mcp.Productivity.Google;
using Twin.Mcp.Productivity.Microsoft;
using Microsoft.EntityFrameworkCore;

namespace Twin.Mcp.Productivity;

public sealed class AccountRegistry(ProductivityDbContext db, MicrosoftAccounts microsoft, GoogleAccounts google, CalDavAccounts calDav) : IAccountRegistry
{
    /// <summary>
    /// The Google library removes the saved token when Google refuses to renew it, so a Google account without a token is one whose
    /// sign-in expired or was revoked. CalDAV accounts come from configuration, not the database, and are added after the linked ones;
    /// a configured name that clashes with a linked account is left out so the linked one wins.
    /// </summary>
    public async Task<IReadOnlyList<AccountInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var linked = await db.Accounts
            .AsNoTracking()
            .OrderBy(a => a.CreatedAt)
            .Select(a => new AccountInfo(a.Name, a.Provider, a.Username,
                a.Provider == GoogleAccounts.ProviderName && !db.TokenCaches.Any(t => t.Key == DbGoogleDataStore.KeyPrefix + a.Name)))
            .ToListAsync(cancellationToken);

        var names = linked.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. linked, .. calDav.List().Where(a => names.Add(a.Name))];
    }

    public async Task<IProductivityProvider> GetProviderAsync(AccountInfo account, CancellationToken cancellationToken)
    {
        if (account.Provider == CalDavAccounts.ProviderName)
        {
            return calDav.GetProvider(account.Name);
        }

        var linked = await db.Accounts.AsNoTracking().SingleAsync(a => a.Name == account.Name, cancellationToken);
        return linked.Provider switch
        {
            MicrosoftAccounts.ProviderName => await microsoft.GetProviderAsync(linked, cancellationToken),
            GoogleAccounts.ProviderName => await google.GetProviderAsync(linked, cancellationToken),
            _ => throw new InvalidOperationException($"Unsupported provider '{linked.Provider}'."),
        };
    }
}

/// <summary>Account management tools. Linking is a write: it adds an account but sends nothing.</summary>
[ModelContextProtocol.Server.McpServerToolType]
public sealed class AccountTools(MicrosoftAccounts microsoft, GoogleAccounts google)
{
    [ModelContextProtocol.Server.McpServerTool(Name = "connect_google_account", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [System.ComponentModel.Description(
        "Links a Google account (Gmail, Google Calendar, Google Tasks). " +
        "Returns a sign-in link that the user must open in a browser on the machine that runs Twin. " +
        "If the sign-in of an account expired, use its existing name to link it again.")]
    public Task<string> ConnectGoogleAccountAsync(
        [System.ComponentModel.Description("Short name for the account, e.g. 'gmail' or 'famiglia'.")] string name,
        CancellationToken cancellationToken = default) =>
        google.StartLinkAsync(name, cancellationToken);

    [ModelContextProtocol.Server.McpServerTool(Name = "connect_microsoft_account", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [System.ComponentModel.Description(
        "Links a Microsoft account (Outlook.com or Microsoft 365) for email, calendar and tasks. " +
        "Returns a URL and a code that the user must enter to sign in. " +
        "If the sign-in of an account expired, use its existing name to link it again.")]
    public Task<string> ConnectMicrosoftAccountAsync(
        [System.ComponentModel.Description("Short name for the account, e.g. 'personale' or 'lavoro'.")] string name,
        CancellationToken cancellationToken = default) =>
        microsoft.StartLinkAsync(name, cancellationToken);
}
