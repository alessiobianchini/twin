using Twin.Brain.Persona;

namespace Twin.Brain.Tests;

public class WritingStyleTests
{
    private static List<string> Many(int count, Func<int, string> make) => [.. Enumerable.Range(0, count).Select(make)];

    [Fact]
    public void Too_few_messages_are_refused_because_numbers_from_a_handful_mean_nothing()
    {
        var ex = Assert.Throws<ArgumentException>(() => WritingStyle.Analyze(Many(WritingStyle.MinMessages - 1, i => "ok " + i)));

        Assert.Contains(WritingStyle.MinMessages.ToString(), ex.Message);
    }

    [Fact]
    public void Length_is_the_median_number_of_words_and_the_share_of_short_messages()
    {
        var style = WritingStyle.Analyze(Many(60, i => i % 2 == 0 ? "va bene grazie" : "ci sono anche io domani sera"));

        Assert.Equal(60, style.Count);
        Assert.Equal(4.5, style.MedianWords, 1);
        Assert.Equal(1.0, style.ShortShare, 2);
    }

    [Fact]
    public void Endings_are_counted_as_shares_of_all_messages()
    {
        var messages = Many(100, i => i < 10 ? "Fatto!" : i < 30 ? "Davvero?" : i < 40 ? "Ok." : "va bene");

        var style = WritingStyle.Analyze(messages);

        Assert.Equal(0.10, style.ExclamationShare, 2);
        Assert.Equal(0.20, style.QuestionShare, 2);
        Assert.Equal(0.10, style.PeriodShare, 2);
    }

    [Fact]
    public void The_most_used_emoji_are_listed_by_how_many_messages_have_them()
    {
        var messages = Many(100, i => i < 30 ? "che ridere 🤣" : i < 40 ? "mah 😅🤣" : "ok");

        var style = WritingStyle.Analyze(messages);

        Assert.Equal(0.40, style.EmojiShare, 2);
        Assert.Equal("🤣", style.TopEmoji[0]);
        Assert.Contains("😅", style.TopEmoji);
    }

    [Fact]
    public void Habitual_expressions_are_found_when_a_fair_share_of_messages_has_them()
    {
        var messages = Many(100, i => i < 20 ? "va bene allora" : i < 25 ? "boh non so" : "ci sono domani");

        var style = WritingStyle.Analyze(messages);

        Assert.Contains("va bene", style.Habits);
        Assert.Contains("allora", style.Habits);
        Assert.DoesNotContain("boh", style.Habits); // 5% is below the bar
    }

    [Fact]
    public void The_lines_describe_only_what_the_numbers_show()
    {
        var style = WritingStyle.Analyze(Many(80, i => i % 4 == 0 ? "ok 🤣" : "va bene grazie"));

        var lines = style.ProposeLines("it");

        Assert.Contains(lines, l => l.Contains("brevi"));
        Assert.Contains(lines, l => l.Contains("🤣"));
        Assert.DoesNotContain(lines, l => l.Contains("punto esclamativo è frequente"));
        Assert.All(lines, l => Assert.True(l.Length <= PersonaProfile.MaxEntryLength));
    }

    [Fact]
    public void A_writer_of_long_messages_is_not_described_as_brief()
    {
        var longText = string.Join(' ', Enumerable.Repeat("parola", 40));

        var lines = WritingStyle.Analyze(Many(60, _ => longText)).ProposeLines("it");

        Assert.DoesNotContain(lines, l => l.Contains("brevi"));
        Assert.Contains(lines, l => l.Contains("lunghi") || l.Contains("lunghezza"));
    }

    private static readonly string[] Languages = ["en", "it", "es", "fr", "de"];

    private static IEnumerable<WritingStyle> Styles()
    {
        var longText = string.Join(' ', Enumerable.Repeat("parola", 40));
        yield return WritingStyle.Analyze(Many(60, _ => longText));
        yield return WritingStyle.Analyze(Many(80, i => i % 4 == 0 ? "ok 🤣" : "va bene grazie"));
        yield return WritingStyle.Analyze(Many(100, i => i < 20 ? "Va bene allora." : i < 45 ? "Davvero?" : i < 70 ? "Fatto!" : "ok"));
        yield return WritingStyle.Analyze(Many(60, _ => "Va bene."));
        yield return WritingStyle.Analyze(Many(60, i => i % 2 == 0 ? "Va bene." : "ok"));
        yield return WritingStyle.Analyze(Many(60, _ => "ok"));
    }

    [Theory]
    [InlineData("en", "short chat messages")]
    [InlineData("it", "messaggi brevi")]
    [InlineData("es", "mensajes cortos")]
    [InlineData("fr", "messages courts")]
    [InlineData("de", "kurze Nachrichten")]
    public void The_lines_follow_the_chosen_language(string language, string expected)
    {
        var lines = Styles().ElementAt(1).ProposeLines(language);

        Assert.Contains(lines, l => l.Contains(expected));
        Assert.Contains(lines, l => l.Contains("25%"));
    }

    [Fact]
    public void Until_a_language_is_chosen_the_lines_are_in_English()
    {
        var style = Styles().ElementAt(1);

        Assert.Equal(style.ProposeLines("en"), style.ProposeLines(null));
        Assert.Equal(style.ProposeLines("en"), style.ProposeLines("pt"));
        Assert.Equal(style.ProposeLines("it"), style.ProposeLines("IT"));
    }

    [Fact]
    public void Every_language_says_the_same_things_in_its_own_words()
    {
        foreach (var style in Styles())
        {
            var counts = Languages.Select(l => style.ProposeLines(l).Count).Distinct().ToList();
            Assert.Single(counts);
            Assert.Equal(Languages.Length, Languages.Select(l => string.Join('|', style.ProposeLines(l))).Distinct().Count());
        }
    }

    [Fact]
    public void Every_generated_line_in_every_language_is_a_valid_persona_line()
    {
        foreach (var style in Styles())
        {
            foreach (var language in Languages)
            {
                Assert.All(style.ProposeLines(language), l => Assert.Null(PersonaProfile.CheckEntry("voice", new PersonaEntry(l))));
            }
        }
    }

    [Fact]
    public void A_median_of_one_word_is_singular_and_no_line_ends_up_with_a_template_hole()
    {
        var style = Styles().Last();
        Assert.Equal(1, style.MedianWords);

        foreach (var language in Languages)
        {
            var lines = style.ProposeLines(language);
            Assert.All(lines, l => Assert.DoesNotContain("{", l));
            Assert.Contains(lines, l => l.Contains("1 word") || l.Contains("1 parola") || l.Contains("1 palabra") || l.Contains("1 mot") || l.Contains("1 Wort"));
        }
    }

    [Fact]
    public void A_period_on_almost_every_message_is_not_written_as_one_in_one()
    {
        var lines = Styles().ElementAt(3).ProposeLines("en");

        Assert.Contains(lines, l => l.Contains("Almost always ends"));
        Assert.DoesNotContain(lines, l => l.Contains("one message in 1"));
    }
}
