using Microsoft.EntityFrameworkCore;
using Twin.Brain.Settings;

namespace Twin.Brain.Tests;

public class BackupStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null, 600, true, "none recorded")]
    [InlineData(5, 600, true, "5 hours ago")]
    [InlineData(47, 600, true, "47 hours ago")]
    [InlineData(72, 600, false, "3 days ago")]
    [InlineData(72, 10, true, "3 days ago")] // the PC was off: the late backup has not had time to run
    public void A_backup_older_than_two_days_is_a_problem(int? hoursAgo, int minutesRunning, bool ok, string text)
    {
        var (isOk, detail) = BackupStatus.Describe(hoursAgo is { } h ? Now.AddHours(-h) : null, Now, TimeSpan.FromMinutes(minutesRunning));

        Assert.Equal(ok, isOk);
        Assert.Contains(text, detail);
    }

    [PostgresFact]
    public async Task The_time_the_script_writes_is_read_back()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        Assert.Null(await BackupStatus.GetAsync(db, default));

        // The same statement as scripts/backup.ps1, twice.
        foreach (var at in new[] { "2026-12-29T12:00:00.0000000Z", "2026-12-30T12:00:00.0000000Z" })
        {
            var sql = "insert into \"AppSettings\" (\"Key\", \"Value\") values ('last-backup', '" + at + "') on conflict (\"Key\") do update set \"Value\" = excluded.\"Value\";";
            await db.Database.ExecuteSqlRawAsync(sql);
        }

        Assert.Equal(Now, await BackupStatus.GetAsync(db, default));
    }
}
