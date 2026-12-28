using Twin.Brain.Settings;

namespace Twin.Brain.Tests;

public class ReplyLanguageTests
{
    [Fact]
    public void A_chosen_language_becomes_a_default_that_the_users_own_words_override()
    {
        var hint = ReplyLanguage.Hint("it");

        Assert.Contains("Italian", hint);
        Assert.Contains("unless", hint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("xx")]
    public void No_choice_or_an_unknown_one_adds_nothing(string? code) => Assert.Null(ReplyLanguage.Hint(code));

    [Fact]
    public void Every_supported_language_has_a_name()
    {
        Assert.All(LanguageSetting.Supported, code => Assert.NotNull(ReplyLanguage.Hint(code)));
    }
}
