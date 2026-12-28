using Azure.Identity;
using Twin.Mcp.Productivity.Data;
using Twin.Mcp.Productivity.Security;

namespace Twin.Mcp.Productivity.Microsoft;

/// <summary>
/// MSAL token cache of one account, stored encrypted in Postgres instead of the OS keychain,
/// so it works the same on a PC, in a homelab container and in the cloud.
/// </summary>
public sealed class DbTokenCache(string key, IServiceScopeFactory scopes, TokenProtector protector, TimeProvider time)
    : UnsafeTokenCacheOptions
{
    protected override async Task<ReadOnlyMemory<byte>> RefreshCacheAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        var entry = await db.TokenCaches.FindAsync(key);
        return entry is null ? ReadOnlyMemory<byte>.Empty : protector.Unprotect(entry.Data);
    }

    protected override async Task TokenCacheUpdatedAsync(TokenCacheUpdatedArgs tokenCacheUpdatedArgs)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        var data = protector.Protect(tokenCacheUpdatedArgs.UnsafeCacheData.Span);
        var entry = await db.TokenCaches.FindAsync(key);
        if (entry is null)
        {
            db.TokenCaches.Add(new TokenCacheEntry { Key = key, Data = data, UpdatedAt = time.GetUtcNow() });
        }
        else
        {
            entry.Data = data;
            entry.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync();
    }
}
