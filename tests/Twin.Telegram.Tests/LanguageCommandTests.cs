using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class LanguageCommandTests
{
    [Theory]
    [InlineData("/language it", "it")]
    [InlineData("/lingua EN", "en")]
    [InlineData("/language de", "de")]
    [InlineData("/language fr", "fr")]
    [InlineData("/language es", "es")]
    [InlineData("  /language   en  ", "en")]
    [InlineData("/language@TwinBot it", "it")]
    public void A_language_command_gives_the_code(string text, string code)
    {
        Assert.True(BotText.TryParseLanguageCommand(text, out var parsed, out var known));
        Assert.True(known);
        Assert.Equal(code, parsed);
    }

    [Theory]
    [InlineData("/language")]
    [InlineData("/lingua")]
    [InlineData("/language pt")]
    public void Without_a_supported_code_it_is_still_the_command_but_not_known(string text)
    {
        Assert.True(BotText.TryParseLanguageCommand(text, out _, out var known));
        Assert.False(known);
    }

    [Theory]
    [InlineData("/languages it")]
    [InlineData("language it")]
    [InlineData("/new")]
    [InlineData(null)]
    public void Anything_else_is_not_the_command(string? text) => Assert.False(BotText.TryParseLanguageCommand(text, out _, out _));

    [Fact]
    public void Both_languages_have_the_texts()
    {
        Assert.All(BotText.All, t =>
        {
            Assert.Contains("{0}", t.LanguageChanged);
            Assert.False(string.IsNullOrWhiteSpace(t.LanguageUsage));
        });
    }
}
