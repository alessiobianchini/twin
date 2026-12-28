namespace Twin.Telegram;

/// <summary>
/// The language the bot speaks: the user's choice stored in the Brain, else <c>Telegram:Language</c>. The Brain is asked at
/// most once per interval, and a Brain that cannot answer keeps the last known language: a fixed message is never a reason to fail.
/// </summary>
public sealed class LanguagePreference(string configured, TimeProvider time, TimeSpan? interval = null)
{
    private readonly TimeSpan _interval = interval ?? TimeSpan.FromSeconds(30);
    private BotText _current = BotText.For(configured);
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

    /// <summary>The user just chose a language here: use it now instead of waiting for the next check.</summary>
    public BotText Set(string code)
    {
        _current = BotText.For(code);
        _checkedAt = time.GetUtcNow();
        return _current;
    }

    public async Task<BotText> GetAsync(Func<CancellationToken, Task<string?>> fetch, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (now - _checkedAt < _interval)
        {
            return _current;
        }

        _checkedAt = now;
        try
        {
            _current = BotText.For(await fetch(cancellationToken) ?? configured);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep what we had.
        }

        return _current;
    }
}
