using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Twin.Brain.Reminders;

namespace Twin.Brain.Tests;

public class ReminderTimeTests
{
    [Theory]
    [InlineData("2026-12-23T09:00:00+01:00")]
    [InlineData("2026-12-23T08:00:00Z")]
    [InlineData("2026-12-23T09:00+01:00")]
    public void A_time_with_an_offset_is_accepted(string text)
    {
        Assert.True(ReminderTime.TryParse(text, out var due));
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero), due);
    }

    [Theory]
    [InlineData("2026-12-23T09:00:00")]
    [InlineData("domani alle 9")]
    [InlineData("")]
    public void A_time_without_an_offset_or_not_a_time_is_refused(string text) =>
        Assert.False(ReminderTime.TryParse(text, out _));
}

public class ReminderStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 20, 0, 0, TimeSpan.Zero);

    private sealed class MovingTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    [PostgresFact]
    public async Task A_reminder_waits_for_its_time_then_comes_out_once_per_channel()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        await store.ScheduleAsync("Call Marco", Now.AddHours(13), default);

        Assert.Empty(await store.ClaimDueAsync("desktop", default));

        time.Current = Now.AddHours(13).AddMinutes(1);
        var first = Assert.Single(await store.ClaimDueAsync("desktop", default));
        Assert.Equal("Call Marco", first.Text);
        Assert.False(first.Late);
        Assert.Empty(await store.ClaimDueAsync("desktop", default));
        Assert.Single(await store.ClaimDueAsync("telegram", default));
        Assert.Empty(await store.ClaimDueAsync("telegram", default));
    }

    [PostgresFact]
    public async Task A_reminder_survives_a_restart_and_fires_after_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using (var before = database.NewContext())
        {
            await new ReminderStore(before, time).ScheduleAsync("Call Marco", Now.AddHours(13), default);
        }

        time.Current = Now.AddHours(13);
        await using var after = database.NewContext();
        Assert.Single(await new ReminderStore(after, time).ClaimDueAsync("desktop", default));
    }

    [PostgresFact]
    public async Task A_reminder_missed_while_the_service_was_off_is_delivered_late_not_dropped()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        await store.ScheduleAsync("Pay the invoice", Now.AddHours(1), default);

        time.Current = Now.AddDays(2);
        var missed = Assert.Single(await store.ClaimDueAsync("desktop", default));

        Assert.True(missed.Late);
        Assert.Equal(Now.AddHours(1), missed.DueAt);
    }

    [PostgresFact]
    public async Task A_cancelled_reminder_never_fires_and_is_not_listed()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        var reminder = await store.ScheduleAsync("Call Marco", Now.AddHours(1), default);

        Assert.True(await store.CancelAsync(reminder.Id, default));
        Assert.False(await store.CancelAsync(reminder.Id, default));
        time.Current = Now.AddHours(2);

        Assert.Empty(await store.ClaimDueAsync("desktop", default));
        Assert.Empty(await store.UpcomingAsync(default));
    }

    [PostgresFact]
    public async Task Upcoming_lists_only_future_reminders_in_time_order()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        await store.ScheduleAsync("Second", Now.AddDays(2), default);
        await store.ScheduleAsync("First", Now.AddDays(1), default);

        Assert.Equal(["First", "Second"], (await store.UpcomingAsync(default)).Select(r => r.Text));
    }

    [PostgresFact]
    public async Task A_past_time_a_blank_text_and_a_huge_text_are_refused()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new ReminderStore(db, new MovingTime(Now));

        await Assert.ThrowsAsync<ArgumentException>(() => store.ScheduleAsync("Late", Now.AddMinutes(-1), default));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ScheduleAsync("  ", Now.AddHours(1), default));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ScheduleAsync(new string('a', ReminderStore.MaxTextLength + 1), Now.AddHours(1), default));
        Assert.Equal(0, await db.Reminders.CountAsync());
    }

    [PostgresFact]
    public async Task The_tools_schedule_list_and_cancel()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new ReminderStore(db, new MovingTime(Now));
        var schedule = new ScheduleReminderTool(store);
        var list = new ListRemindersTool(store, Microsoft.Extensions.Options.Options.Create(new TwinOptions()));
        var cancel = new CancelReminderTool(store);

        Assert.Null(schedule.ValidateInput(Input(("text", "Call Marco"), ("due", "2026-12-23T09:00:00+01:00"))));
        Assert.NotNull(schedule.ValidateInput(Input(("text", "Call Marco"), ("due", "tomorrow"))));
        Assert.NotNull(schedule.ValidateInput(Input(("text", "Call Marco"), ("due", "2026-12-21T09:00:00+01:00"))));

        var confirmation = await schedule.ExecuteAsync(Input(("text", "Call Marco"), ("due", "2026-12-23T09:00:00+01:00")), default);
        Assert.Contains("Call Marco", confirmation);

        var listing = await list.ExecuteAsync(Input(), default);
        Assert.Contains("Call Marco", listing);
        var id = (await store.UpcomingAsync(default)).Single().Id;

        Assert.Contains("cancelled", await cancel.ExecuteAsync(Input(("id", id.ToString())), default), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("No reminders", await list.ExecuteAsync(Input(), default));
    }

    private static Dictionary<string, JsonElement> Input(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value));
}

