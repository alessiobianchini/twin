using System.Globalization;
using Twin.Brain.Data;

namespace Twin.Brain.Settings;

/// <summary>When scripts/backup.ps1 last made a good backup. The script writes it: the Brain, often in a container, cannot see the files.</summary>
public static class BackupStatus
{
    public const string Key = "last-backup";

    private static readonly TimeSpan TooOld = TimeSpan.FromDays(2);
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(30);

    public static async Task<DateTimeOffset?> GetAsync(TwinDbContext db, CancellationToken cancellationToken) =>
        DateTimeOffset.TryParse(await AppSetting.GetAsync(db, Key, cancellationToken), CultureInfo.InvariantCulture, out var at) ? at : null;

    /// <param name="last">The last good backup; null when none was recorded, which is not reported: it may be done another way.</param>
    /// <param name="running">How long the Brain has been up: after days off, the late backup gets time to run first.</param>
    public static (bool Ok, string Detail) Describe(DateTimeOffset? last, DateTimeOffset now, TimeSpan running)
    {
        if (last is not { } at)
        {
            return (true, "none recorded: see Backup and restore in the deploy guide");
        }

        var age = now - at;
        var text = age.TotalHours < 48 ? $"{Math.Max(0, age.TotalHours):0} hours ago" : $"{age.TotalDays:0} days ago";
        return (age < TooOld || running < Grace, "last good backup " + text);
    }
}
