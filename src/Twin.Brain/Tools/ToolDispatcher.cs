using System.Text.Json;
using Twin.Brain.Memory;
using Twin.Brain.Policy;

namespace Twin.Brain.Tools;

public sealed record ToolDispatchResult(
    PolicyDecision Decision,
    string Output,
    bool IsError,
    bool ProducedUntrustedContent);

/// <summary>
/// Applies the policy to a tool call requested by the model and runs the tool when allowed.
/// </summary>
public sealed class ToolDispatcher(IEnumerable<ITwinTool> tools, ToolPolicy policy, IReadOnlySet<string>? alwaysAsk = null)
{
    private readonly Dictionary<string, ITwinTool> _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);

    public IReadOnlyCollection<ITwinTool> Tools => _tools.Values;

    public ITwinTool? Find(string toolName) => _tools.GetValueOrDefault(toolName);

    public async Task<ToolDispatchResult> DispatchAsync(
        string toolName,
        IReadOnlyDictionary<string, JsonElement> input,
        bool turnHasUntrustedContent,
        CancellationToken cancellationToken)
    {
        var tool = Find(toolName);
        if (tool is not null && (ToolInput.Validate(tool, input) ?? tool.ValidateInput(input)) is { } problem)
        {
            return new(PolicyDecision.Allow, problem, IsError: true, ProducedUntrustedContent: false);
        }

        var decision = policy.Evaluate(tool?.Risk, turnHasUntrustedContent, alwaysAsk is not null && alwaysAsk.Contains(toolName));
        if (decision == PolicyDecision.Allow && tool!.RequiresConfirmation(input))
        {
            decision = PolicyDecision.RequireConfirmation;
        }

        switch (decision)
        {
            case PolicyDecision.Deny:
                return new(decision, $"Tool '{toolName}' is unknown or not allowed.", IsError: true, ProducedUntrustedContent: false);

            case PolicyDecision.RequireConfirmation:
                return new(
                    decision,
                    "NOT executed: this action needs the user's explicit confirmation. " +
                    "Tell the user exactly what you are about to do and that they must confirm it.",
                    IsError: false,
                    ProducedUntrustedContent: false);
        }

        return await ExecuteAsync(tool!, input, cancellationToken);
    }

    /// <summary>Runs a tool without a policy check: only for actions the user has already confirmed.</summary>
    public async Task<ToolDispatchResult> ExecuteAsync(
        ITwinTool tool,
        IReadOnlyDictionary<string, JsonElement> input,
        CancellationToken cancellationToken)
    {
        try
        {
            var output = await tool.ExecuteAsync(input, cancellationToken);
            return new(PolicyDecision.Allow, output, IsError: false, tool.ReturnsUntrustedContent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(PolicyDecision.Allow, $"Tool '{tool.Name}' failed: {ex.Message}", IsError: true, ProducedUntrustedContent: false);
        }
    }
}
