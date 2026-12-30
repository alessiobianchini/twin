namespace Twin.Telegram.Tests;

public class BotTextTests
{
    [Fact]
    public void English_is_the_default_language()
    {
        Assert.Same(BotText.English, BotText.For(null));
        Assert.Same(BotText.English, BotText.For(""));
        Assert.Equal("en", new TelegramOptions().Language);
    }

    [Theory]
    [InlineData("it", "it")]
    [InlineData("IT", "it")]
    [InlineData("it-IT", "it")]
    [InlineData("es", "es")]
    [InlineData("fr_FR", "fr")]
    [InlineData("de-DE", "de")]
    [InlineData("pt", "en")]
    [InlineData("xx", "en")]
    public void A_language_code_picks_its_texts_and_an_unknown_one_falls_back_to_english(string code, string expected) =>
        Assert.Equal(expected, BotText.For(code).Culture.TwoLetterISOLanguageName);

    [Fact]
    public void Every_message_is_filled_in_every_language()
    {
        foreach (var text in BotText.All)
            foreach (var property in typeof(BotText).GetProperties().Where(p => p.PropertyType == typeof(string)))
                Assert.False(string.IsNullOrWhiteSpace((string?)property.GetValue(text)), property.Name);
    }

    [Fact]
    public void Every_language_differs_from_english()
    {
        foreach (var other in BotText.All.Skip(1))
            foreach (var property in typeof(BotText).GetProperties().Where(p => p.PropertyType == typeof(string)))
                Assert.NotEqual((string?)property.GetValue(BotText.English), (string?)property.GetValue(other));
    }

    [Fact]
    public void Every_language_keeps_the_placeholders_of_english()
    {
        static string Holes(string? s) => string.Join(",", System.Text.RegularExpressions.Regex.Matches(s ?? "", @"\{\d\}").Select(m => m.Value).OrderBy(x => x));
        foreach (var other in BotText.All.Skip(1))
            foreach (var property in typeof(BotText).GetProperties().Where(p => p.PropertyType == typeof(string)))
                Assert.Equal(Holes((string?)property.GetValue(BotText.English)), Holes((string?)property.GetValue(other)));
    }

    [Fact]
    public void A_confirmation_asks_in_plain_words_and_names_a_tool_it_does_not_know()
    {
        Assert.Equal("Creare questa attività?", BotText.For("it").ConfirmTitle("create_task"));
        Assert.Equal("Do you confirm some_tool?", BotText.English.ConfirmTitle("some_tool"));
    }

    [Fact]
    public void Every_language_has_the_same_action_titles()
    {
        foreach (var text in BotText.All)
        {
            Assert.Equal(BotText.English.ActionTitles.Keys, text.ActionTitles.Keys);
            Assert.Equal(text.ActionTitles.Count, text.ActionTitles.Values.Distinct().Count());
            Assert.All(text.ActionTitles.Values, title => Assert.EndsWith("?", title));
        }
    }

    [Theory]
    [InlineData("/new", true)]
    [InlineData("/nuova", true)]
    [InlineData("/memories", true)]
    [InlineData("/ricordi", true)]
    [InlineData("/other", false)]
    public void Commands_work_in_every_language(string command, bool known) =>
        Assert.Equal(known, BotText.IsNewConversation(command) || BotText.IsMemories(command));
}
