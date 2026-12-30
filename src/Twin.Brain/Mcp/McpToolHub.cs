using System.Collections.Concurrent;
using System.Text.Json;
using Twin.Brain.Policy;
using Twin.Brain.Tools;
using Twin.Contracts;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Twin.Brain.Mcp;

public sealed class McpOptions
{
    public const string Section = "Mcp";

    /// <summary>Server name → MCP endpoint, e.g. "productivity" → "https+http://productivity/mcp" (Aspire service discovery).</summary>
    public Dictionary<string, string> Servers { get; set; } = [];
}

/// <summary>
/// Connects to the configured MCP servers (ADR-0001, D1) and exposes their tools to the agent loop.
/// A server that is down only removes its tools for the turn: the Brain keeps working.
/// </summary>
public sealed class McpToolHub(
    IHttpClientFactory httpClientFactory,
    IOptions<McpOptions> mcpOptions,
    IOptions<TwinOptions> twinOptions,
    TimeProvider time,
    ILoggerFactory loggerFactory) : IAsyncDisposable
{
    public const string HttpClientName = "mcp";

    private static readonly TimeSpan ToolListLifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, ServerState> _servers = new();
    private readonly ILogger _logger = loggerFactory.CreateLogger<McpToolHub>();

    /// <summary>
    /// Tools that only the Brain itself may call, never the model: the memory import's, which would let it read mail in bulk, and the
    /// one that returns the bytes of an attachment, which read_attachment turns into text.
    /// </summary>
    public static readonly IReadOnlySet<string> ImportOnlyTools = new HashSet<string> { "list_sent_emails", Documents.ReadAttachmentTool.FetchTool };

    public static IReadOnlyList<ITwinTool> OfferedToAgent(IEnumerable<ITwinTool> tools) =>
        [.. tools.Where(t => !ImportOnlyTools.Contains(t.Name))];

    /// <summary>The tools of every server that the agent loop may use. Import-only tools are not among them.</summary>
    public async Task<IReadOnlyList<ITwinTool>> GetToolsAsync(CancellationToken cancellationToken) =>
        OfferedToAgent(await GetAllToolsAsync(cancellationToken));

    /// <summary>One tool by name, including the import-only ones; for endpoints of the Brain itself, never for the agent.</summary>
    public async Task<ITwinTool?> FindToolAsync(string name, CancellationToken cancellationToken) =>
        (await GetAllToolsAsync(cancellationToken)).FirstOrDefault(t => t.Name == name);

    private async Task<IReadOnlyList<ITwinTool>> GetAllToolsAsync(CancellationToken cancellationToken)
    {
        List<ITwinTool> tools = [];
        foreach (var (name, endpoint) in mcpOptions.Value.Servers)
        {
            tools.AddRange(await GetServerToolsAsync(name, endpoint, cancellationToken));
        }

        return tools;
    }

    /// <summary>
    /// Asks the server for its tools now (not from the 5-minute cache) and refreshes the cache. Throws with the reason when the
    /// server cannot be reached, so a status check can show it; the next turn reconnects.
    /// </summary>
    public async Task<int> ProbeAsync(string name, CancellationToken cancellationToken)
    {
        if (!mcpOptions.Value.Servers.TryGetValue(name, out var endpoint))
        {
            throw new InvalidOperationException($"MCP server '{name}' is not configured");
        }

        var server = _servers.GetOrAdd(name, _ => new ServerState());
        await server.Lock.WaitAsync(cancellationToken);
        try
        {
            server.Client ??= await ConnectAsync(name, endpoint, cancellationToken);
            var listed = await server.Client.ListToolsAsync(cancellationToken: cancellationToken);
            server.Tools = [.. listed.Select(t => new McpTwinTool(server.Client, t))];
            server.LoadedAt = time.GetUtcNow();
            return listed.Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (server.Client is not null)
            {
                await server.Client.DisposeAsync();
                server.Client = null;
            }

            server.Tools = [];
            throw;
        }
        finally
        {
            server.Lock.Release();
        }
    }

    private async Task<IReadOnlyList<ITwinTool>> GetServerToolsAsync(string name, string endpoint, CancellationToken cancellationToken)
    {
        var server = _servers.GetOrAdd(name, _ => new ServerState());
        await server.Lock.WaitAsync(cancellationToken);
        try
        {
            if (server.Client is not null && time.GetUtcNow() - server.LoadedAt < ToolListLifetime)
            {
                return server.Tools;
            }

            server.Client ??= await ConnectAsync(name, endpoint, cancellationToken);
            var listed = await server.Client.ListToolsAsync(cancellationToken: cancellationToken);
            server.Tools = [.. listed.Select(t => new McpTwinTool(server.Client, t))];
            server.LoadedAt = time.GetUtcNow();
            return server.Tools;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "MCP server {Server} is unavailable: its tools are skipped for this turn", name);
            if (server.Client is not null)
            {
                await server.Client.DisposeAsync();
                server.Client = null;
            }

            server.Tools = [];
            return [];
        }
        finally
        {
            server.Lock.Release();
        }
    }

    private async Task<McpClient> ConnectAsync(string name, string endpoint, CancellationToken cancellationToken)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Name = name,
                Endpoint = new Uri(endpoint),
                AdditionalHeaders = new Dictionary<string, string> { [TwinHeaders.ApiKey] = twinOptions.Value.ApiKey },
            },
            httpClientFactory.CreateClient(HttpClientName),
            loggerFactory,
            true);
        return await McpClient.CreateAsync(transport, null, loggerFactory, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers.Values)
        {
            if (server.Client is not null)
            {
                await server.Client.DisposeAsync();
            }
        }
    }

    private sealed class ServerState
    {
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public McpClient? Client { get; set; }
        public IReadOnlyList<ITwinTool> Tools { get; set; } = [];
        public DateTimeOffset LoadedAt { get; set; }
    }
}

/// <summary>An MCP tool seen through the Brain's tool interface; risk comes from its annotations.</summary>
public sealed class McpTwinTool : ITwinTool
{
    private readonly McpClient _client;

    public McpTwinTool(McpClient client, McpClientTool tool)
    {
        _client = client;
        Name = tool.Name;
        Description = tool.Description ?? "";
        (Risk, ReturnsUntrustedContent) = McpToolRisk.FromAnnotations(tool.ProtocolTool.Annotations);

        var schema = tool.JsonSchema;
        InputProperties = schema.TryGetProperty("properties", out var properties)
            ? properties.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            : [];
        RequiredInputs = schema.TryGetProperty("required", out var required)
            ? [.. required.EnumerateArray().Select(r => r.GetString()!)]
            : [];
    }

    public string Name { get; }
    public string Description { get; }
    public ToolRisk Risk { get; }
    public bool ReturnsUntrustedContent { get; }
    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; }
    public IReadOnlyList<string> RequiredInputs { get; }

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var arguments = input.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
        var result = await _client.CallToolAsync(Name, arguments, cancellationToken: cancellationToken);
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        return result.IsError == true ? throw new InvalidOperationException(text) : text;
    }
}
