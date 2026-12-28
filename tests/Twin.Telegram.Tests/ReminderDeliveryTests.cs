using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class ReminderDeliveryTests
{
    private static ReminderDto R(string text) => new(Guid.NewGuid(), text, DateTimeOffset.UnixEpoch, false);

    [Fact]
    public async Task Every_reminder_is_sent_and_none_is_released_when_all_go_through()
    {
        List<string> sent = [];
        IReadOnlyCollection<Guid>? released = null;

        await ReminderDelivery.DeliverAsync([R("a"), R("b")], r => { sent.Add(r.Text); return Task.CompletedTask; }, ids => { released = ids; return Task.CompletedTask; });

        Assert.Equal(["a", "b"], sent);
        Assert.Null(released);
    }

    [Fact]
    public async Task A_reminder_that_could_not_be_sent_is_released_and_the_others_still_go()
    {
        var (a, b, c) = (R("a"), R("b"), R("c"));
        List<string> sent = [];
        IReadOnlyCollection<Guid>? released = null;

        await ReminderDelivery.DeliverAsync([a, b, c],
            r => r.Text == "b" ? throw new HttpRequestException("telegram is down") : Task.Run(() => sent.Add(r.Text)),
            ids => { released = ids; return Task.CompletedTask; });

        Assert.Equal(["a", "c"], sent);
        Assert.Equal([b.Id], released);
    }

    [Fact]
    public async Task A_stop_request_is_not_swallowed()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ReminderDelivery.DeliverAsync([R("a")], _ => throw new OperationCanceledException(), _ => Task.CompletedTask));
    }
}
