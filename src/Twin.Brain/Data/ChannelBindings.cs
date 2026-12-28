using Microsoft.EntityFrameworkCore;

namespace Twin.Brain.Data;

/// <summary>Which conversation a channel's chat is in (e.g. Telegram chat 123 → conversation X). Holds ids only, no text.</summary>
public sealed class ChannelBinding
{
    public required string Channel { get; set; }
    public required string ExternalId { get; set; }
    public Guid ConversationId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record BindConversation(Guid ConversationId);

public static class ChannelBindings
{
    public const int MaxKeyLength = 64;

    public static async Task<Guid?> GetAsync(TwinDbContext db, string channel, string externalId, CancellationToken ct)
    {
        Validate(channel, externalId);
        return await db.ChannelBindings.AsNoTracking()
            .Where(b => b.Channel == channel && b.ExternalId == externalId)
            .Select(b => (Guid?)b.ConversationId)
            .FirstOrDefaultAsync(ct);
    }

    /// <returns>False when the conversation does not exist.</returns>
    public static async Task<bool> SetAsync(TwinDbContext db, string channel, string externalId, Guid conversationId, TimeProvider time, CancellationToken ct)
    {
        Validate(channel, externalId);
        if (!await db.Conversations.AnyAsync(c => c.Id == conversationId, ct))
        {
            return false;
        }

        var binding = await db.ChannelBindings.FindAsync([channel, externalId], ct);
        if (binding is null)
        {
            db.ChannelBindings.Add(new ChannelBinding { Channel = channel, ExternalId = externalId, ConversationId = conversationId, UpdatedAt = time.GetUtcNow() });
        }
        else
        {
            binding.ConversationId = conversationId;
            binding.UpdatedAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    public static async Task ClearAsync(TwinDbContext db, string channel, string externalId, CancellationToken ct)
    {
        Validate(channel, externalId);
        await db.ChannelBindings.Where(b => b.Channel == channel && b.ExternalId == externalId).ExecuteDeleteAsync(ct);
    }

    private static void Validate(string channel, string externalId)
    {
        if (string.IsNullOrWhiteSpace(channel) || channel.Length > MaxKeyLength || string.IsNullOrWhiteSpace(externalId) || externalId.Length > MaxKeyLength)
        {
            throw new ArgumentException($"channel and id are required and at most {MaxKeyLength} characters");
        }
    }
}
