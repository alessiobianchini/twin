namespace Twin.Brain.Usage;

/// <summary>US dollars per million tokens.</summary>
public sealed record ModelPrice(decimal Input, decimal CacheWrite, decimal CacheRead, decimal Output)
{
    public decimal Cost(long input, long cacheWrite, long cacheRead, long output) =>
        (input * Input + cacheWrite * CacheWrite + cacheRead * CacheRead + output * Output) / 1_000_000m;
}

/// <summary>
/// List prices of the Claude API (https://platform.claude.com/docs/en/about-claude/pricing, read on 2026-12-31), with the
/// 5-minute cache Twin uses. An estimate: discounts, taxes and regional prices are not in it.
/// </summary>
public static class ModelPrices
{
    private const long HaikuLongPrompt = 100_000;

    /// <returns>Null when the price of the model is not known: better no number than a wrong one.</returns>
    public static ModelPrice? Find(string model, long promptTokens) => model switch
    {
        "claude-fable-5-2" => new(8m, 10m, 0.20m, 40m),
        "claude-fable-5-1" => new(10m, 12.50m, 0.25m, 50m),
        "claude-opus-5-6" or "claude-opus-5-5" => new(4m, 5m, 0.20m, 20m),
        "claude-opus-5" or "claude-opus-4-8" or "claude-opus-4-7" or "claude-opus-4-6" => new(5m, 6.25m, 0.50m, 25m),
        "claude-sonnet-5-6" or "claude-sonnet-5-5" => new(2m, 2.50m, 0.10m, 10m),
        "claude-sonnet-5" => new(2m, 2.50m, 0.20m, 10m),
        "claude-haiku-5-5" => promptTokens > HaikuLongPrompt ? new(0.50m, 0.625m, 0.05m, 2.50m) : new(0.10m, 0.125m, 0.01m, 0.50m),
        _ => null,
    };
}
