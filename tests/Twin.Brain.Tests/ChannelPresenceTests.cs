using Twin.Brain.Reminders;

namespace Twin.Brain.Tests;

public class ChannelPresenceTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_channel_that_stops_asking_is_quiet_since_its_last_request()
    {
        var clock = new Clock();
        var presence = new ChannelPresence(clock);

        Assert.Null(presence.Quiet("telegram"));
        presence.Seen("telegram");
        clock.Now += TimeSpan.FromMinutes(3);

        Assert.Equal(TimeSpan.FromMinutes(3), presence.Quiet("telegram"));
        presence.Seen("telegram");
        Assert.Equal(TimeSpan.Zero, presence.Quiet("telegram"));
        Assert.Null(presence.Quiet("desktop"));
    }
}
