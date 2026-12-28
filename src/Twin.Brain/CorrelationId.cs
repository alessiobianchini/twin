using System.Text.RegularExpressions;

namespace Twin.Brain;

/// <summary>
/// One short id per request, in the X-Request-Id response header and in every log line of that request, so a failure the
/// user sees can be found in the log. A caller may supply one; anything that is not short and plain is replaced, so the id
/// can never carry text into the log.
/// </summary>
public static partial class CorrelationId
{
    public const string Header = "X-Request-Id";

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex Safe();

    public static string Resolve(string? incoming) =>
        incoming is not null && Safe().IsMatch(incoming) ? incoming : Guid.NewGuid().ToString("N")[..12];
}
