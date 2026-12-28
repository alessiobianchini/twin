using System.Text.Json;
using Twin.Brain.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Pgvector;

namespace Twin.Brain.Memory;

/// <summary>A vector with what is needed to compare it later: the model that made it and its length.</summary>
public sealed record EmbeddedText(Vector Vector, string Model, int Dimensions)
{
    /// <summary>Null when the response does not say which model produced the vector: it would be mislabelled.</summary>
    public static EmbeddedText? From(Embedding<float> embedding) =>
        string.IsNullOrWhiteSpace(embedding.ModelId)
            ? null
            : new EmbeddedText(new Vector(embedding.Vector), embedding.ModelId, embedding.Vector.Length);
}

/// <summary>Recall improves a reply but must never be the reason a turn fails.</summary>
public static class BestEffortRecall
{
    /// <returns>The block to add before the user's message, or null when there is nothing or recall is unavailable.</returns>
    public static async Task<string?> RunAsync(
        Func<Task<IReadOnlyList<RecalledFact>>> search,
        Action<IReadOnlyList<RecalledFact>> shown,
        string timeZoneId,
        int maxChars,
        ILogger logger)
    {
        try
        {
            var facts = await search();
            var block = MemoryText.FormatRecall(facts, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId), maxChars);
            shown(facts);
            return block;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Memory recall is unavailable: answering without recalled facts");
            return null;
        }
    }
}

public static class MemoryReembed
{
    /// <summary>Re-embeds facts one by one. A failure stops the run and never touches the vector a fact already has.</summary>
    /// <returns>How many facts got a new vector.</returns>
    public static async Task<int> RefreshAsync(IEnumerable<MemoryFact> stale, Func<string, Task<EmbeddedText?>> embed, string passagePrefix)
    {
        var done = 0;
        foreach (var fact in stale)
        {
            if (await embed(passagePrefix + fact.Text) is not { } embedded)
            {
                break;
            }

            fact.Embedding = embedded.Vector;
            fact.EmbeddingModel = embedded.Model;
            fact.EmbeddingDimensions = embedded.Dimensions;
            done++;
        }

        return done;
    }
}

public static class ToolInput
{
    /// <summary>Null when the input has every required field with the declared type, otherwise a message for the model.</summary>
    public static string? Validate(ITwinTool tool, IReadOnlyDictionary<string, JsonElement> input)
    {
        foreach (var name in tool.RequiredInputs)
        {
            if (!input.TryGetValue(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return $"Tool '{tool.Name}' needs the input '{name}'. Call it again with that field.";
            }
        }

        foreach (var (name, value) in input)
        {
            if (tool.InputProperties.TryGetValue(name, out var allowed) && allowed.TryGetProperty("enum", out var values) &&
                values.ValueKind == JsonValueKind.Array &&
                !values.EnumerateArray().Any(v => v.ValueKind == value.ValueKind && v.ToString() == value.ToString()))
            {
                return $"Tool '{tool.Name}': the input '{name}' must be one of: {string.Join(", ", values.EnumerateArray().Select(v => v.ToString()))}.";
            }

            if (tool.InputProperties.TryGetValue(name, out var schema) && schema.TryGetProperty("type", out var type) &&
                DeclaredTypes(type) is { Count: > 0 } declared &&
                !declared.Any(t => Matches(t, value)))
            {
                var wanted = string.Join(" or ", declared);
                return $"Tool '{tool.Name}': the input '{name}' must be a {wanted}. Call it again with a {wanted}.";
            }
        }

        return null;
    }

    /// <summary>A schema writes its type as "string" or as a list such as ["string", "null"].</summary>
    private static List<string> DeclaredTypes(JsonElement type) => type.ValueKind switch
    {
        JsonValueKind.String => [type.GetString()!],
        JsonValueKind.Array => type.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!).ToList(),
        _ => [],
    };

    private static bool Matches(string declared, JsonElement value) => declared switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" or "number" => value.ValueKind == JsonValueKind.Number,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true,
    };
}

/// <summary>
/// The embeddings client is on the path of every message, so it does not inherit the standard handler (30 s and
/// retries): one short attempt, no retry, and a breaker so that a dead service stops costing time on each message.
/// </summary>
public static class EmbeddingResilience
{
    public const int MinimumThroughput = 3;

    public static IHttpClientBuilder AddEmbeddingResilience(this IHttpClientBuilder builder, TimeSpan timeout)
    {
#pragma warning disable EXTEXP0001
        builder.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        builder.AddResilienceHandler("embeddings", pipeline =>
        {
            pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = 0.5,
                MinimumThroughput = MinimumThroughput,
                SamplingDuration = TimeSpan.FromSeconds(30),
                BreakDuration = TimeSpan.FromSeconds(30),
            });
            pipeline.AddTimeout(timeout);
        });
        return builder;
    }
}