public class ReminderScheduleTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    [Fact]
    public void Daily_adds_a_day_and_weekdays_skips_the_weekend()
    {
        var friday = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero); // a Friday
        Assert.Equal(friday.AddDays(1), ReminderSchedule.Next(friday, "daily", TimeZoneInfo.Utc));
        Assert.Equal(friday.AddDays(3), ReminderSchedule.Next(friday, "weekdays", TimeZoneInfo.Utc));
        Assert.Equal(friday.AddDays(7), ReminderSchedule.Next(friday, "weekly", TimeZoneInfo.Utc));
        Assert.Equal(friday.AddMonths(1), ReminderSchedule.Next(friday, "monthly", TimeZoneInfo.Utc));
    }

    [Fact]
    public void Yearly_keeps_the_date_and_the_local_time_across_the_change_of_offset()
    {
        var birthday = new DateTimeOffset(2026, 3, 28, 9, 0, 0, TimeSpan.FromHours(1)); // Rome, winter time
        var next = ReminderSchedule.Next(birthday, "yearly", Rome);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 9, 0, 0, TimeSpan.FromHours(2)), next);
        Assert.Equal(new DateTimeOffset(2025, 2, 28, 8, 0, 0, TimeSpan.Zero), ReminderSchedule.Next(new DateTimeOffset(2024, 2, 29, 8, 0, 0, TimeSpan.Zero), "yearly", TimeZoneInfo.Utc));
    }

    [Fact]
    public void A_daily_reminder_keeps_the_same_local_time_across_the_change_to_summer_time()
    {
        var before = new DateTimeOffset(2027, 3, 27, 9, 0, 0, TimeSpan.FromHours(1)); // Rome, winter time
        var next = ReminderSchedule.Next(before, "daily", Rome);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 9, 0, 0, TimeSpan.FromHours(2)), next);
    }

    [Theory]
    [InlineData("daily", true)]
    [InlineData("weekdays", true)]
    [InlineData("weekly", true)]
    [InlineData("monthly", true)]
    [InlineData("yearly", true)]
    [InlineData("hourly", false)]
    [InlineData("", false)]
    public void Only_known_repeats_are_valid(string repeat, bool valid) => Assert.Equal(valid, ReminderSchedule.IsValid(repeat));
}

