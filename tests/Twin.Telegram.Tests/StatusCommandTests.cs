using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class StatusCommandTests
{
    [Fact]
    public void Each_part_gets_a_line_with_a_mark_and_the_detail_when_it_fails()
    {
        var text = HealthWatch.FormatStatus(
        [
            new DependencyStatus("postgres", true, "ok"),
            new DependencyStatus("embeddings", false, "connection refused"),
        ]);

        Assert.Equal("✅ postgres\n❌ embeddings: connection refused", text);
    }

    [Fact]
    public void An_empty_list_says_nothing_was_checked() => Assert.Equal("", HealthWatch.FormatStatus([]));

    [Fact]
    public void The_command_works_in_both_languages()
    {
        Assert.True(BotText.IsStatus("/status"));
        Assert.True(BotText.IsStatus("/stato"));
        Assert.False(BotText.IsStatus("/new"));
    }
}
