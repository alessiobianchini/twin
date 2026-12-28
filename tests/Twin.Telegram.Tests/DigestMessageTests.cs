using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class DigestMessageTests
{
    private static DigestEntry Entry(string tool, string? summary = null, bool error = false) => new(DateTimeOffset.UnixEpoch, tool, summary, error);

    [Fact]
    public void Nothing_done_means_no_message() => Assert.Null(DigestMessage.Format([], BotText.English));

    [Fact]
    public void Each_action_is_a_line_under_the_title_and_a_failure_is_marked()
    {
        var message = DigestMessage.Format([Entry("remember", "Saved fact x."), Entry("schedule_reminder", error: true)], BotText.English);

        Assert.Equal($"{BotText.English.DigestTitle}\n• remember — Saved fact x.\n⚠️ schedule_reminder", message);
    }

    [Fact]
    public void A_long_list_is_cut_and_says_how_many_more()
    {
        var entries = Enumerable.Range(1, 11).Select(i => Entry("remember", $"fact {i}")).ToList();

        var lines = DigestMessage.Format(entries, BotText.Italian)!.Split('\n');

        Assert.Equal(1 + DigestMessage.MaxLines + 1, lines.Length);
        Assert.Contains("3", lines[^1]);
        Assert.StartsWith(BotText.Italian.DigestTitle, lines[0]);
    }

    [Fact]
    public void Both_languages_have_the_texts()
    {
        Assert.All(BotText.All, t => Assert.False(string.IsNullOrWhiteSpace(t.DigestTitle + t.DigestMore)));
    }
}
