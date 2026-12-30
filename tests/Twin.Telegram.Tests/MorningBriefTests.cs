namespace Twin.Telegram.Tests;

public class MorningBriefTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");
    private static readonly string DefaultCron = new MorningBriefOptions().Cron;

    [Fact]
    public void Prompt_is_dated_in_the_user_time_zone()
    {
        // 23:30 UTC on Monday is already Tuesday in Rome.
        var prompt = MorningBrief.BuildPrompt(new DateTimeOffset(2026, 12, 21, 23, 30, 0, TimeSpan.Zero), Rome, BotText.Italian);

        Assert.Contains("martedì 22 dicembre 2026", prompt);
        Assert.Contains("Tuesday 22 December 2026", MorningBrief.BuildPrompt(new DateTimeOffset(2026, 12, 21, 23, 30, 0, TimeSpan.Zero), Rome, BotText.English));
    }

    [Fact]
    public void Prompt_asks_for_calendar_email_and_tasks_without_acting()
    {
        var prompt = MorningBrief.BuildPrompt(new DateTimeOffset(2026, 12, 21, 6, 30, 0, TimeSpan.Zero), Rome, BotText.English);

        Assert.Contains("list_events", prompt);
        Assert.Contains("list_emails", prompt);
        Assert.Contains("list_tasks", prompt);
        Assert.Contains("Do not send", prompt);
        Assert.Contains("Non inviare", MorningBrief.BuildPrompt(new DateTimeOffset(2026, 12, 21, 6, 30, 0, TimeSpan.Zero), Rome, BotText.Italian));
    }

    [Fact]
    public void Default_schedule_skips_the_weekend()
    {
        // Friday 25 December 2026, 08:00 in Rome: next brief is Monday 07:30 (CET, UTC+1).
        var next = MorningBrief.NextRun(DefaultCron, Rome, new DateTimeOffset(2026, 12, 25, 7, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateTimeOffset(2026, 12, 28, 6, 30, 0, TimeSpan.Zero), next);
    }

    [Fact]
    public void Default_schedule_follows_daylight_saving_time()
    {
        // Summer time starts on Sunday 28 March 2027: Monday 07:30 is UTC+2.
        var next = MorningBrief.NextRun(DefaultCron, Rome, new DateTimeOffset(2027, 3, 26, 7, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateTimeOffset(2027, 3, 29, 5, 30, 0, TimeSpan.Zero), next);
    }

    [Theory]
    [InlineData("2026-12-30T07:29:00+01:00", null, false)] // Wednesday, before its time
    [InlineData("2026-12-30T07:30:00+01:00", null, true)]
    [InlineData("2026-12-30T09:10:00+01:00", "2026-12-29T07:30:20+01:00", true)] // the PC was turned on late
    [InlineData("2026-12-30T09:10:00+01:00", "2026-12-30T07:30:20+01:00", false)] // sent today
    [InlineData("2026-12-30T07:30:00+01:00", "2026-12-30T06:50:00+01:00", true)] // asked for with /brief before its time
    [InlineData("2026-12-30T11:31:00+01:00", null, false)] // too late to be a morning brief
    [InlineData("2027-01-02T08:00:00+01:00", null, false)] // Saturday
    public void A_brief_is_due_from_its_time_until_it_is_sent_or_too_late(string now, string? lastSent, bool due) =>
        Assert.Equal(due, MorningBrief.IsDue(DefaultCron, Rome, DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture),
            lastSent is null ? null : DateTimeOffset.Parse(lastSent, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromHours(4)));

    [Fact]
    public void Without_catch_up_the_check_once_a_minute_still_finds_the_time() =>
        Assert.True(MorningBrief.IsDue(DefaultCron, Rome, new DateTimeOffset(2026, 12, 30, 6, 30, 58, TimeSpan.Zero), null, TimeSpan.Zero));

    [Fact]
    public void Invalid_cron_is_rejected() =>
        Assert.Throws<FormatException>(() => MorningBrief.NextRun("every morning", Rome, DateTimeOffset.UnixEpoch));
}
