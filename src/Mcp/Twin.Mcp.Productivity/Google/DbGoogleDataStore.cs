using Google.Apis.Json;
using Google.Apis.Util.Store;
using Twin.Mcp.Productivity.Data;
using Twin.Mcp.Productivity.Security;

namespace Twin.Mcp.Productivity.Google;

/// <summary>Google OAuth tokens stored in Postgres, encrypted like the Microsoft token caches. Keys are account names.</summary>
public sealed class DbGoogleDataStore(IServiceScopeFactory scopes, TokenProtector protector, TimeProvider time) : IDataStore
{
    public const string KeyPrefix = GoogleAccounts.ProviderName + ":";

    private static string Key(string key) => KeyPrefix + key;

    public async Task StoreAsync<T>(string key, T value)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        var data = protector.Protect(System.Text.Encoding.UTF8.GetBytes(NewtonsoftJsonSerializer.Instance.Serialize(value)));
        var entry = await db.TokenCaches.FindAsync(Key(key));
        if (entry is null)
        {
            db.TokenCaches.Add(new TokenCacheEntry { Key = Key(key), Data = data, UpdatedAt = time.GetUtcNow() });
        }
        else
        {
            entry.Data = data;
            entry.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync();
    }

    public async Task<T> GetAsync<T>(string key)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        var entry = await db.TokenCaches.FindAsync(Key(key));
        return entry is null
            ? default!
            : NewtonsoftJsonSerializer.Instance.Deserialize<T>(System.Text.Encoding.UTF8.GetString(protector.Unprotect(entry.Data)));
    }

    public async Task DeleteAsync<T>(string key)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        if (await db.TokenCaches.FindAsync(Key(key)) is { } entry)
        {
            db.TokenCaches.Remove(entry);
            await db.SaveChangesAsync();
        }
    }

    /// <summary>Not used by the OAuth flow; refusing it avoids wiping every account by mistake.</summary>
    public Task ClearAsync() => throw new NotSupportedException();
}
