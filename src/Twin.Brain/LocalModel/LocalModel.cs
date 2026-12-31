using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;

namespace Twin.Brain.LocalModel;

public enum LocalModelProvider
{
    /// <summary>No local model: when Claude fails, the turn fails.</summary>
    None,

    /// <summary>Ollama (the AppHost runs it as a container). Talks to its /v1 endpoint.</summary>
    Ollama,

    /// <summary>Any OpenAI-compatible server (vLLM, LM Studio, llama.cpp, a remote endpoint...).</summary>
    OpenAICompatible,
}

public sealed class LocalModelOptions
{
    public const string Section = "Twin:LocalModel";
    public const string HttpClientName = "localmodel";

    public LocalModelProvider Provider { get; set; } = LocalModelProvider.None;

    /// <summary>Base URL ending in /v1, e.g. http://localhost:11434/v1.</summary>
    public string Endpoint { get; set; } = "";

    public string Model { get; set; } = "";

    /// <summary>Secret for hosted endpoints. Ollama ignores it. Never in appsettings.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>Most recent stored messages sent to the local model: small models have small contexts.</summary>
    public int MaxHistoryMessages { get; set; } = 20;

    /// <summary>
    /// Sends <c>chat_template_kwargs: {enable_thinking: false}</c> so reasoning models (Qwen3 and similar on vLLM) answer without
    /// a long hidden reasoning pass: several times faster, a little less careful. Ignored by servers that do not know it.
    /// </summary>
    public bool DisableThinking { get; set; }

    /// <summary>Wall-clock budget of one chat turn on the local model, tool calls included.</summary>
    public int TurnTimeoutSeconds { get; set; } = 180;

    /// <summary>The first problem found, or null when the options are usable.</summary>
    public static string? Validate(LocalModelOptions options)
    {
        if (options.Provider == LocalModelProvider.None)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(options.Model))
        {
            return $"Twin:LocalModel:Model is required with Provider={options.Provider}.";
        }

        if (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out _))
        {
            return $"Twin:LocalModel:Endpoint must be an absolute URL with Provider={options.Provider}.";
        }

        if (options.TurnTimeoutSeconds < 1)
        {
            return "Twin:LocalModel:TurnTimeoutSeconds must be at least 1.";
        }

        return options.MaxHistoryMessages < 1 ? "Twin:LocalModel:MaxHistoryMessages must be at least 1." : null;
    }
}

public static class LocalChatClientFactory
{
    /// <summary>Chat client for any OpenAI-compatible endpoint, sent through the given (service-discovery aware) HttpClient.</summary>
    public static IChatClient Create(Uri endpoint, string apiKey, string model, HttpClient httpClient)
    {
        // The OpenAI client appends /chat/completions to the endpoint path: keep the trailing slash of ".../v1/".
        var baseUri = endpoint.AbsoluteUri.EndsWith('/') ? endpoint : new Uri(endpoint.AbsoluteUri + "/");
        var client = new OpenAIClient(new ApiKeyCredential(string.IsNullOrEmpty(apiKey) ? "none" : apiKey), new OpenAIClientOptions
        {
            Endpoint = baseUri,
            Transport = new HttpClientPipelineTransport(httpClient),
        });
        return client.GetChatClient(model).AsIChatClient();
    }
}

