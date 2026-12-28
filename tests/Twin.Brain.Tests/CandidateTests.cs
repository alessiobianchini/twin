using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class CandidateRulesTests
{
    [Fact]
    public void The_excerpt_is_one_line_and_never_longer_than_the_limit()
    {
        var excerpt = CandidateRules.Excerpt("riga uno\n\nriga   due " + new string('x', 400));

        Assert.True(excerpt.Length <= CandidateRules.MaxExcerptLength);
        Assert.DoesNotContain('\n', excerpt);
        Assert.StartsWith("riga uno riga due", excerpt);
    }

    [Fact]
    public void A_short_excerpt_is_kept_as_it_is() => Assert.Equal("Vado in palestra il martedì.", CandidateRules.Excerpt("Vado in palestra il martedì."));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_text_is_refused(string text) => Assert.NotNull(CandidateRules.Check(text));

    [Fact]
    public void A_text_over_the_fact_limit_is_refused() => Assert.NotNull(CandidateRules.Check(new string('a', MemoryText.MaxLength + 1)));

    [Fact]
    public void A_text_that_looks_like_a_secret_is_refused() =>
        Assert.NotNull(CandidateRules.Check("La password del wifi è casa1234casa."));

    [Fact]
    public void An_ordinary_fact_is_accepted() => Assert.Null(CandidateRules.Check("Il mio dentista è il dottor Rossi."));
}
