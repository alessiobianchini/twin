using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Twin.Brain.Tests;

/// <summary>Runs scripts/backup.ps1 with a fake `docker` that writes a small file as the dump.</summary>
public sealed class BackupScriptTests : IDisposable
{
    private const string FakeDocker = """
        function docker {
          $global:LASTEXITCODE = 0
          if ($args[0] -eq 'ps') { 'twin-postgres' }
          elseif ($args[0] -eq 'cp') { Set-Content -Path $args[2] -Value 'dump' }
          elseif ($args -contains '-tAc') { '1' }
        }
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("twin-backup-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task<(int ExitCode, string Output)> BackUpAsync(string copyTo, [CallerFilePath] string here = "")
    {
        var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "scripts", "backup.ps1"));
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "powershell" : "pwsh") { RedirectStandardOutput = true };
        string[] arguments = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", $"{FakeDocker}\n& '{script}' -OutDir '{Path.Combine(_folder, "own")}' -CopyTo '{copyTo}'; exit $LASTEXITCODE"];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, output);
    }

    private string[] Files(string folder) => [.. Directory.GetFiles(Path.Combine(_folder, folder)).Select(f => Path.GetFileName(f)!).Order()];

    [Fact]
    public async Task The_backup_is_made_even_when_the_folder_for_the_copies_cannot_be_reached()
    {
        var (exitCode, output) = await BackUpAsync(Path.Combine(_folder, "nas-is-off"));

        Assert.Equal(1, exitCode); // not a full success: Status must notice when it lasts
        Assert.Contains("error: the copy of twindb", output);
        Assert.Equal(["productivitydb", "twindb"], Files("own").Select(f => f.Split('-')[0]));
        Assert.False(Path.Exists(Path.Combine(_folder, "nas-is-off")));
    }

    [Fact]
    public async Task Each_backup_is_copied_whole_to_the_second_folder()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "nas"));

        var (exitCode, output) = await BackUpAsync(Path.Combine(_folder, "nas"));

        Assert.True(exitCode == 0, output);
        Assert.Equal(2, Files("nas").Length);
        Assert.Equal(Files("own"), Files("nas"));
    }
}
