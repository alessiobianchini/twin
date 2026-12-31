namespace Twin.Brain;

/// <summary>The sentence the user sees when a turn fails: it says what went wrong when it is the model, and never quotes the exception.</summary>
public static class TurnFailure
{
    public const string Generic = "The turn failed. Try again.";
    public const string ModelDown = "The model is unreachable. Check Status to see which service is down, then try again.";
    public const string ModelSlow = "The model did not answer in time. Check Status, then try again.";

    public static bool IsModelFailure(Exception exception, bool cancelled) =>
        !cancelled && Cause(exception) is HttpRequestException or TimeoutException or TaskCanceledException
            or Anthropic.Exceptions.AnthropicException or System.ClientModel.ClientResultException;

    public static string Describe(Exception exception, bool cancelled) =>
        !IsModelFailure(exception, cancelled) ? Generic
        : Cause(exception) is TimeoutException or TaskCanceledException ? ModelSlow
        : ModelDown;

    /// <summary>The client of an OpenAI-compatible server retries on its own and then throws all the failures together: the last one counts.</summary>
    private static Exception Cause(Exception exception) =>
        exception is AggregateException { InnerExceptions: [.., var last] } ? last : exception;
}
