using System.Globalization;
using Quartz;

namespace Twin.Telegram;

public sealed class MorningBriefOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Quartz cron expression (seconds first). Default: 07:30 on weekdays.</summary>
    public string Cron { get; set; } = "0 30 7 ? * MON-FRI";

    public string TimeZone { get; set; } = "Europe/Rome";

    /// <summary>How late a brief may still be sent when Twin was off or the model did not answer at its time. 0: never late.</summary>
    public double CatchUpHours { get; set; } = 4;
}

/// <summary>The scheduled morning brief: what to ask the Brain, and when.</summary>
public static class MorningBrief
{
    /// <summary>The request sent to the Brain, dated in the user's time zone.</summary>
    public static string BuildPrompt(DateTimeOffset nowUtc, TimeZoneInfo timeZone, BotText text)
    {
        var today = TimeZoneInfo.ConvertTime(nowUtc, timeZone);
        return string.Format(CultureInfo.InvariantCulture, text.BriefPrompt, today.ToString("dddd d MMMM yyyy", text.Culture));
    }

    /// <summary>Next fire time after <paramref name="after"/>; FormatException when the expression is invalid.</summary>
    public static DateTimeOffset? NextRun(string cron, TimeZoneInfo timeZone, DateTimeOffset after) =>
        new CronExpression(cron, timeZone).GetNextValidTimeAfter(after);

    /// <summary>Whether a brief is owed now: its time came, no longer ago than <paramref name="catchUp"/>, and none was sent since.</summary>
    public static bool IsDue(string cron, TimeZoneInfo timeZone, DateTimeOffset now, DateTimeOffset? lastSent, TimeSpan catchUp)
    {
        // The check runs once a minute: a shorter window could miss the time itself.
        catchUp = catchUp < TimeSpan.FromMinutes(2) ? TimeSpan.FromMinutes(2) : catchUp;
        DateTimeOffset? due = null;
        for (var run = NextRun(cron, timeZone, now - catchUp); run <= now; run = NextRun(cron, timeZone, run.Value))
        {
            due = run;
        }

        return due is not null && (lastSent is null || lastSent < due);
    }
}
