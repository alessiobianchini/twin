using Twin.Brain.Mcp;
using Twin.Brain.Policy;
using ModelContextProtocol.Protocol;

namespace Twin.Brain.Tests;

public class McpToolRiskTests
{
    [Fact]
    public void Unannotated_tool_is_dangerous_and_untrusted() =>
        Assert.Equal((ToolRisk.Dangerous, true), McpToolRisk.FromAnnotations(null));

    [Fact]
    public void Read_only_tool_on_external_content_is_a_read_with_untrusted_output() =>
        Assert.Equal((ToolRisk.Read, true), McpToolRisk.FromAnnotations(new() { ReadOnlyHint = true, OpenWorldHint = true }));

    [Fact]
    public void Read_only_closed_world_tool_is_a_trusted_read() =>
        Assert.Equal((ToolRisk.Read, false), McpToolRisk.FromAnnotations(new() { ReadOnlyHint = true, OpenWorldHint = false }));

    [Fact]
    public void Read_only_tool_without_open_world_hint_defaults_to_untrusted() =>
        Assert.Equal((ToolRisk.Read, true), McpToolRisk.FromAnnotations(new() { ReadOnlyHint = true }));

    [Fact]
    public void Non_destructive_write_is_a_write() =>
        Assert.Equal((ToolRisk.Write, false), McpToolRisk.FromAnnotations(new() { ReadOnlyHint = false, DestructiveHint = false }));

    [Fact]
    public void Destructive_tool_is_dangerous() =>
        Assert.Equal((ToolRisk.Dangerous, false), McpToolRisk.FromAnnotations(new() { ReadOnlyHint = false, DestructiveHint = true }));

    [Fact]
    public void Write_without_destructive_hint_defaults_to_dangerous() =>
        Assert.Equal((ToolRisk.Dangerous, false), McpToolRisk.FromAnnotations(new() { ReadOnlyHint = false }));
}
