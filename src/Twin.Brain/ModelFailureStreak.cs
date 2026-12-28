namespace Twin.Brain;

/// <summary>How many chat turns in a row failed because the model did not answer. One is a blip; several is something to look at, so Status says so.</summary>
public sealed class ModelFailureStreak
{
    public const int Threshold = 3;
    private int _failures;

    public void Record(bool failed)
    {
        if (failed)
        {
            Interlocked.Increment(ref _failures);
        }
        else
        {
            Interlocked.Exchange(ref _failures, 0);
        }
    }

    /// <returns>A sentence for Status, or null when the model is answering.</returns>
    public string? Problem() =>
        _failures >= Threshold ? $"the last {_failures} chat turns failed because the model did not answer" : null;
}
