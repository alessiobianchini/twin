using System.Text.Json;
using Twin.Brain.Agent;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Persona;

// The profile is the user's own text. Both tools return trusted content; changing it always needs the user's yes.

public sealed class ShowPersonaTool(PersonaStore store) : ITwinTool
{
    public string Name => "show_persona";
    public string Description => "Shows the user's written profile (voice, judgment, never, examples) and its version.";
    public ToolRisk Risk => ToolRisk.Read;
    public bool ReturnsUntrustedContent => false;
    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>();
    public IReadOnlyList<string> RequiredInputs { get; } = [];

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var active = await store.GetActiveAsync(cancellationToken);
        var state = await store.IsEnabledAsync(cancellationToken) ? "on" : "OFF (the user turned the alter ego off)";
        return active is null
            ? "The profile is empty: nothing has been written yet."
            : $"Profile version {active.Version}, alter ego {state}.\n\n{active.Profile.ToMarkdown()}";
    }
}

public sealed class ProposePersonaLineTool(PersonaStore store, TurnContext turn) : ITwinTool
{
    public static readonly string[] Sections = ["voice", "judgment", "never", "examples"];

    public string Name => "propose_persona_line";

    public string Description =>
        "Proposes ONE line to add to the user's profile, for example after the user says 'I would not have said it like that' " +
        "or describes how they write or decide. The line describes the user (not an order to you). The user must confirm it.";

    public ToolRisk Risk => ToolRisk.Write;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["section"] = JsonSerializer.SerializeToElement(new { type = "string", @enum = Sections, description = "voice, judgment, never or examples." }),
        ["text"] = JsonSerializer.SerializeToElement(new { type = "string", description = "One line, at most 300 characters, in the user's language." }),
        ["local_only"] = JsonSerializer.SerializeToElement(new { type = "boolean", description = "True to keep the line away from Claude." }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["section", "text"];

    public IReadOnlyCollection<string> SensitiveInputs { get; } = ["text"];

    // Always: the user reads the line and says yes. This is also how "I would not have said it like that" becomes a rule.
    public bool RequiresConfirmation(IReadOnlyDictionary<string, JsonElement> input) => true;

    public string? ValidateInput(IReadOnlyDictionary<string, JsonElement> input) =>
        PersonaProfile.CheckEntry(input["section"].GetString() ?? "", new PersonaEntry(input["text"].GetString() ?? ""));

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        if (!turn.ConfirmedByUser)
        {
            throw new InvalidOperationException("The profile changes only after the user confirms the line.");
        }

        var section = input["section"].GetString()!;
        var entry = new PersonaEntry(
            input["text"].GetString()!.Trim(),
            input.TryGetValue("local_only", out var local) && local.ValueKind == JsonValueKind.True);
        var profile = (await store.GetActiveAsync(cancellationToken))?.Profile ?? new PersonaProfile();

        var updated = section switch
        {
            "voice" => profile with { Voice = [.. profile.VoiceEntries, entry] },
            "judgment" => profile with { Judgment = [.. profile.JudgmentEntries, entry] },
            "never" => profile with { Never = [.. profile.NeverEntries, entry] },
            "examples" => profile with { Examples = [.. profile.ExampleEntries, entry] },
            _ => throw new ArgumentException($"Unknown section '{section}'."),
        };

        var saved = await store.SaveAsync(updated, "line added from chat", cancellationToken);
        return $"Added to the profile ({section}). It is now version {saved.Version}.";
    }
}

public sealed class SetAlterEgoTool(PersonaStore store) : ITwinTool
{
    public string Name => "set_alter_ego";

    public string Description =>
        "Turns the alter ego on or off when the user asks ('go back to being neutral', 'speak like me again'). Off keeps the profile and the memory.";

    public ToolRisk Risk => ToolRisk.Write;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["enabled"] = JsonSerializer.SerializeToElement(new { type = "boolean", description = "True for the alter ego, false for the neutral assistant." }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["enabled"];

    // Always confirmed: a page or an email must not be able to switch the user's personality.
    public bool RequiresConfirmation(IReadOnlyDictionary<string, JsonElement> input) => true;

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var enabled = input["enabled"].ValueKind == JsonValueKind.True;
        await store.SetEnabledAsync(enabled, cancellationToken);
        return enabled ? "The alter ego is on again." : "The alter ego is off: you answer as the neutral assistant. Profile and memory are kept.";
    }
}
