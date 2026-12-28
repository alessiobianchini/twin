using System.Text.Json;
using Twin.Brain.Agent;
using Twin.Brain.Policy;
using Twin.Brain.Tools;
using Microsoft.Extensions.Options;

namespace Twin.Brain.Memory;

// Facts are the user's own words: none of these tools returns untrusted content. Saving a fact is a write, so a
// "remember" requested by an email or a web page (a turn with untrusted content) needs the user's confirmation.

public sealed class RememberTool(MemoryStore store, TurnContext turn, IOptions<MemoryOptions>? options = null, TimeProvider? time = null) : ITwinTool
{
    public string Name => "remember";

    public string Description =>
        "Saves a lasting fact about the user (preferences, people, places, habits) when the user asks to remember " +
        "something or states something clearly worth keeping. One self-contained sentence per fact.";

    public ToolRisk Risk => ToolRisk.Write;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["fact"] = JsonSerializer.SerializeToElement(new
        {
            type = "string",
            description = $"The fact, written so that it makes sense on its own later (max {MemoryText.MaxLength} characters).",
        }),
        ["valid_until"] = JsonSerializer.SerializeToElement(new
        {
            type = "string",
            description = "Only for a fact that stops being true on a known day (\"in Rome until Friday\"): that last day as yyyy-MM-dd. Leave it out for lasting facts.",
        }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["fact"];

    // The fact is personal text: it lives in MemoryFacts only, never in the audit log or the stored tool call.
    public IReadOnlyCollection<string> SensitiveInputs { get; } = ["fact"];

    // A fact that looks like a secret or an identifier is saved only after the user says so.
    // Also asked when this turn already wrote to the memory: one write per turn runs on its own, more need a yes.
    public bool RequiresConfirmation(IReadOnlyDictionary<string, JsonElement> input) =>
        turn.MemoryWrites >= 1 ||
        (input.TryGetValue("fact", out var fact) && fact.ValueKind == JsonValueKind.String && SecretScreen.LooksSensitive(fact.GetString()!));

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var text = input["fact"].GetString() ?? "";
        var until = ValidityDate.Parse(input.TryGetValue("valid_until", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null, (time ?? TimeProvider.System).GetUtcNow());
        if (until.Error is { } problem)
        {
            return $"Nothing was saved: {problem}";
        }

        // Said again in other words: keep the one that is there (nothing written, so it does not use the turn's one write either).
        if ((await store.SearchAsync(MemoryText.Normalize(text), 1, FactIngest.DuplicateSimilarity, onlyTrusted: false, cancellationToken)).FirstOrDefault() is { } existing)
        {
            turn.ShowFacts([existing.Id]);
            return $"Already remembered ({existing.Id}): {existing.Text} Nothing was saved; if it has changed, use supersede_fact.";
        }

        var source = FactProvenance.Classify(text, turn.UserText, turn.ConfirmedByUser);
        var fact = await store.RememberAsync(text, turn.ConversationId, source, cancellationToken, validUntil: until.Value);
        turn.RecordMemoryWrite();
        if (source == FactSource.Unverified)
        {
            return $"Saved fact {fact.Id} as UNVERIFIED: it does not match what the user wrote, so it will not be recalled " +
                   $"automatically. Tell the user what you saved and why; if they agree, they can ask you to save it again.";
        }

        // Facts that may now contradict this one: the model decides, the user confirms the replacement.
        var threshold = (options?.Value ?? new MemoryOptions()).SearchThreshold;
        var related = (await store.SearchAsync(fact.Text, 4, threshold, onlyTrusted: false, cancellationToken))
            .Where(f => f.Id != fact.Id).Take(3).ToList();
        turn.ShowFacts(related.Select(f => f.Id));
        var hint = MemoryText.FormatRelated(related);
        return $"Saved fact {fact.Id}." + (hint is null ? "" : "\n" + hint);
    }
}

public sealed class SearchMemoryTool(
    MemoryStore store,
    IOptions<MemoryOptions> options,
    IOptions<TwinOptions> twin,
    TurnContext turn,
    ILogger<SearchMemoryTool> logger) : ITwinTool
{
    public string Name => "search_memory";
    public string Description => "Searches the saved facts about the user by meaning. Returns ids, dates and texts.";
    public ToolRisk Risk => ToolRisk.Read;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["query"] = JsonSerializer.SerializeToElement(new { type = "string", description = "What to look for." }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["query"];

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        // Same window as the automatic recall unless Memory:SearchMinSimilarity says otherwise: a looser bar returns
        // unrelated facts (e5 scores them 0.75-0.81), i.e. the whole memory in one call.
        var threshold = options.Value.SearchThreshold;
        var facts = await store.SearchAsync(input["query"].GetString() ?? "", options.Value.RecallCount, threshold, onlyTrusted: false, cancellationToken);
        logger.LogInformation("search_memory: {Count} facts at similarity >= {Threshold}", facts.Count, threshold);
        turn.ShowFacts(facts.Select(f => f.Id));
        return MemoryText.FormatRecall(facts, TimeZoneInfo.FindSystemTimeZoneById(twin.Value.TimeZone))
            ?? "No saved fact matches (or the embedding service is unavailable).";
    }
}

public sealed class ForgetTool(MemoryStore store, TurnContext turn) : ITwinTool
{
    public string Name => "forget";

