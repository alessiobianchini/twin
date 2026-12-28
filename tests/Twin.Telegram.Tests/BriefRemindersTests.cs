using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class BriefRemindersTests
{
    [Fact]
    public void The_brief_asks_for_todays_reminders_in_both_languages()
    {
        Assert.All(BotText.All, t =>
        {
            Assert.Contains("list_reminders", t.BriefPrompt);
            Assert.Contains("{0}", t.BriefPrompt);
        });
    }
}
