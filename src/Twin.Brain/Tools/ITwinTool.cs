using System.Text.Json;
using Twin.Brain.Policy;

namespace Twin.Brain.Tools;

/// <summary>
/// A capability the model can call. In M0 tools run in-process; from M1 they come from MCP servers.
/// </summary>
public interface ITwinTool
{
    string Name { get; }
    string Description { get; }
    ToolRisk Risk { get; }

    /// <summary>True when the output contains external content (email, web, documents) that must not be trusted.</summary>
    bool ReturnsUntrustedContent { get; }

    /// <summary>JSON Schema "properties" of the tool input.</summary>
    IReadOnlyDictionary<string, JsonElement> InputProperties { get; }
    IReadOnlyList<string> RequiredInputs { get; }

    /// <summary>Input fields whose values must never be written to the audit log or kept once the action is resolved.</summary>
    IReadOnlyCollection<string> SensitiveInputs => [];

    /// <summary>True when this call needs the user's confirmation even though the tool's risk level would allow it.</summary>
    bool RequiresConfirmation(IReadOnlyDictionary<string, JsonElement> input) => false;

    /// <summary>Null when the input is acceptable. Checked before asking the user anything, so they are never asked to confirm an input that cannot work.</summary>
    string? ValidateInput(IReadOnlyDictionary<string, JsonElement> input) => null;

    Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken);
}
