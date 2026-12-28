using Twin.Brain.Policy;

namespace Twin.Brain.Tests;

public class ToolPolicyTests
{
    private readonly ToolPolicy _policy = new();

    [Fact]
    public void Unknown_tool_is_denied() =>
        Assert.Equal(PolicyDecision.Deny, _policy.Evaluate(null, turnHasUntrustedContent: false));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_tool_is_always_allowed(bool untrusted) =>
        Assert.Equal(PolicyDecision.Allow, _policy.Evaluate(ToolRisk.Read, untrusted));

    [Fact]
    public void Write_tool_is_allowed_in_a_clean_turn() =>
        Assert.Equal(PolicyDecision.Allow, _policy.Evaluate(ToolRisk.Write, turnHasUntrustedContent: false));

    [Fact]
    public void Write_tool_needs_confirmation_after_untrusted_content() =>
        Assert.Equal(PolicyDecision.RequireConfirmation, _policy.Evaluate(ToolRisk.Write, turnHasUntrustedContent: true));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dangerous_tool_always_needs_confirmation(bool untrusted) =>
        Assert.Equal(PolicyDecision.RequireConfirmation, _policy.Evaluate(ToolRisk.Dangerous, untrusted));
}
