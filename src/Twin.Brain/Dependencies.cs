using System.Diagnostics;

namespace Twin.Brain;

/// <summary>One thing Twin needs to work and whether it answered just now.</summary>
public sealed record Dependency(string Name, bool Ok, string Detail, long Milliseconds);

public static class DependencyCheck
{
    private const int MaxDetail = 200;

    /// <summary>
    /// Runs a probe with a time limit. Never throws for a probe failure or timeout: a dependency that is down is a result, not an
    /// error. A cancel by the caller is passed on.
    /// </summary>
    public static async Task<Dependency> RunAsync(string name, Func<CancellationToken, Task<string>> probe, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            var detail = await probe(limit.Token);
            return new Dependency(name, true, Cut(detail), watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Dependency(name, false, $"did not answer within {timeout.TotalSeconds:0} s", watch.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Dependency(name, false, Cut(ex.Message), watch.ElapsedMilliseconds);
        }
    }

    private static string Cut(string text) => text.Length <= MaxDetail ? text : text[..(MaxDetail - 1)] + "…";
}
