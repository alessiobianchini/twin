using System.Globalization;
using Quartz;

namespace Twin.Telegram;

public sealed class MorningBriefOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Quartz cron expression (seconds first). Default: 07:30 on weekdays.</summary>
    public string Cron { get; set; } = "0 30 7 ? * MON-FRI";

    public string TimeZone { get; set; } = "Europe/Rome";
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
}
