using System.Text.Json;
using System.Text.Json.Nodes;

namespace Twin.Brain.LocalModel;

/// <summary>
/// Adds <c>chat_template_kwargs</c> (for example <c>enable_thinking=false</c>) to the JSON body of chat requests, because the
/// OpenAI client has no field for it and servers such as vLLM read it from the request. A value the caller already set wins.
/// </summary>
public sealed class ChatTemplateKwargsHandler(IReadOnlyDictionary<string, object?> kwargs) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "application/json")
        {
            var original = await request.Content.ReadAsStringAsync(cancellationToken);
            // Reading consumed the body: send it again, changed when it is a JSON object.
            request.Content = new StringContent(TryAdd(original, out var changed) ? changed : original, System.Text.Encoding.UTF8, "application/json");
        }

        return await base.SendAsync(request, cancellationToken);
    }

    private bool TryAdd(string json, out string changed)
    {
        changed = json;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject body)
            {
                return false;
            }

            var template = body["chat_template_kwargs"] as JsonObject ?? new JsonObject();
            foreach (var (key, value) in kwargs)
            {
                template.TryAdd(key, JsonSerializer.SerializeToNode(value));
            }

            body["chat_template_kwargs"] = template;
            changed = body.ToJsonString();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

public static class LocalTurnTimeout
{
    /// <summary>
    /// Runs a local-model turn with a wall-clock budget. When the budget runs out the turn is cancelled and
    /// <paramref name="onTimeout"/> is returned; a cancel by the caller still throws.
    /// </summary>
    public static async Task<T> RunAsync<T>(TimeSpan budget, Func<CancellationToken, Task<T>> turn, T onTimeout, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(budget);
        try
        {
            return await turn(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            return onTimeout;
        }
    }
}