/// <summary>Turns the stored Claude messages into plain chat messages a small local model can read.</summary>
public static class LocalChatHistory
{
    /// <summary>
    /// Keeps only the text the user and Twin exchanged: tool calls, tool results and thinking blocks are dropped, because a
    /// local model has no tools and cannot read Claude's thinking. Consecutive messages of one role are merged, the result
    /// ends with a user message and holds at most <paramref name="maxMessages"/> messages, starting with a user one.
    /// </summary>
    public static IReadOnlyList<ChatMessage> FromStored(IEnumerable<(string Role, string ContentJson)> stored, int maxMessages)
    {
        List<(ChatRole Role, string Text)> merged = [];
        foreach (var (role, contentJson) in stored)
        {
            var text = TextOf(contentJson);
            if (text.Length == 0)
            {
                continue;
            }

            var chatRole = role == "assistant" ? ChatRole.Assistant : ChatRole.User;
            if (merged.Count > 0 && merged[^1].Role == chatRole)
            {
                merged[^1] = (chatRole, merged[^1].Text + "\n\n" + text);
            }
            else
            {
                merged.Add((chatRole, text));
            }
        }

        // The model must answer the last thing the user said: whatever Twin wrote after it was an intermediate step.
        while (merged.Count > 0 && merged[^1].Role == ChatRole.Assistant)
        {
            merged.RemoveAt(merged.Count - 1);
        }

        var recent = merged.Skip(Math.Max(0, merged.Count - maxMessages)).SkipWhile(m => m.Role == ChatRole.Assistant);
        return [.. recent.Select(m => new ChatMessage(m.Role, m.Text))];
    }

    private static string TextOf(string contentJson)
    {
        using var document = JsonDocument.Parse(contentJson);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return "";
        }

        var texts = document.RootElement.EnumerateArray()
            .Where(block => block.TryGetProperty("type", out var type) && type.GetString() == "text")
            .Select(block => block.TryGetProperty("text", out var text) ? text.GetString() : null)
            .Where(text => !string.IsNullOrWhiteSpace(text));
        return string.Join("\n\n", texts).Trim();
    }
}

public static class ClaudeFailure
{
    /// <summary>
    /// True when the local model may answer instead of Claude: the service is unreachable, overloaded or erroring, or timed out.
    /// False when the user cancelled the request, and for our own bugs: a fallback would hide them.
    /// </summary>
    public static bool ShouldFallBack(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception is AnthropicException or HttpRequestException or TimeoutException or TaskCanceledException;
}

/// <summary>Answers a chat turn with the local model, without tools, when Claude is unavailable.</summary>
public sealed class LocalChatFallback(IChatClient chat, IOptions<LocalModelOptions> options)
{
    public const string ReplyPrefix = "[Reply from the local model, without tools] ";

    public const string SystemPrompt = """
        You are Twin, the personal assistant of a single user. Your main model is unreachable right now, so you are running
        on a small local model WITHOUT tools: you cannot read mail or calendar, send anything, save or search memory, or know
        the current time. Answer only from the conversation, briefly and in the user's language. If the request needs a tool,
        say you cannot do it right now and that you will be able to when the main model is back. Never pretend an action was done.
        """;

    public string Model => options.Value.Model;

    public int MaxHistoryMessages => options.Value.MaxHistoryMessages;

    public int TurnTimeoutSeconds => options.Value.TurnTimeoutSeconds;

    /// <summary>One-shot completion for background tasks (fact extraction): a system prompt and one user message.</summary>
    public async Task<string> GenerateAsync(string system, string user, int maxTokens, CancellationToken cancellationToken)
    {
        var response = await chat.GetResponseAsync(
            [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, user)],
            new ChatOptions { MaxOutputTokens = maxTokens, Temperature = 0f },
            cancellationToken);
        return response.Text;
    }

    /// <returns>The reply, already starting with <see cref="ReplyPrefix"/>.</returns>
    public async Task<string> ReplyAsync(IReadOnlyList<ChatMessage> history, CancellationToken cancellationToken)
    {
        if (history.Count == 0 || history[^1].Role != ChatRole.User)
        {
            throw new InvalidOperationException("The local model needs a user message to answer.");
        }

        List<ChatMessage> messages = [new(ChatRole.System, SystemPrompt), .. history];
        var response = await chat.GetResponseAsync(messages, new ChatOptions { MaxOutputTokens = 1000 }, cancellationToken);
        var text = response.Text.Trim();
        return ReplyPrefix + (text.Length > 0 ? text : "I could not produce an answer.");
    }
}
