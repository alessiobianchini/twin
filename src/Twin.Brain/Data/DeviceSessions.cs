using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Twin.Brain.Data;

/// <summary>A signed-in device. The token is shown once; only its hash is stored, so a leaked database cannot sign anyone in.</summary>
public sealed class DeviceSession
{
    public Guid Id { get; set; }
    public required string TokenHash { get; set; }
    public required string Label { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed record DeviceSessionInfo(Guid Id, string Label, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt);

public sealed record CreateSession(string? Label);

public static class DeviceSessions
{
    public const string Prefix = "tws_";
    public const int MaxLabelLength = 80;
    private static readonly TimeSpan SeenGranularity = TimeSpan.FromMinutes(1);

    public static string CleanLabel(string? label)
    {
        var text = label?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return "Browser";
        }

        return text.Length > MaxLabelLength ? text[..MaxLabelLength] : text;
    }

    public static async Task<(DeviceSession Session, string Token)> CreateAsync(TwinDbContext db, string? label, TimeProvider time, CancellationToken ct)
    {
        var token = Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var now = time.GetUtcNow();
        var session = new DeviceSession { Id = Guid.CreateVersion7(), TokenHash = Hash(token), Label = CleanLabel(label), CreatedAt = now, LastSeenAt = now };
        db.DeviceSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return (session, token);
    }

    /// <summary>The session for this token, or null when it is unknown, not a session token, or revoked.</summary>
    public static async Task<DeviceSession?> FindActiveAsync(TwinDbContext db, string token, TimeProvider time, CancellationToken ct)
    {
        if (!token.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var hash = Hash(token);
        var session = await db.DeviceSessions.FirstOrDefaultAsync(s => s.TokenHash == hash && s.RevokedAt == null, ct);
        var now = time.GetUtcNow();
        if (session is not null && now - session.LastSeenAt > SeenGranularity)
        {
            session.LastSeenAt = now;
            await db.SaveChangesAsync(ct);
        }

        return session;
    }

    public static async Task<IReadOnlyList<DeviceSessionInfo>> ListAsync(TwinDbContext db, CancellationToken ct) =>
        await db.DeviceSessions.AsNoTracking()
            .Where(s => s.RevokedAt == null)
            .OrderByDescending(s => s.LastSeenAt)
            .Select(s => new DeviceSessionInfo(s.Id, s.Label, s.CreatedAt, s.LastSeenAt))
            .ToListAsync(ct);

    /// <returns>False when there is no such active session.</returns>
    public static async Task<bool> RevokeAsync(TwinDbContext db, Guid id, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return await db.DeviceSessions.Where(s => s.Id == id && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), ct) > 0;
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>Compares a presented key with the configured one. While a key is being rotated the previous one is accepted too.</summary>
public static class ApiKeyMatch
{
    public static bool Matches(string provided, string current, string? previous) =>
        Equal(provided, current) || (!string.IsNullOrEmpty(previous) && Equal(provided, previous));

    public static bool MatchesService(string provided, string serviceKey) =>
        !string.IsNullOrEmpty(serviceKey) && Equal(provided, serviceKey);

    private static bool Equal(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
