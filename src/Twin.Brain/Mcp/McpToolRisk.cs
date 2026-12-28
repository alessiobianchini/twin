using Twin.Brain.Policy;
using ModelContextProtocol.Protocol;

namespace Twin.Brain.Mcp;

/// <summary>
/// Maps MCP tool annotations to the Brain's risk levels. Missing hints take the MCP spec defaults
/// (readOnly: false, destructive: true, openWorld: true), so an unannotated tool needs confirmation.
/// </summary>
public static class McpToolRisk
{
    public static (ToolRisk Risk, bool ReturnsUntrustedContent) FromAnnotations(ToolAnnotations? annotations)
    {
        if (annotations?.ReadOnlyHint == true)
        {
            return (ToolRisk.Read, annotations.OpenWorldHint ?? true);
        }

        if (annotations is null)
        {
            return (ToolRisk.Dangerous, true);
        }

        return (annotations.DestructiveHint ?? true) ? (ToolRisk.Dangerous, false) : (ToolRisk.Write, false);
    }
}
