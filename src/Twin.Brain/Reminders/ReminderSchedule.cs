namespace Twin.Brain.Reminders;

/// <summary>The next time of a repeating reminder. It is worked out on the user's clock, so 09:00 stays 09:00 across a change of summer time.</summary>
public static class ReminderSchedule
{
    public static readonly string[] Repeats = ["daily", "weekdays", "weekly", "monthly", "yearly"];

    public static bool IsValid(string? repeat) => repeat is not null && Repeats.Contains(repeat);

    public static DateTimeOffset Next(DateTimeOffset current, string repeat, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(current, zone).DateTime;
        var next = repeat switch
        {
            "daily" => local.AddDays(1),
            "weekly" => local.AddDays(7),
            "monthly" => local.AddMonths(1),
            "yearly" => local.AddYears(1), // 29 February becomes 28 February
            "weekdays" => NextWeekday(local),
            _ => throw new ArgumentException($"Unknown repeat '{repeat}'.", nameof(repeat)),
        };

        // A local time that does not exist (the hour skipped in spring) moves forward by that hour.
        if (zone.IsInvalidTime(next))
        {
            next = next.AddHours(1);
        }

        return new DateTimeOffset(next, zone.GetUtcOffset(next));
    }

    private static DateTime NextWeekday(DateTime local)
    {
        var next = local.AddDays(1);
        while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            next = next.AddDays(1);
        }

        return next;
    }
}
