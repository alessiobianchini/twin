namespace Twin.Brain.Policy;

public enum ToolRisk
{
    Read,
    Write,
    Dangerous,
}

public enum PolicyDecision
{
    Allow,
    RequireConfirmation,
    Deny,
}

/// <summary>
/// Decides whether a tool call requested by the model may run (ADR-0001, Security).
/// </summary>
public sealed class ToolPolicy
{
    /// <param name="risk">Risk level of the requested tool; <c>null</c> when the tool is unknown.</param>
    /// <param name="turnHasUntrustedContent">True when this turn already read external content (email, web, documents).</param>
    public PolicyDecision Evaluate(ToolRisk? risk, bool turnHasUntrustedContent, bool alwaysAsk = false) => risk switch
    {
        null => PolicyDecision.Deny,
        ToolRisk.Read => PolicyDecision.Allow,
        ToolRisk.Write => turnHasUntrustedContent || alwaysAsk ? PolicyDecision.RequireConfirmation : PolicyDecision.Allow,
        _ => PolicyDecision.RequireConfirmation,
    };
}
