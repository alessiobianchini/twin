using Twin.Brain;

namespace Twin.Brain.Tests;

public class DependencyCheckTests
{
    [Fact]
    public async Task A_probe_that_answers_is_ok_with_its_detail()
    {
        var result = await DependencyCheck.RunAsync("postgres", _ => Task.FromResult("connected"), TimeSpan.FromSeconds(2));

        Assert.Equal(new Dependency("postgres", true, "connected", result.Milliseconds), result);
    }

    [Fact]
    public async Task A_probe_that_throws_is_down_and_says_why_without_throwing()
    {
        var result = await DependencyCheck.RunAsync("model", _ => throw new HttpRequestException("Connection refused"), TimeSpan.FromSeconds(2));

        Assert.False(result.Ok);
        Assert.Contains("Connection refused", result.Detail);
    }

    [Fact]
    public async Task A_probe_that_hangs_times_out()
    {
        var result = await DependencyCheck.RunAsync("model", async ct => { await Task.Delay(TimeSpan.FromSeconds(30), ct); return "late"; }, TimeSpan.FromMilliseconds(80));

        Assert.False(result.Ok);
        Assert.Contains("did not answer", result.Detail);
    }

    [Fact]
    public async Task A_long_error_is_cut_so_the_status_stays_readable()
    {
        var result = await DependencyCheck.RunAsync("x", _ => throw new InvalidOperationException(new string('e', 1000)), TimeSpan.FromSeconds(2));

        Assert.True(result.Detail.Length <= 200);
    }

    [Fact]
    public async Task A_cancel_by_the_caller_is_passed_on()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DependencyCheck.RunAsync("x", async ct => { await Task.Delay(TimeSpan.FromSeconds(5), ct); return ""; }, TimeSpan.FromSeconds(30), cts.Token));
    }
}
