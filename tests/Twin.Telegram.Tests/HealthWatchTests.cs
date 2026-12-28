using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class HealthWatchTests
{
    private static DependencyStatus Up(string name) => new(name, true, "ok");
    private static DependencyStatus Down(string name, string detail = "no answer") => new(name, false, detail);

    [Fact]
    public void A_healthy_system_says_nothing()
    {
        var watch = new HealthWatch();

        Assert.Null(watch.Observe([Up("database"), Up("model")], BotText.English));
    }

    [Fact]
    public void One_failed_check_is_not_reported_but_two_in_a_row_are_once()
    {
        var watch = new HealthWatch();

        Assert.Null(watch.Observe([Down("model")], BotText.English));
        var message = watch.Observe([Down("model", "timed out")], BotText.English);
        Assert.Equal(string.Format(BotText.English.HealthDown, "• model — timed out"), message);
        Assert.Null(watch.Observe([Down("model")], BotText.English));
    }

    [Fact]
    public void A_blip_that_recovers_before_confirmation_is_never_reported()
    {
        var watch = new HealthWatch();

        Assert.Null(watch.Observe([Down("model")], BotText.English));
        Assert.Null(watch.Observe([Up("model")], BotText.English));
        Assert.Null(watch.Observe([Down("model")], BotText.English));
    }

    [Fact]
    public void Coming_back_after_an_alert_is_announced_once()
    {
        var watch = new HealthWatch();
        watch.Observe([Down("model")], BotText.Italian);
        watch.Observe([Down("model")], BotText.Italian);

        var message = watch.Observe([Up("model")], BotText.Italian);

        Assert.Equal(string.Format(BotText.Italian.HealthUp, "model"), message);
        Assert.Null(watch.Observe([Up("model")], BotText.Italian));
    }

    [Fact]
    public void A_second_failure_is_reported_while_the_first_stays_quiet()
    {
        var watch = new HealthWatch();
        watch.Observe([Down("model"), Up("embeddings")], BotText.English);
        watch.Observe([Down("model"), Up("embeddings")], BotText.English);
        watch.Observe([Down("model"), Down("embeddings")], BotText.English);

        var message = watch.Observe([Down("model"), Down("embeddings", "refused")], BotText.English);

        Assert.Equal(string.Format(BotText.English.HealthDown, "• embeddings — refused"), message);
    }

    [Fact]
    public void A_brain_that_cannot_be_reached_is_reported_after_two_checks_and_when_it_is_back()
    {
        var watch = new HealthWatch();

        Assert.Null(watch.Observe(HealthWatch.Unreached("not reachable"), BotText.English));
        Assert.Equal(string.Format(BotText.English.HealthDown, "• brain — not reachable"), watch.Observe(HealthWatch.Unreached("not reachable"), BotText.English));
        Assert.Equal(string.Format(BotText.English.HealthUp, "brain"), watch.Observe(HealthWatch.Reached([Up("model")]), BotText.English));
    }

    [Fact]
    public void Both_languages_have_the_texts()
    {
        Assert.All(BotText.All, t => Assert.Contains("{0}", t.HealthDown + t.HealthUp));
    }
}
