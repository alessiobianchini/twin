using System.Collections.Concurrent;

namespace Twin.Brain.Reminders;

/// <summary>
/// When each channel last asked for its reminders, which it does every half minute: a channel that was here and went quiet has stopped.
/// Kept in memory only, so a channel never seen since the Brain started is not reported.
/// </summary>
public sealed class ChannelPresence(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new();

    public void Seen(string channel) => _seen[channel] = time.GetUtcNow();

    /// <returns>How long the channel has been quiet, or null when it was never seen.</returns>
    public TimeSpan? Quiet(string channel) => _seen.TryGetValue(channel, out var last) ? time.GetUtcNow() - last : null;
}
