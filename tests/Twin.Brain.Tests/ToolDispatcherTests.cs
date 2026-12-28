using System.Text.Json;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Tests;

public class ToolDispatcherTests
{
    private static readonly Dictionary<string, JsonElement> NoInput = [];

    private sealed class FakeTool(string name, ToolRisk risk, bool untrusted = false, Exception? throws = null) : ITwinTool
    {
        public int Calls { get; private set; }
        public string Name => name;
        public string Description => "fake";
        public ToolRisk Risk => risk;
        public bool ReturnsUntrustedContent => untrusted;
        public IReadOnlyDictionary<string, JsonElement> InputProperties => new Dictionary<string, JsonElement>();
        public IReadOnlyList<string> RequiredInputs => [];

        public Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
        {
            Calls++;
            if (throws is not null) throw throws;
            return Task.FromResult($"{name} done");
        }
    }

    private static ToolDispatcher Dispatcher(params ITwinTool[] tools) => new(tools, new ToolPolicy());

    [Fact]
    public async Task Unknown_tool_is_denied_and_reported_as_error()
    {
        var result = await Dispatcher().DispatchAsync("nope", NoInput, false, CancellationToken.None);

        Assert.Equal(PolicyDecision.Deny, result.Decision);
        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Allowed_tool_runs_and_returns_its_output()
    {
        var tool = new FakeTool("read_it", ToolRisk.Read);

        var result = await Dispatcher(tool).DispatchAsync("read_it", NoInput, false, CancellationToken.None);

        Assert.Equal(PolicyDecision.Allow, result.Decision);
        Assert.Equal("read_it done", result.Output);
        Assert.False(result.IsError);
        Assert.Equal(1, tool.Calls);
    }

    [Fact]
    public async Task Dangerous_tool_is_not_run_without_confirmation()
    {
        var tool = new FakeTool("send_it", ToolRisk.Dangerous);

        var result = await Dispatcher(tool).DispatchAsync("send_it", NoInput, false, CancellationToken.None);

        Assert.Equal(PolicyDecision.RequireConfirmation, result.Decision);
        Assert.Equal(0, tool.Calls);
        Assert.Contains("confirm", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Tool_returning_external_content_marks_the_turn_untrusted()
    {
        var tool = new FakeTool("read_mail", ToolRisk.Read, untrusted: true);

        var result = await Dispatcher(tool).DispatchAsync("read_mail", NoInput, false, CancellationToken.None);

        Assert.True(result.ProducedUntrustedContent);
    }

    [Fact]
    public async Task Failing_tool_is_reported_as_error_to_the_model()
    {
        var tool = new FakeTool("broken", ToolRisk.Read, throws: new InvalidOperationException("boom"));

        var result = await Dispatcher(tool).DispatchAsync("broken", NoInput, false, CancellationToken.None);

        Assert.True(result.IsError);
        Assert.Contains("boom", result.Output);
    }
}
