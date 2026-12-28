using System.Text.Json;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Persona;

public sealed record InterviewQuestion(string Section, string Text);

/// <summary>The guided interview of ADR-0004 (decision 18): questions in groups, answers become profile lines the user confirms.</summary>
public static class PersonaInterview
{
    public static readonly IReadOnlyList<InterviewQuestion> Bank =
    [
        new("voice", "How do you usually start and end a message to a colleague? And to a friend or family member?"),
        new("voice", "Are your messages usually short and direct, or longer and more explained? Does it change with the person?"),
        new("voice", "Which words, expressions or habits do people recognise as yours? Do you use emoji?"),
        new("voice", "How do you write to a client who is late or has made a mistake?"),
        new("judgment", "When two things are urgent, how do you choose which one goes first?"),
        new("judgment", "What do you always check or ask before committing to something or someone?"),
        new("judgment", "How do you say no to a request you do not want to accept?"),
        new("judgment", "What matters more to you when deciding: speed, quality, cost or relationships?"),
        new("never", "What would you never write or promise, even if someone asked you to?"),
        new("never", "Are there people or topics where Twin should never answer in your name?"),
        new("never", "What do you never do on the phone, by email or on chat that others might assume you do?"),
        new("examples", "Write one short message exactly as you would send it to a colleague, to set the tone."),
        new("examples", "Write one short, polite refusal as you would really write it."),
    ];

    /// <summary>Up to <paramref name="count"/> questions from the least-filled section that still has unasked ones. Empty when the bank is exhausted.</summary>
    public static IReadOnlyList<InterviewQuestion> Next(PersonaProfile profile, int asked, int count)
    {
        var filled = PersonaProfile.Sections(profile).Select(s => (Name: s.Name.ToLowerInvariant(), s.Entries.Count)).ToList();

        // The emptiest section first (ties keep the bank order). It is a guide: as the profile grows the order can shift.
        var ordered = Bank
            .OrderBy(q => filled.First(f => f.Name == q.Section).Count)
            .ThenBy(q => filled.FindIndex(f => f.Name == q.Section))
            .ToList();
        return ordered.Skip(Math.Max(asked, 0)).Take(Math.Clamp(count, 1, 5)).ToList();
    }
}

public sealed class NextInterviewQuestionsTool(PersonaStore store) : ITwinTool
{
    public string Name => "next_interview_questions";

    public string Description =>
        "Returns the next few questions of the guided interview that builds the user's profile. Ask them to the user in your own words, " +
        "then turn each answer into one line with propose_persona_line. Call again with 'asked' = how many you have already asked.";

    public ToolRisk Risk => ToolRisk.Read;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["asked"] = JsonSerializer.SerializeToElement(new { type = "integer", description = "Questions already asked in this interview (0 to start)." }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = [];

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var asked = input.TryGetValue("asked", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : 0;
        var profile = (await store.GetActiveAsync(cancellationToken))?.Profile ?? new PersonaProfile();
        var questions = PersonaInterview.Next(profile, asked, 3);
        return questions.Count == 0
            ? "The interview has no more questions. Offer to show the profile (show_persona) so the user can review it."
            : string.Join('\n', questions.Select(q => $"[{q.Section}] {q.Text}"));
    }
}
