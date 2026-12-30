using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;

namespace Twin.Brain.Tests;

/// <summary>Runs scripts/keep.ps1 around a fake service, a PowerShell line that notes each start.</summary>
public sealed class KeeperTests : IDisposable
{
    private static readonly string PowerShell = OperatingSystem.IsWindows() ? "powershell" : "pwsh";

    private readonly string _folder = Directory.CreateTempSubdirectory("twin-keep-").FullName;
    private Process? _keeper;

    private string Starts => Path.Combine(_folder, "starts.txt");
    private string Heartbeat => Path.Combine(_folder, "heartbeat");

    public void Dispose()
    {
        _keeper?.Kill(entireProcessTree: true);
        _keeper?.WaitForExit();
        _keeper?.Dispose();
        for (var i = 0; i < 20; i++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
                return;
            }
            catch (IOException) when (i < 19)
            {
                Thread.Sleep(100); // the killed service still holds its log
            }
        }
    }

    private void Keep(string then, string[] watch, [CallerFilePath] string here = "")
    {
        var script = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "scripts", "keep.ps1"));
        var service = Path.Combine(_folder, "service.ps1");
        File.WriteAllText(service, $"[IO.File]::AppendAllText('{Starts}', 'x')\n{then}\n");
        var start = new ProcessStartInfo(PowerShell) { CreateNoWindow = true };
        string[] arguments =
        [
            "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Name", "fake", "-Project", "none", "-StateDir", _folder,
            "-Program", PowerShell, "-Arguments", $"-NoProfile -ExecutionPolicy Bypass -File {service}", "-CheckSeconds", "1", "-GraceSeconds", "4", .. watch,
        ];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        _keeper = Process.Start(start)!;
    }

    private int Count() => File.Exists(Starts) ? (int)new FileInfo(Starts).Length : 0;

    private async Task<bool> StartedAsync(int times, int seconds)
    {
        for (var i = 0; i < seconds * 5 && Count() < times; i++)
        {
            await Task.Delay(200);
        }

        return Count() >= times;
    }

    [Fact]
    public async Task A_service_that_ends_is_started_again()
    {
        Keep("exit 3", []);

        Assert.True(await StartedAsync(2, 40));
        Assert.Contains("code 3", File.ReadAllText(Path.Combine(_folder, "fake.restarts.log")));
    }

    [Fact]
    public async Task A_service_that_gives_no_sign_of_life_is_started_again()
    {
        Keep("Start-Sleep 600", ["-HeartbeatFile", Heartbeat]);

        Assert.True(await StartedAsync(2, 45));
        Assert.Contains("no sign of life", File.ReadAllText(Path.Combine(_folder, "fake.restarts.log")));
    }

    [Fact]
    public async Task A_service_that_does_not_answer_is_started_again()
    {
        // Nothing listens here: the port was free a moment ago.
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        Keep("Start-Sleep 600", ["-HealthUrl", $"http://127.0.0.1:{port}/health"]);

        Assert.True(await StartedAsync(2, 60));
    }

    [Fact]
    public async Task A_service_that_is_well_or_says_it_is_ill_is_left_alone()
    {
        // 503: the database is down, for example. The Brain is alive and a restart would not help.
        using var listener = new HttpListener();
        using var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}/";
        free.Stop();
        listener.Prefixes.Add(url);
        listener.Start();
        var asked = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var context = await listener.GetContextAsync();
                Interlocked.Increment(ref asked);
                context.Response.StatusCode = 503;
                context.Response.Close();
            }
        });

        Keep($"while ($true) {{ [IO.File]::WriteAllText('{Heartbeat}', 'x'); Start-Sleep -Milliseconds 300 }}", ["-HealthUrl", url, "-HeartbeatFile", Heartbeat]);

        Assert.True(await StartedAsync(1, 30));
        await Task.Delay(TimeSpan.FromSeconds(12)); // the grace, and more failures than it takes
        Assert.Equal(1, Count());
        Assert.True(asked >= 3, $"asked {asked} times");
    }
}
