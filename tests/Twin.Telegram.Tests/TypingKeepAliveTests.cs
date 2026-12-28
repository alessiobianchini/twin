using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class TypingKeepAliveTests
{
    [Fact]
    public async Task The_indicator_is_sent_again_while_the_work_runs()
    {
        var sent = 0;

        var result = await TypingKeepAlive.WhileAsync(_ => { Interlocked.Increment(ref sent); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(10),
            async () =>
            {
                // The work lasts until the indicator was resent, however slow the machine is (at most 5 s).
                for (var i = 0; i < 500 && Volatile.Read(ref sent) < 3; i++)
                {
                    await Task.Delay(10);
                }

                return 42;
            }, default);

        Assert.Equal(42, result);
        Assert.True(sent >= 3, $"sent {sent} times");
    }

    [Fact]
    public async Task The_indicator_stops_when_the_work_is_done()
    {
        var sent = 0;

        await TypingKeepAlive.WhileAsync(_ => { Interlocked.Increment(ref sent); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(10),
            () => Task.FromResult(1), default);
        var atEnd = Volatile.Read(ref sent);
        await Task.Delay(60);

        Assert.Equal(atEnd, Volatile.Read(ref sent));
    }

    [Fact]
    public async Task A_failing_indicator_never_breaks_the_work()
    {
        var result = await TypingKeepAlive.WhileAsync(_ => throw new HttpRequestException("telegram is down"), TimeSpan.FromMilliseconds(10),
            async () => { await Task.Delay(50); return "ok"; }, default);

        Assert.Equal("ok", result);
    }

    [Fact]
    public async Task The_error_of_the_work_is_not_hidden()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => TypingKeepAlive.WhileAsync<int>(_ => Task.CompletedTask, TimeSpan.FromMilliseconds(10),
            () => throw new InvalidOperationException("brain failed"), default));
    }
}
