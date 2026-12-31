using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Twin.E2E.Tests;

/// <summary>
/// An OpenAI-compatible server that answers every chat with the same sentence and every embedding with the same vector, so
/// the UI can be tested end to end without a real model.
/// </summary>
public sealed class StubModelServer : IAsyncDisposable
{
    public const string Reply = "Hello from the stub model.";

    private readonly WebApplication _app;

    /// <summary>The last chat request that had a picture, as JSON.</summary>
    public string LastChatWithPicture { get; private set; } = "";

    public int Port { get; }

    public StubModelServer()
    {
        Port = FreePort.Get();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{Port}");
        builder.Logging.ClearProviders();
        _app = builder.Build();

        _app.MapPost("/v1/chat/completions", async (HttpContext http) =>
        {
            using var body = await JsonDocument.ParseAsync(http.Request.Body);
            if (body.RootElement.GetRawText() is var json && json.Contains("image_url", StringComparison.Ordinal))
            {
                LastChatWithPicture = json;
            }

            var stream = body.RootElement.TryGetProperty("stream", out var s) && s.ValueKind == JsonValueKind.True;
            if (!stream)
            {
                return Results.Json(new
                {
                    id = "stub", @object = "chat.completion", created = 1, model = "stub",
                    choices = new[] { new { index = 0, message = new { role = "assistant", content = Reply }, finish_reason = "stop" } },
                    usage = new { prompt_tokens = 1, completion_tokens = 1, total_tokens = 2 },
                });
            }

            http.Response.ContentType = "text/event-stream";
            async Task Send(object chunk) => await http.Response.WriteAsync("data: " + JsonSerializer.Serialize(chunk) + "\n\n");
            await Send(new { id = "stub", @object = "chat.completion.chunk", created = 1, model = "stub", choices = new[] { new { index = 0, delta = new { role = "assistant", content = Reply }, finish_reason = (string?)null } } });
            await Send(new { id = "stub", @object = "chat.completion.chunk", created = 1, model = "stub", choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } } });
            await http.Response.WriteAsync("data: [DONE]\n\n");
            return Results.Empty;
        });

        _app.MapPost("/v1/embeddings", async (HttpContext http) =>
        {
            using var body = await JsonDocument.ParseAsync(http.Request.Body);
            var input = body.RootElement.GetProperty("input");
            var count = input.ValueKind == JsonValueKind.Array ? input.GetArrayLength() : 1;
            var vector = new[] { 0.1f, 0.2f, 0.3f, 0.4f };
            return Results.Json(new
            {
                @object = "list", model = "stub",
                data = Enumerable.Range(0, count).Select(i => new { @object = "embedding", index = i, embedding = vector }),
                usage = new { prompt_tokens = 1, total_tokens = 1 },
            });
        });
    }

    public Task StartAsync() => _app.StartAsync();

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
