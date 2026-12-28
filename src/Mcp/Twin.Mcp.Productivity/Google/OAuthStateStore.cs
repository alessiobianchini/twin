using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Twin.Mcp.Productivity.Google;

/// <summary>
/// One-time OAuth "state" values that tie a browser callback to the account name that started the login.
/// Kept in memory: after a restart the user simply asks to link the account again.
/// </summary>
public sealed class OAuthStateStore(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, (string AccountName, DateTimeOffset ExpiresAt)> _states = new(StringComparer.Ordinal);

    public string Create(string accountName)
    {
        var now = time.GetUtcNow();
        foreach (var (key, entry) in _states)
        {
            if (entry.ExpiresAt <= now)
            {
                _states.TryRemove(key, out _);
            }
        }

        var state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _states[state] = (accountName, now + Lifetime);
        return state;
    }

    /// <summary>Returns the account name once; false when the state is unknown, already used or expired.</summary>
    public bool TryConsume(string? state, out string accountName)
    {
        accountName = "";
        if (string.IsNullOrEmpty(state) || !_states.TryRemove(state, out var entry) || entry.ExpiresAt <= time.GetUtcNow())
        {
            return false;
        }

        accountName = entry.AccountName;
        return true;
    }
}