    public string Description =>
        "Forgets a saved fact by id (find it with search_memory first). It can be restored for 30 days with restore_memory.";

    public ToolRisk Risk => ToolRisk.Write;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["id"] = JsonSerializer.SerializeToElement(new { type = "string", description = "Fact id." }),
    };

    // Needs a yes unless the fact was shown in this turn and nothing else was written: a fact the user never saw,
    // or a second change in one turn, is how a poisoned fact could empty or rewrite the memory.
    public bool RequiresConfirmation(IReadOnlyDictionary<string, JsonElement> input) => MemoryGuard.NeedsConfirmation(turn, input);

    public IReadOnlyList<string> RequiredInputs { get; } = ["id"];

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(input["id"].GetString(), out var id) || !await store.ForgetAsync(id, cancellationToken))
        {
            throw new InvalidOperationException("No saved fact with that id.");
        }

        turn.RecordMemoryWrite();
        return $"Fact {id} forgotten. It can be restored for 30 days.";
    }
}

public sealed class RestoreMemoryTool(MemoryStore store, TurnContext turn) : ITwinTool
{
    public string Name => "restore_memory";
    public string Description => "Restores a fact forgotten in the last 30 days, by id.";
    public ToolRisk Risk => ToolRisk.Write;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["id"] = JsonSerializer.SerializeToElement(new { type = "string", description = "Fact id." }),
    };

    // Needs a yes unless the fact was shown in this turn and nothing else was written: a fact the user never saw,
    // or a second change in one turn, is how a poisoned fact could empty or rewrite the memory.
    public bool RequiresConfirmation(IReadOnlyDictionary<string, JsonElement> input) => MemoryGuard.NeedsConfirmation(turn, input);

    public IReadOnlyList<string> RequiredInputs { get; } = ["id"];

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(input["id"].GetString(), out var id) || !await store.RestoreAsync(id, cancellationToken))
        {
            throw new InvalidOperationException("No forgotten fact with that id (after 30 days facts are deleted).");
        }

        turn.RecordMemoryWrite();
        return $"Fact {id} restored.";
    }
}

/// <summary>The rule shared by forget and restore_memory.</summary>
internal static class MemoryGuard
{
    public static bool NeedsConfirmation(TurnContext turn, IReadOnlyDictionary<string, JsonElement> input) =>
        turn.MemoryWrites >= 1 ||
        !(input.TryGetValue("id", out var id) && Guid.TryParse(id.GetString(), out var factId) && turn.WasShown(factId));
}

public sealed class SupersedeFactTool(MemoryStore store, TurnContext turn) : ITwinTool
{
    public string Name => "supersede_fact";

    public string Description =>
        "Marks a saved fact as replaced by a newer one about the same thing (for example the old and the new city of residence). " +
        "The old one is hidden from recall but kept in the history; the user can restore it.";

    public ToolRisk Risk => ToolRisk.Write;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["old_id"] = JsonSerializer.SerializeToElement(new { type = "string", description = "Id of the fact that is no longer true." }),
        ["new_id"] = JsonSerializer.SerializeToElement(new { type = "string", description = "Id of the fact that replaces it." }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["old_id", "new_id"];

    // It hides a fact the user may not have meant to drop, so the user always says yes first.
    public bool RequiresConfirmation(IReadOnlyDictionary<string, JsonElement> input) => true;

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(input["old_id"].GetString(), out var oldId) || !Guid.TryParse(input["new_id"].GetString(), out var newId) ||
            !await store.SupersedeAsync(oldId, newId, cancellationToken))
        {
            throw new InvalidOperationException("Both ids must be saved facts that are not forgotten, and different from each other.");
        }

        turn.RecordMemoryWrite();
        return $"Fact {oldId} is now replaced by {newId}. It is hidden from recall and can be restored with restore_memory.";
    }
}
