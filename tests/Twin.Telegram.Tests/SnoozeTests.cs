using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class SnoozeTests
{
    [Fact]
    public void A_snooze_button_round_trips_and_fits_in_telegrams_limit()
    {
        var id = Guid.NewGuid();

        var data = TelegramProtocol.FormatSnoozeCallback(id, 10);

        Assert.True(System.Text.Encoding.UTF8.GetByteCount(data) <= 64);
        Assert.True(TelegramProtocol.TryParseSnoozeCallback(data, out var parsedId, out var minutes));
        Assert.Equal((id, 10), (parsedId, minutes));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("c:0123456789abcdef0123456789abcdef")]
    [InlineData("s:0123456789abcdef0123456789abcdef")]
    [InlineData("s10:not-a-guid")]
    [InlineData("s99999:0123456789abcdef0123456789abcdef")]
    public void Anything_else_is_not_a_snooze(string? data) => Assert.False(TelegramProtocol.TryParseSnoozeCallback(data, out _, out _));

    [Fact]
    public void Both_languages_have_the_texts()
    {
        Assert.All(BotText.All, t =>
        {
            Assert.Contains("{0}", t.Snoozed);
            Assert.False(string.IsNullOrWhiteSpace(t.SnoozeFailed));
        });
    }
}
