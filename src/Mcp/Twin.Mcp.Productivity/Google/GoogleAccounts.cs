using System.Collections.Concurrent;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Calendar.v3;
using Google.Apis.Gmail.v1;
using Google.Apis.Services;
using Google.Apis.Tasks.v1;
using Twin.Mcp.Productivity.Data;
using Twin.Mcp.Productivity.Microsoft;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModelContextProtocol;

namespace Twin.Mcp.Productivity.Google;

/// <summary>
/// Links Google accounts with the authorization code flow. Google allows no Gmail or Calendar scopes in the
/// device flow, so the user opens a URL and Google redirects the browser back to this server.
/// </summary>
public sealed class GoogleAccounts(
    IServiceScopeFactory scopes,
    DbGoogleDataStore dataStore,
    OAuthStateStore states,
    IOptions<ProductivityOptions> options,
    TimeProvider time,
    ILogger<GoogleAccounts> logger)
{
    public const string ProviderName = "google";

    private static readonly string[] Scopes =
    [
        GmailService.Scope.GmailReadonly,
        GmailService.Scope.GmailCompose, // drafts and sending
        CalendarService.Scope.CalendarEvents,
        TasksService.Scope.Tasks,
    ];

    private readonly ConcurrentDictionary<string, GoogleProvider> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<GoogleAuthorizationCodeFlow> _flow = new(() => new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
    {
        ClientSecrets = new ClientSecrets { ClientId = options.Value.Google.ClientId, ClientSecret = options.Value.Google.ClientSecret },
        Scopes = Scopes,
        DataStore = dataStore,
        // Always show the consent screen, so Google returns a refresh token even for an account linked before.
        Prompt = "consent",
    }));

    private ProductivityOptions.GoogleOptions Google => options.Value.Google;

    /// <summary>Returns the sign-in URL for the user. The account is saved when Google calls back.</summary>
    public async Task<string> StartLinkAsync(string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Google.ClientId) || string.IsNullOrWhiteSpace(Google.ClientSecret))
        {
            throw new McpException("Google accounts are not configured: set the google-client-id and google-client-secret parameters.");
        }

        name = await AccountNames.EnsureAvailableAsync(name, scopes, cancellationToken, relink: ProviderName);

        var request = _flow.Value.CreateAuthorizationCodeRequest(Google.RedirectUri);
        request.State = states.Create(name);
        var minutes = (int)OAuthStateStore.Lifetime.TotalMinutes;
        return $"To link '{name}', open this link within {minutes} minutes and sign in with the Google account: {request.Build().AbsoluteUri} " +
               "The link only works in a browser on the machine that runs Twin (it redirects to localhost). Then call list_accounts to check.";
    }

    /// <summary>Handles the browser redirect: exchanges the code, saves the account. Returns a message for the user.</summary>
    public async Task<(bool Success, string Message)> CompleteLinkAsync(string? state, string? code, string? error, CancellationToken cancellationToken)
    {
        if (!states.TryConsume(state, out var name))
        {
            return (false, "Link expired or already used. Ask Twin to link the account again.");
        }

        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
        {
            logger.LogWarning("Google sign-in for {Account} was not completed: {Error}", name, error);
            return (false, "Sign-in was cancelled or refused.");
        }

        // The token is kept aside until the address is checked: signing in with another one must not replace the token of this account.
        var pending = $"pending-{Guid.NewGuid():N}";
        try
        {
            var token = await _flow.Value.ExchangeCodeForTokenAsync(pending, code, Google.RedirectUri, cancellationToken);
            var gmail = new GmailService(Initializer(new UserCredential(_flow.Value, pending, token)));
            var profile = await gmail.Users.GetProfile("me").ExecuteAsync(cancellationToken);

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
            var existing = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Name == name, cancellationToken);
            if (existing is not null &&
                (AccountNames.TakenProblem(name, existing.Provider, ProviderName) ?? RelinkProblem(name, existing.Username, profile.EmailAddress)) is { } problem)
            {
                return (false, problem);
            }

            await dataStore.StoreAsync(name, token);
            if (existing is null)
            {
                db.Accounts.Add(new LinkedAccount
                {
                    Id = Guid.CreateVersion7(),
                    Name = name,
                    Provider = ProviderName,
                    Username = profile.EmailAddress,
                    AuthenticationRecord = "",
                    CreatedAt = time.GetUtcNow(),
                });
                await db.SaveChangesAsync(cancellationToken);
            }

            _providers.TryRemove(name, out _); // it holds the old token
            logger.LogInformation("Linked Google account {Account} ({Username})", name, profile.EmailAddress);
            return (true, $"Account '{name}' linked. You can close this page.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Linking Google account {Account} failed", name);
            return (false, ProviderErrors.Explain(name, ex) ?? "Linking failed. Ask Twin to try again.");
        }
        finally
        {
            await dataStore.DeleteAsync<TokenResponse>(pending);
        }
    }

    public static string? RelinkProblem(string name, string linkedAddress, string signedInAddress) =>
        string.Equals(linkedAddress, signedInAddress, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"'{name}' is linked to {linkedAddress}: sign in with that address, or choose another name.";

    public async Task<GoogleProvider> GetProviderAsync(LinkedAccount account, CancellationToken cancellationToken)
    {
        if (_providers.TryGetValue(account.Name, out var cached))
        {
            return cached;
        }

        var token = await _flow.Value.LoadTokenAsync(account.Name, cancellationToken)
            ?? throw new McpException($"The Google account '{account.Name}' has no token: link it again.");
        var initializer = Initializer(new UserCredential(_flow.Value, account.Name, token));
        var provider = new GoogleProvider(
            new GmailService(initializer),
            new CalendarService(initializer),
            new TasksService(initializer),
            TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone));
        return _providers.GetOrAdd(account.Name, provider);
    }

    private static BaseClientService.Initializer Initializer(UserCredential credential) =>
        new() { HttpClientInitializer = credential, ApplicationName = "Twin" };
}
