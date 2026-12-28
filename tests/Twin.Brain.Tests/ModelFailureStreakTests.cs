namespace Twin.Brain.Tests;

public class ModelFailureStreakTests
{
    [Fact]
    public void Nothing_is_reported_until_the_model_has_failed_several_turns_in_a_row()
    {
        var streak = new ModelFailureStreak();
        Assert.Null(streak.Problem());

        streak.Record(failed: true);
        streak.Record(failed: true);
        Assert.Null(streak.Problem());

        streak.Record(failed: true);
        Assert.Contains("3", streak.Problem());
    }

    [Fact]
    public void One_good_turn_clears_it()
    {
        var streak = new ModelFailureStreak();
        for (var i = 0; i < 5; i++)
        {
            streak.Record(failed: true);
        }

        streak.Record(failed: false);

        Assert.Null(streak.Problem());
    }

    [Fact]
    public async Task Concurrent_turns_are_counted_without_loss()
    {
        var streak = new ModelFailureStreak();
        await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() => streak.Record(failed: true))));

        Assert.Contains("100", streak.Problem());
    }
}
