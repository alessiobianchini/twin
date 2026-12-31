using System.Text.Json;
using Microsoft.Extensions.AI;
using Twin.Brain.Tools;

namespace Twin.Brain.LocalModel;

public sealed record LocalToolCall(string Id, string Name, IReadOnlyDictionary<string, JsonElement> Input);

public sealed record LocalToolOutcome(string Output, bool IsError);

/// <summary>What a local turn produced: the reply and the messages to store, in the same block format Claude turns use.</summary>
public sealed record LocalTurnResult(string Reply, IReadOnlyList<(string Role, string ContentJson)> NewMessages);

/// <summary>
/// The tool loop on a local model (any OpenAI-compatible server with tool calling, e.g. vLLM). Our own loop, like the
/// Claude one: tools are only declared, never invoked by the client, so every call still goes through the policy.
/// </summary>
public static class LocalAgentLoop
{
    public const string TooManyStepsReply = "I stopped: the request needed too many steps.";

    public static async Task<LocalTurnResult> RunAsync(
        IChatClient chat,
        string system,
        IReadOnlyList<ChatMessage> history,
        IReadOnlyCollection<ITwinTool> tools,
        Func<LocalToolCall, Task<LocalToolOutcome>> execute,
        int maxIterations,
        int maxTokens,
        CancellationToken cancellationToken,
        Func<string, Task>? onText = null,
        string noAnswerReply = "I have no answer to give you.",
        Action<UsageDetails>? onUsage = null)
    {
        List<ChatMessage> messages = [new(ChatRole.System, system), .. history];
        var options = new ChatOptions
        {
            MaxOutputTokens = maxTokens,
            Tools = [.. tools.Select(Declare)],
            ToolMode = ChatToolMode.Auto,
        };
        List<(string Role, string ContentJson)> stored = [];

        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            var response = onText is null
                ? await chat.GetResponseAsync(messages, options, cancellationToken)
                : await StreamAsync(chat, messages, options, onText, cancellationToken);
            onUsage?.Invoke(response.Usage ?? new UsageDetails());
            var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
            var text = response.Text.Trim();

            List<object> blocks = [];
            if (text.Length > 0)
            {
                blocks.Add(new { type = "text", text });
            }

            var ids = new List<string>();
            foreach (var call in calls)
            {
                var id = string.IsNullOrEmpty(call.CallId) ? "call_" + Guid.NewGuid().ToString("N")[..12] : call.CallId;
                ids.Add(id);
                blocks.Add(new { type = "tool_use", id, name = call.Name, input = InputOf(call) });
            }

            if (blocks.Count > 0)
            {
                stored.Add(("assistant", JsonSerializer.Serialize(blocks)));
            }

            if (calls.Count == 0)
            {
                return new LocalTurnResult(text.Length > 0 ? text : noAnswerReply, stored);
            }

            messages.AddRange(response.Messages);
            List<object> resultBlocks = [];
            List<AIContent> resultContents = [];
            for (var i = 0; i < calls.Count; i++)
            {
                var outcome = calls[i].Exception is not null
                    ? new LocalToolOutcome("The tool arguments were not valid JSON: call the tool again with valid arguments.", true)
                    : await execute(new LocalToolCall(ids[i], calls[i].Name, InputOf(calls[i])));
                resultBlocks.Add(new { type = "tool_result", tool_use_id = ids[i], content = outcome.Output, is_error = outcome.IsError });
                resultContents.Add(new FunctionResultContent(ids[i], outcome.Output));
            }

            stored.Add(("user", JsonSerializer.Serialize(resultBlocks)));
            messages.Add(new ChatMessage(ChatRole.Tool, resultContents));
        }

        return new LocalTurnResult(TooManyStepsReply, stored);
    }

    /// <summary>Reads the streamed answer, tells the listener each piece of text, and returns the same response a normal call would.</summary>
    private static async Task<ChatResponse> StreamAsync(
        IChatClient chat, List<ChatMessage> messages, ChatOptions options, Func<string, Task> onText, CancellationToken cancellationToken)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (var update in chat.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            updates.Add(update);
            if (!string.IsNullOrEmpty(update.Text))
            {
                await onText(update.Text);
            }
        }

        return updates.ToChatResponse();
    }

    private static AIFunctionDeclaration Declare(ITwinTool tool) =>
        AIFunctionFactory.CreateDeclaration(
            tool.Name,
            tool.Description,
            JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = tool.InputProperties,
                required = tool.RequiredInputs,
            }));

    private static Dictionary<string, JsonElement> InputOf(FunctionCallContent call)
    {
        Dictionary<string, JsonElement> input = [];
        foreach (var (key, value) in call.Arguments ?? new Dictionary<string, object?>())
        {
            input[key] = value is JsonElement element ? element.Clone() : JsonSerializer.SerializeToElement(value);
        }

        return input;
    }
}

