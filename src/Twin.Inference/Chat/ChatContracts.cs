using System.Text.Json;

namespace Twin.Inference.Chat;

public sealed record ChatMessage(string Role, string Content);

public sealed record ChatRequest(IReadOnlyList<ChatMessage> Messages, int MaxTokens, float? Temperature);

public sealed record ChatResult(string Text, string FinishReason, int PromptTokens, int CompletionTokens);

/// <summary>Subset of the OpenAI chat completions request that a small local model can honor.</summary>
public static class ChatRequestReader
{
    public static bool TryRead(JsonElement body, int maxTokensCap, out ChatRequest request, out string error)
    {
        request = new ChatRequest([], maxTokensCap, null);
        error = "";

        if (body.ValueKind != JsonValueKind.Object)
        {
            error = "The body must be a JSON object.";
            return false;
        }

        // The agent loop with tools stays on Claude (ADR-0002): the local model only answers in text.
        foreach (var unsupported in new[] { "tools", "functions", "tool_choice", "function_call" })
        {
            if (body.TryGetProperty(unsupported, out var value) && value.ValueKind != JsonValueKind.Null)
            {
                error = $"{unsupported} is not supported.";
                return false;
            }
        }

        if (body.TryGetProperty("stream", out var stream) && stream.ValueKind == JsonValueKind.True)
        {
            error = "stream is not supported.";
            return false;
        }

        if (!body.TryGetProperty("messages", out var messagesElement) || messagesElement.ValueKind != JsonValueKind.Array ||
            messagesElement.GetArrayLength() == 0)
        {
            error = "messages must be a non-empty array.";
            return false;
        }

        var messages = new List<ChatMessage>();
        foreach (var message in messagesElement.EnumerateArray())
        {
            if (message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String ||
                role.GetString() is not ("system" or "user" or "assistant"))
            {
                error = "Each message needs a role of system, user or assistant.";
                return false;
            }

            if (!TryReadContent(message, out var content))
            {
                error = "Each message needs content as a string or an array of text parts.";
                return false;
            }

            messages.Add(new ChatMessage(role.GetString()!, content));
        }

        var maxTokens = maxTokensCap;
        foreach (var name in new[] { "max_completion_tokens", "max_tokens" })
        {
            if (!body.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var requested) || requested < 1)
            {
                error = $"{name} must be a positive integer.";
                return false;
            }

            maxTokens = Math.Min(requested, maxTokensCap);
            break;
        }

        float? temperature = null;
        if (body.TryGetProperty("temperature", out var t) && t.ValueKind != JsonValueKind.Null)
        {
            if (t.ValueKind != JsonValueKind.Number || t.GetDouble() is < 0 or > 2)
            {
                error = "temperature must be a number between 0 and 2.";
                return false;
            }

            temperature = (float)t.GetDouble();
        }

        request = new ChatRequest(messages, maxTokens, temperature);
        return true;
    }

    private static bool TryReadContent(JsonElement message, out string content)
    {
        content = "";
        if (!message.TryGetProperty("content", out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            content = element.GetString()!;
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var parts = new List<string>();
        foreach (var part in element.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object ||
                !part.TryGetProperty("type", out var type) || type.GetString() != "text" ||
                !part.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            parts.Add(text.GetString()!);
        }

        content = string.Join('\n', parts);
        return true;
    }
}

public static class ChatResponseWriter
{
    public static object Write(string model, ChatResult result, string id, long created) => new
    {
        id,
        @object = "chat.completion",
        created,
        model,
        choices = new[]
        {
            new
            {
                index = 0,
                message = new { role = "assistant", content = result.Text },
                finish_reason = result.FinishReason,
            },
        },
        usage = new
        {
            prompt_tokens = result.PromptTokens,
            completion_tokens = result.CompletionTokens,
            total_tokens = result.PromptTokens + result.CompletionTokens,
        },
    };
}