public class RecurringReminderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 20, 0, 0, TimeSpan.Zero);

    private sealed class MovingTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    [PostgresFact]
    public async Task A_daily_reminder_fires_every_day_and_stays_upcoming()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        await store.ScheduleAsync("Take the pill", Now.AddHours(1), "daily", default);

        time.Current = Now.AddHours(1).AddMinutes(1);
        Assert.Equal("Take the pill", Assert.Single(await store.ClaimDueAsync("desktop", default)).Text);
        Assert.Empty(await store.ClaimDueAsync("desktop", default));

        time.Current = Now.AddDays(1).AddHours(1).AddMinutes(1);
        Assert.Single(await store.ClaimDueAsync("desktop", default));

        var next = Assert.Single(await store.UpcomingAsync(default));
        Assert.Equal(Now.AddDays(2).AddHours(1), next.DueAt);
        Assert.Equal("daily", next.Repeat);
    }

    [PostgresFact]
    public async Task A_series_stops_after_its_last_occurrence_and_leaves_the_upcoming_list()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        // daily at 21:00 on the 22nd, 23rd and 24th; the 25th is past the end date
        await store.ScheduleAsync("Antibiotic", Now.AddHours(1), "daily", Now.AddDays(2).AddHours(2), default);

        foreach (var day in new[] { 0, 1, 2 })
        {
            time.Current = Now.AddDays(day).AddHours(1).AddMinutes(1);
            Assert.Equal("Antibiotic", Assert.Single(await store.ClaimDueAsync("desktop", default)).Text);
        }

        Assert.Empty(await store.UpcomingAsync(default));
        time.Current = Now.AddDays(3).AddHours(2);
        Assert.Empty(await store.ClaimDueAsync("desktop", default));
    }

    [PostgresFact]
    public async Task An_end_date_before_the_first_time_or_on_a_single_reminder_is_refused()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new ReminderStore(db, new MovingTime(Now));

        await Assert.ThrowsAsync<ArgumentException>(() => store.ScheduleAsync("x", Now.AddHours(2), "daily", Now.AddHours(1), default));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ScheduleAsync("x", Now.AddHours(2), null, Now.AddDays(1), default));
    }

    [PostgresFact]
    public async Task Both_channels_get_each_occurrence()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        await store.ScheduleAsync("Stand-up", Now.AddHours(1), "weekdays", default);

        time.Current = Now.AddHours(1).AddMinutes(1);
        Assert.Single(await store.ClaimDueAsync("desktop", default));
        Assert.Single(await store.ClaimDueAsync("telegram", default));
    }

    [PostgresFact]
    public async Task Days_missed_collapse_into_one_late_reminder_and_the_schedule_moves_on()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        await store.ScheduleAsync("Take the pill", Now.AddHours(1), "daily", default);

        time.Current = Now.AddDays(3).AddHours(2);
        var missed = Assert.Single(await store.ClaimDueAsync("desktop", default));

        Assert.True(missed.Late);
        Assert.Equal(Now.AddDays(3).AddHours(1), missed.DueAt);
        Assert.True(Assert.Single(await store.UpcomingAsync(default)).DueAt > time.Current);
    }

    [PostgresFact]
    public async Task Cancelling_a_recurring_reminder_stops_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var time = new MovingTime(Now);
        await using var db = database.NewContext();
        var store = new ReminderStore(db, time);
        var reminder = await store.ScheduleAsync("Take the pill", Now.AddHours(1), "daily", default);

        Assert.True(await store.CancelAsync(reminder.Id, default));
        time.Current = Now.AddDays(2);

        Assert.Empty(await store.ClaimDueAsync("desktop", default));
        Assert.Empty(await store.UpcomingAsync(default));
    }

    [PostgresFact]
    public async Task An_unknown_repeat_is_refused()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new ReminderStore(db, new MovingTime(Now));

        await Assert.ThrowsAsync<ArgumentException>(() => store.ScheduleAsync("x", Now.AddHours(1), "hourly", default));
    }
}

public class ReminderReleaseTests
{
    [PostgresFact]
    public async Task A_released_reminder_comes_out_again_for_that_channel_only()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var time = new FixedTime(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        var store = new ReminderStore(db, time);
        var (reminder, _) = await ScheduleSoonAsync(store, time);
        var later = new ReminderStore(db, new FixedTime(time.GetUtcNow().AddMinutes(10)));
        Assert.Single(await later.ClaimDueAsync("telegram", default));
        Assert.Single(await later.ClaimDueAsync("desktop", default));

        await later.ReleaseAsync("telegram", [reminder], default);

        Assert.Single(await later.ClaimDueAsync("telegram", default));
        Assert.Empty(await later.ClaimDueAsync("desktop", default));
    }

    [PostgresFact]
    public async Task Releasing_unknown_ids_or_a_reminder_not_claimed_changes_nothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var time = new FixedTime(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        var store = new ReminderStore(db, time);
        var (reminder, _) = await ScheduleSoonAsync(store, time);
        var later = new ReminderStore(db, new FixedTime(time.GetUtcNow().AddMinutes(10)));

        await later.ReleaseAsync("telegram", [Guid.NewGuid(), reminder], default);

        Assert.Single(await later.ClaimDueAsync("telegram", default));
        Assert.Empty(await later.ClaimDueAsync("telegram", default));
    }

    private static async Task<(Guid Id, string Text)> ScheduleSoonAsync(ReminderStore store, TimeProvider time)
    {
        var r = await store.ScheduleAsync("call the dentist", time.GetUtcNow().AddMinutes(5), null, default);
        return (r.Id, r.Text);
    }
}

public class ReminderSnoozeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Snoozing_schedules_the_same_text_again_later_and_leaves_the_original_alone()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new Twin.Brain.Reminders.ReminderStore(db, new FixedTime(Now));
        var original = await store.ScheduleAsync("call Marco", Now.AddMinutes(1), default);

        var again = await store.SnoozeAsync(original.Id, 10, default);

        Assert.NotNull(again);
        Assert.Equal(("call Marco", Now.AddMinutes(10)), (again.Text, again.DueAt));
        Assert.NotEqual(original.Id, again.Id);
        Assert.Equal(2, await db.Reminders.CountAsync());
    }

    [PostgresFact]
    public async Task Snoozing_something_unknown_or_for_a_silly_time_does_nothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new Twin.Brain.Reminders.ReminderStore(db, new FixedTime(Now));
        var original = await store.ScheduleAsync("call Marco", Now.AddMinutes(1), default);

        Assert.Null(await store.SnoozeAsync(Guid.NewGuid(), 10, default));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SnoozeAsync(original.Id, 0, default));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SnoozeAsync(original.Id, 24 * 60 + 1, default));
    }
}