/// <summary>Turns the stored messages (Claude block format) into chat messages that keep tool calls and results.</summary>
public static class LocalToolHistory
{
    /// <summary>
    /// Keeps text, tool calls and tool results; drops thinking. Takes at most <paramref name="maxMessages"/> recent messages,
    /// starting at a user text message so no tool result is left without its call. A call without its result is dropped.
    /// </summary>
    public static IReadOnlyList<ChatMessage> FromStored(IEnumerable<(string Role, string ContentJson)> stored, int maxMessages)
    {
        List<ChatMessage> all = [];
        foreach (var (role, contentJson) in stored)
        {
            using var document = JsonDocument.Parse(contentJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            List<AIContent> texts = [];
            List<AIContent> calls = [];
            List<AIContent> results = [];
            foreach (var block in document.RootElement.EnumerateArray())
            {
                switch (block.TryGetProperty("type", out var type) ? type.GetString() : null)
                {
                    case "text" when block.TryGetProperty("text", out var text) && !string.IsNullOrWhiteSpace(text.GetString()):
                        texts.Add(new TextContent(text.GetString()!));
                        break;
                    case "image" when role == "user":
                        var source = block.GetProperty("source");
                        texts.Add(new DataContent(source.GetProperty("data").GetBytesFromBase64(), source.GetProperty("media_type").GetString()!));
                        break;
                    case "tool_use" when role == "assistant":
                        var input = block.TryGetProperty("input", out var raw) && raw.ValueKind == JsonValueKind.Object
                            ? raw.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())
                            : [];
                        calls.Add(new FunctionCallContent(block.GetProperty("id").GetString()!, block.GetProperty("name").GetString()!, input));
                        break;
                    case "tool_result" when role == "user":
                        results.Add(new FunctionResultContent(block.GetProperty("tool_use_id").GetString()!, ResultText(block)));
                        break;
                }
            }

            if (role == "assistant")
            {
                if (texts.Count + calls.Count > 0)
                {
                    all.Add(new ChatMessage(ChatRole.Assistant, [.. texts, .. calls]));
                }
            }
            else
            {
                if (results.Count > 0)
                {
                    all.Add(new ChatMessage(ChatRole.Tool, results));
                }

                if (texts.Count > 0)
                {
                    all.Add(new ChatMessage(ChatRole.User, texts));
                }
            }
        }

        var paired = DropUnpaired(all);
        var recent = paired.Skip(Math.Max(0, paired.Count - maxMessages))
            .SkipWhile(m => m.Role != ChatRole.User)
            .ToList();
        return recent;
    }

    private static string ResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content))
        {
            return "";
        }

        return content.ValueKind switch
        {
            JsonValueKind.String => content.GetString() ?? "",
            JsonValueKind.Array => string.Join("\n", content.EnumerateArray()
                .Select(b => b.TryGetProperty("text", out var t) ? t.GetString() : null)
                .Where(t => !string.IsNullOrEmpty(t))),
            _ => content.GetRawText(),
        };
    }

    /// <summary>An assistant message with tool calls must be followed by the results of exactly those calls; anything else is dropped.</summary>
    private static List<ChatMessage> DropUnpaired(List<ChatMessage> messages)
    {
        List<ChatMessage> kept = [];
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var callIds = message.Contents.OfType<FunctionCallContent>().Select(c => c.CallId).ToHashSet();
            if (message.Role == ChatRole.Assistant && callIds.Count > 0)
            {
                var next = i + 1 < messages.Count ? messages[i + 1] : null;
                var resultIds = next is { Role.Value: "tool" } ? next.Contents.OfType<FunctionResultContent>().Select(r => r.CallId).ToHashSet() : [];
                if (!callIds.SetEquals(resultIds))
                {
                    // Skip the call, and the results that belonged to it.
                    if (next is not null && next.Role == ChatRole.Tool)
                    {
                        i++;
                    }

                    continue;
                }
            }
            else if (message.Role == ChatRole.Tool)
            {
                // A result reached without its call (handled above when paired).
                continue;
            }

            kept.Add(message);
            if (message.Role == ChatRole.Assistant && callIds.Count > 0)
            {
                kept.Add(messages[++i]);
            }
        }

        return kept;
    }
}
