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

        var lines = style.ProposeLines();

        Assert.Contains(lines, l => l.Contains("brevi"));
        Assert.Contains(lines, l => l.Contains("🤣"));
        Assert.DoesNotContain(lines, l => l.Contains("punto esclamativo è frequente"));
        Assert.All(lines, l => Assert.True(l.Length <= PersonaProfile.MaxEntryLength));
    }

    [Fact]
    public void A_writer_of_long_messages_is_not_described_as_brief()
    {
        var longText = string.Join(' ', Enumerable.Repeat("parola", 40));

        var lines = WritingStyle.Analyze(Many(60, _ => longText)).ProposeLines();

        Assert.DoesNotContain(lines, l => l.Contains("brevi"));
        Assert.Contains(lines, l => l.Contains("lunghi") || l.Contains("lunghezza"));
    }
}
