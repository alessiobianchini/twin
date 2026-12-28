using System.Text.Json;
using Twin.Brain.Policy;
using Microsoft.Extensions.Options;

namespace Twin.Brain.Tools;

/// <summary>M0 demo tool (read): current date and time in the user's time zone.</summary>
public sealed class GetCurrentTimeTool(TimeProvider time, IOptions<TwinOptions> options) : ITwinTool
{
    public string Name => "get_current_time";
    public string Description => "Returns the current date and time in the user's time zone.";
    public ToolRisk Risk => ToolRisk.Read;
    public bool ReturnsUntrustedContent => false;
    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>();
    public IReadOnlyList<string> RequiredInputs { get; } = [];

    public Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone);
        return Task.FromResult($"{now:yyyy-MM-dd'T'HH:mm:sszzz} ({zone.Id}, {now:dddd})");
    }
}

/// <summary>
/// M0 demo tool (dangerous): pretends to send a message. Exercises the confirmation flow; sends nothing.
/// </summary>
public sealed class SendMessageTool : ITwinTool
{
    public string Name => "send_message";
    public string Description => "Sends a short text message to a contact.";
    public ToolRisk Risk => ToolRisk.Dangerous;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["to"] = JsonSerializer.SerializeToElement(new { type = "string", description = "Contact name" }),
        ["text"] = JsonSerializer.SerializeToElement(new { type = "string", description = "Message text" }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["to", "text"];

    public Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var to = input["to"].GetString();
        return Task.FromResult($"[demo] Message to {to} recorded; nothing was really sent.");
    }
}
