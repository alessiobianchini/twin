using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class LanguagePreferenceTests
{
    [Fact]
    public async Task The_stored_choice_wins_over_the_configured_language()
    {
        var preference = new LanguagePreference("en", new SteppedTime());

        var text = await preference.GetAsync(_ => Task.FromResult<string?>("it"), default);

        Assert.Equal("it", text.Culture.TwoLetterISOLanguageName);
    }

    [Fact]
    public async Task Without_a_stored_choice_the_configured_language_is_used()
    {
        var preference = new LanguagePreference("it", new SteppedTime());

        var text = await preference.GetAsync(_ => Task.FromResult<string?>(null), default);

        Assert.Equal("it", text.Culture.TwoLetterISOLanguageName);
    }

    [Fact]
    public async Task The_brain_is_asked_once_per_interval()
    {
        var time = new SteppedTime();
        var preference = new LanguagePreference("en", time, TimeSpan.FromSeconds(30));
        var calls = 0;
        Task<string?> Fetch(CancellationToken _) { calls++; return Task.FromResult<string?>("it"); }

        await preference.GetAsync(Fetch, default);
        await preference.GetAsync(Fetch, default);
        time.Advance(TimeSpan.FromSeconds(31));
        await preference.GetAsync(Fetch, default);

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_brain_that_fails_keeps_the_last_known_language()
    {
        var time = new SteppedTime();
        var preference = new LanguagePreference("en", time, TimeSpan.FromSeconds(30));
        await preference.GetAsync(_ => Task.FromResult<string?>("it"), default);
        time.Advance(TimeSpan.FromMinutes(1));

        var text = await preference.GetAsync(_ => throw new HttpRequestException("down"), default);

        Assert.Equal("it", text.Culture.TwoLetterISOLanguageName);
    }
}

internal sealed class SteppedTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
