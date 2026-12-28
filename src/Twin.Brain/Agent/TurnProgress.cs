using System.Text.Json;

namespace Twin.Brain.Agent;

/// <summary>One thing that happens during a turn, for a client that wants to show progress.</summary>
/// <param name="Type">text (a piece of the reply as it is written), tool_started, tool_finished, pending_action, done or error.</param>
/// <param name="Payload">The body of the event; when null the event carries only the tool name.</param>
public sealed record TurnEvent(string Type, string? Tool = null, object? Payload = null);

/// <summary>Server-sent events framing (one event per frame, JSON on a single data line).</summary>
public static class Sse
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Format(TurnEvent e)
    {
        var body = e.Payload ?? (e.Tool is null ? new { } : new { tool = e.Tool });
        return $"event: {e.Type}\ndata: {JsonSerializer.Serialize(body, Json)}\n\n";
    }
}
