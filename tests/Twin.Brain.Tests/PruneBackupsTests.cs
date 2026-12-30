using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Twin.Brain.Tests;

/// <summary>Runs scripts/prune-backups.ps1 on a folder of empty files.</summary>
public sealed class PruneBackupsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("twin-prune-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Add(DateTime at, string database = "twindb")
    {
        var name = $"{database}-{at:yyyyMMdd-HHmmss}.dump";
        File.WriteAllText(Path.Combine(_folder, name), "");
        return name;
    }

    private async Task<HashSet<string>> PruneAsync(int keep = 14, [CallerFilePath] string here = "")
    {
        var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "scripts", "prune-backups.ps1"));
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "powershell" : "pwsh") { RedirectStandardError = true };
        string[] arguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Folder", _folder, "-Database", "twindb", "-Keep", keep.ToString()];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0 && error.Length == 0, error);
        return [.. Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)!)];
    }

    [Fact]
    public async Task Many_backups_in_one_day_do_not_push_out_the_other_days()
    {
        var today = new DateTime(2026, 12, 30, 8, 0, 0);
        var yesterday = Add(today.AddDays(-1));
        var lastWeek = Add(today.AddDays(-9));
        var twoMonthsAgo = Add(today.AddDays(-50));
        var first = Add(today);
        var newest = Enumerable.Range(1, 14).Select(i => Add(today.AddMinutes(i))).ToList();

        var left = await PruneAsync();

        Assert.DoesNotContain(first, left); // the 15th newest, and not the last of its day
        Assert.Equal([yesterday, lastWeek, twoMonthsAgo, .. newest], left);
    }

    [Fact]
    public async Task Of_a_year_of_daily_backups_two_weeks_of_days_and_eight_weeks_stay()
    {
        var last = new DateTime(2026, 12, 30, 13, 0, 0); // a Wednesday
        for (var i = 0; i < 365; i++)
        {
            Add(last.AddDays(-i));
        }

        var left = await PruneAsync();

        // 14 days reach back to Thursday 17 December: they hold the last day of 3 weeks, so 5 more weeks add one each.
        Assert.Equal(19, left.Count);
        Assert.Contains("twindb-20261115-130000.dump", left); // the Sunday of the eighth week
    }

    [Fact]
    public async Task Other_files_are_never_touched_and_zero_keeps_everything()
    {
        var other = Add(new DateTime(2020, 1, 1), "productivitydb");
        File.WriteAllText(Path.Combine(_folder, "twindb-before-the-move.dump"), "");
        for (var i = 0; i < 40; i++)
        {
            Add(new DateTime(2026, 12, 30, 1, i, 0));
        }

        Assert.Equal(42, (await PruneAsync(keep: 0)).Count);
        var left = await PruneAsync();
        Assert.Equal(16, left.Count);
        Assert.Contains(other, left);
        Assert.Contains("twindb-before-the-move.dump", left);
    }
}
