using Twin.Brain;

namespace Twin.Brain.Tests;

public class AuthThrottleTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static void Fail(AuthThrottle t, string client, int times)
    {
        for (var i = 0; i < times; i++) t.RecordFailure(client);
    }

    [Fact]
    public void Nine_wrong_keys_in_a_minute_do_not_lock()
    {
        var t = new AuthThrottle(new Clock());
        Fail(t, "1.1.1.1", 9);
        Assert.Null(t.RetryAfter("1.1.1.1"));
    }

    [Fact]
    public void The_tenth_wrong_key_locks_that_client_only()
    {
        var t = new AuthThrottle(new Clock());
        Fail(t, "1.1.1.1", 10);

        Assert.NotNull(t.RetryAfter("1.1.1.1"));
        Assert.Null(t.RetryAfter("2.2.2.2"));
    }

    [Fact]
    public void The_lock_ends_and_the_next_one_is_longer()
    {
        var clock = new Clock();
        var t = new AuthThrottle(clock);
        Fail(t, "c", 10);
        var first = t.RetryAfter("c")!.Value;

        clock.Now += first + TimeSpan.FromSeconds(1);
        Assert.Null(t.RetryAfter("c"));

        Fail(t, "c", 10);
        Assert.True(t.RetryAfter("c")!.Value > first);
    }

    [Fact]
    public void Failures_older_than_a_minute_are_forgotten()
    {
        var clock = new Clock();
        var t = new AuthThrottle(clock);
        Fail(t, "c", 9);
        clock.Now += TimeSpan.FromSeconds(61);
        Fail(t, "c", 9);

        Assert.Null(t.RetryAfter("c"));
    }

    [Fact]
    public void A_correct_key_clears_the_count()
    {
        var t = new AuthThrottle(new Clock());
        Fail(t, "c", 9);
        t.RecordSuccess("c");
        Fail(t, "c", 9);

        Assert.Null(t.RetryAfter("c"));
    }

    [Fact]
    public void The_lock_has_a_ceiling_so_the_owner_is_never_out_for_long()
    {
        var clock = new Clock();
        var t = new AuthThrottle(clock);
        TimeSpan last = default;
        for (var round = 0; round < 12; round++)
        {
            Fail(t, "c", 10);
            last = t.RetryAfter("c")!.Value;
            clock.Now += last + TimeSpan.FromSeconds(1);
        }

        Assert.True(last <= TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void Tracking_many_clients_stays_bounded()
    {
        var clock = new Clock();
        var t = new AuthThrottle(clock);
        for (var i = 0; i < 20_000; i++) t.RecordFailure("ip-" + i);
        clock.Now += TimeSpan.FromHours(1);
        t.RecordFailure("fresh");

        Assert.True(t.TrackedClients < 20_000);
    }
}
