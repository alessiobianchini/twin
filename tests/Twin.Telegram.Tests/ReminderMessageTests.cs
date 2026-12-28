using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class ReminderMessageTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    [Fact]
    public void A_reminder_on_time_is_the_bell_and_the_text() =>
        Assert.Equal("⏰ Call Marco", ReminderMessage.Format(new ReminderDto(Guid.NewGuid(), "Call Marco", new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero), false), Rome));

    [Fact]
    public void A_late_reminder_says_when_it_was_due_in_the_users_zone() =>
        Assert.Equal("⏰ 23/12 09:00 · Call Marco", ReminderMessage.Format(new ReminderDto(Guid.NewGuid(), "Call Marco", new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero), true), Rome));
}
