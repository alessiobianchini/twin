using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class ReminderListTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    [Fact]
    public void A_reminder_shows_when_in_the_users_time_and_what_and_how_often()
    {
        var line = ReminderMessage.FormatUpcoming(new UpcomingReminderDto(Guid.NewGuid(), "call Marco", new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero), "weekly"), Rome);

        Assert.Equal("⏰ 30/12 09:00 · call Marco (weekly)", line);
    }

    [Fact]
    public void A_single_reminder_has_no_repeat_note()
    {
        var line = ReminderMessage.FormatUpcoming(new UpcomingReminderDto(Guid.NewGuid(), "call Marco", new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.Zero), null), Rome);

        Assert.Equal("⏰ 01/07 10:00 · call Marco", line);
    }

    [Fact]
    public void A_cancel_button_round_trips()
    {
        var id = Guid.NewGuid();

        Assert.True(TelegramProtocol.TryParseCancelReminderCallback(TelegramProtocol.FormatCancelReminderCallback(id), out var parsed));
        Assert.Equal(id, parsed);
        Assert.False(TelegramProtocol.TryParseCancelReminderCallback("c:" + id.ToString("N"), out _));
        Assert.False(TelegramProtocol.TryParseCancelReminderCallback(null, out _));
    }

    [Fact]
    public void The_command_works_in_both_languages_and_the_texts_exist()
    {
        Assert.True(BotText.IsReminders("/reminders"));
        Assert.True(BotText.IsReminders("/promemoria"));
        Assert.False(BotText.IsReminders("/new"));
        Assert.All(BotText.All, t =>
            Assert.False(string.IsNullOrWhiteSpace(t.RemindersNone + t.ReminderCancelled)));
    }
}
