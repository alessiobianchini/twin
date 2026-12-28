using System.Text.Json;
using Twin.Brain.Persona;

namespace Twin.Brain.Tests;

public class PersonaInterviewTests
{
    [Fact]
    public void The_bank_covers_voice_judgment_and_never_with_distinct_questions()
    {
        Assert.Contains(PersonaInterview.Bank, q => q.Section == "voice");
        Assert.Contains(PersonaInterview.Bank, q => q.Section == "judgment");
        Assert.Contains(PersonaInterview.Bank, q => q.Section == "never");
        Assert.Equal(PersonaInterview.Bank.Count, PersonaInterview.Bank.Select(q => q.Text).Distinct().Count());
        Assert.All(PersonaInterview.Bank, q => Assert.Contains(q.Section, new[] { "voice", "judgment", "never", "examples" }));
    }

    [Fact]
    public void A_fresh_interview_starts_with_a_small_group_from_one_section()
    {
        var questions = PersonaInterview.Next(new PersonaProfile(), asked: 0, count: 3);

        Assert.Equal(3, questions.Count);
        Assert.Single(questions.Select(q => q.Section).Distinct());
    }

    [Fact]
    public void The_least_filled_section_goes_first()
    {
        var profile = new PersonaProfile(
            Voice: [.. Enumerable.Range(0, 5).Select(i => new PersonaEntry($"v{i}"))],
            Judgment: [.. Enumerable.Range(0, 5).Select(i => new PersonaEntry($"j{i}"))]);

        Assert.All(PersonaInterview.Next(profile, 0, 2), q => Assert.Equal("never", q.Section));
    }

    [Fact]
    public void Questions_already_asked_are_skipped_and_the_bank_eventually_runs_out()
    {
        var first = PersonaInterview.Next(new PersonaProfile(), 0, 2);
        var second = PersonaInterview.Next(new PersonaProfile(), 2, 2);

        Assert.Empty(first.Intersect(second));
        Assert.Empty(PersonaInterview.Next(new PersonaProfile(), PersonaInterview.Bank.Count, 3));
    }

    [Fact]
    public void A_negative_or_oversized_count_is_clamped() =>
        Assert.InRange(PersonaInterview.Next(new PersonaProfile(), -5, 99).Count, 1, 5);
}
