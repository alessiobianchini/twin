using System.Text.Json;
using Twin.Brain.Mcp;
using Twin.Brain.Memory;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Tests;

public class ImportOnlyToolsTests
{
    private sealed class FakeTool(string name) : ITwinTool
    {
        public string Name => name;
        public string Description => "fake";
        public ToolRisk Risk => ToolRisk.Read;
        public bool ReturnsUntrustedContent => true;
        public IReadOnlyDictionary<string, JsonElement> InputProperties => new Dictionary<string, JsonElement>();
        public IReadOnlyList<string> RequiredInputs => [];
        public Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken) => Task.FromResult("");
    }

    [Fact]
    public void The_sent_mail_tool_is_kept_out_of_what_the_agent_is_offered()
    {
        ITwinTool[] all = [new FakeTool("list_emails"), new FakeTool(MailImport.Tool), new FakeTool("read_email")];

        var offered = McpToolHub.OfferedToAgent(all);

        Assert.Equal(["list_emails", "read_email"], offered.Select(t => t.Name));
    }

    [Fact]
    public void The_tool_name_the_import_calls_is_the_one_the_agent_must_not_see() =>
        Assert.Contains("list_sent_emails", McpToolHub.ImportOnlyTools);

    [Fact]
    public async Task With_no_server_configured_the_hub_offers_nothing_and_finds_nothing()
    {
        await using var hub = new McpToolHub(null!, Microsoft.Extensions.Options.Options.Create(new McpOptions()),
            Microsoft.Extensions.Options.Options.Create(new TwinOptions()), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);

        Assert.Empty(await hub.GetToolsAsync(default));
        Assert.Null(await hub.FindToolAsync(MailImport.Tool, default));
    }
}
