using System.Collections.Concurrent;
using System.Text;
using Azure.Core;
using Azure.Identity;
using Twin.Mcp.Productivity.Data;
using Twin.Mcp.Productivity.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using ModelContextProtocol;

namespace Twin.Mcp.Productivity.Microsoft;

/// <summary>
/// Links Microsoft accounts (personal and work) with the device code flow and builds Graph clients for them.
/// The user completes the login on any device, so linking works from Telegram as well as from the PC.
/// </summary>
public sealed class MicrosoftAccounts(
    IServiceScopeFactory scopes,
    TokenProtector protector,
    IOptions<ProductivityOptions> options,
    TimeProvider time,
    IHostApplicationLifetime lifetime,
    ILogger<MicrosoftAccounts> logger)
{
    public const string ProviderName = "microsoft";

    private static readonly string[] GraphScopes =
    [
        "https://graph.microsoft.com/User.Read",
        "https://graph.microsoft.com/Mail.ReadWrite",
        "https://graph.microsoft.com/Mail.Send",
        "https://graph.microsoft.com/Calendars.ReadWrite",
        "https://graph.microsoft.com/Tasks.ReadWrite",
    ];

    private readonly ConcurrentDictionary<string, GraphProvider> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task> _pendingLinks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Starts the device code login and returns the instructions for the user. The login completes in the background.</summary>
    public async Task<string> StartLinkAsync(string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.Microsoft.ClientId))
        {
            throw new McpException("Microsoft accounts are not configured: set the microsoft-client-id parameter.");
        }

        name = await AccountNames.EnsureAvailableAsync(name, scopes, cancellationToken, relink: ProviderName);

        var codeReady = new TaskCompletionSource<DeviceCodeInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var credential = new DeviceCodeCredential(new DeviceCodeCredentialOptions
        {
            ClientId = options.Value.Microsoft.ClientId,
            TenantId = options.Value.Microsoft.TenantId,
            TokenCachePersistenceOptions = Cache(name),
            DeviceCodeCallback = (info, _) =>
            {
                codeReady.TrySetResult(info);
                return Task.CompletedTask;
            },
        });

        var login = CompleteLinkAsync(name, credential, codeReady);
        if (!_pendingLinks.TryAdd(name, login))
        {
            throw new McpException($"A login for '{name}' is already in progress.");
        }

        _ = login.ContinueWith(_ => _pendingLinks.TryRemove(name, out Task? _), TaskScheduler.Default);

        var info = await codeReady.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        return $"To link '{name}', open {info.VerificationUri} and enter the code {info.UserCode} " +
               $"before {TimeZoneInfo.ConvertTime(info.ExpiresOn, TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone)):HH:mm}. " +
               "Sign in with the Microsoft account to link (personal or work). Then call list_accounts to check.";
    }

    public async Task<GraphProvider> GetProviderAsync(LinkedAccount account, CancellationToken cancellationToken)
    {
        if (_providers.TryGetValue(account.Name, out var cached))
        {
            return cached;
        }

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(account.AuthenticationRecord));
        var record = await AuthenticationRecord.DeserializeAsync(stream, cancellationToken);
        var credential = new DeviceCodeCredential(new DeviceCodeCredentialOptions
        {
            ClientId = options.Value.Microsoft.ClientId,
            TenantId = record.TenantId,
            AuthenticationRecord = record,
            TokenCachePersistenceOptions = Cache(account.Name),
            // Never prompt from a tool call: if the refresh token is gone, the user links the account again.
            DisableAutomaticAuthentication = true,
        });

        return _providers.GetOrAdd(account.Name, new GraphProvider(new GraphServiceClient(credential, GraphScopes)));
    }

    private async Task CompleteLinkAsync(string name, DeviceCodeCredential credential, TaskCompletionSource<DeviceCodeInfo> codeReady)
    {
        try
        {
            var record = await credential.AuthenticateAsync(new TokenRequestContext(GraphScopes), lifetime.ApplicationStopping);

            using var stream = new MemoryStream();
            await record.SerializeAsync(stream, lifetime.ApplicationStopping);

            if (await SaveAsync(name, record.Username, Encoding.UTF8.GetString(stream.ToArray()), lifetime.ApplicationStopping) is not null)
            {
                logger.LogWarning("Microsoft account {Account} was not linked again: another address signed in", name);
                return;
            }

            logger.LogInformation("Linked Microsoft account {Account} ({Username})", name, record.Username);
        }
        catch (Exception ex)
        {
            codeReady.TrySetException(ex);
            logger.LogWarning(ex, "Linking Microsoft account {Account} failed", name);
        }
    }

    /// <summary>Saves a completed sign-in: a new account, or a new sign-in of the same one.</summary>
    /// <returns>Why it was not saved, or null.</returns>
    public async Task<string?> SaveAsync(string name, string username, string authenticationRecord, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Name == name, cancellationToken);
        if (account is null)
        {
            db.Accounts.Add(new LinkedAccount
            {
                Id = Guid.CreateVersion7(),
                Name = name,
                Provider = ProviderName,
                Username = username,
                AuthenticationRecord = authenticationRecord,
                CreatedAt = time.GetUtcNow(),
            });
        }
        else if ((AccountNames.TakenProblem(name, account.Provider, ProviderName) ?? AccountNames.RelinkProblem(name, account.Username, username)) is { } problem)
        {
            return problem;
        }
        else
        {
            account.AuthenticationRecord = authenticationRecord;
        }

        await db.SaveChangesAsync(cancellationToken);
        _providers.TryRemove(name, out _); // it holds the old sign-in
        return null;
    }

    private DbTokenCache Cache(string accountName) => new($"{ProviderName}:{accountName}", scopes, protector, time);
}
