using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot;

namespace Twin.Telegram.Tests;

/// <summary>Stands for Telegram, with one message waiting, and for the Brain.</summary>
/// <param name="said">What the Brain hears in a voice message; null: it is not set up for voice.</param>
internal sealed class FakeServers(string message, string? said = null) : HttpMessageHandler
{
    private int _updates;

    public TaskCompletionSource<JsonElement> Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>The query of the voice request and the audio in it.</summary>
    public (string Query, byte[] Audio)? Heard { get; private set; }

    private readonly Channel<string> _sent = Channel.CreateUnbounded<string>();

    /// <summary>The next text the bot sends to the chat.</summary>
    public async Task<string> NextSentAsync() => await _sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));

    public TelegramBotService NewBot()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new BrainClient(new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("http://brain") }));
        return new TelegramBotService(new TelegramBotClient("1:invented", new HttpClient(this, disposeHandler: false)),
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), Options.Create(new TelegramOptions { AllowedChatIds = "1" }),
            TimeProvider.System, NullLogger<TelegramBotService>.Instance);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        switch (path)
        {
            case "/api/chat/stream":
                Asked.TrySetResult(JsonDocument.Parse(body).RootElement.Clone());
                return Text("event: done\ndata: {\"conversationId\":\"01a2c715-dfe7-77a9-935d-6225df08b00f\",\"reply\":\"An invoice\",\"pendingActions\":[]}\n\n", "text/event-stream");
            case "/api/voice":
                Heard = (request.RequestUri.Query, await request.Content!.ReadAsByteArrayAsync(cancellationToken));
                return said is null ? new(HttpStatusCode.Conflict) : Text(JsonSerializer.Serialize(new { text = said }));
            case "/api/settings/language":
                return Text("""{"language":"en"}""");
            case var p when p.StartsWith("/file/", StringComparison.Ordinal):
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            case var p when p.EndsWith("/getMe", StringComparison.OrdinalIgnoreCase):
                return Text("""{"ok":true,"result":{"id":1,"is_bot":true,"first_name":"T","username":"t_bot"}}""");
            case var p when p.EndsWith("/getUpdates", StringComparison.OrdinalIgnoreCase):
                // The first call only skips what was waiting before the start.
                if (Interlocked.Increment(ref _updates) == 2)
                {
                    return Text($$"""{"ok":true,"result":[{"update_id":5,"message":{{message}}}]}""");
                }

                await Task.Delay(50, cancellationToken);
                return Text("""{"ok":true,"result":[]}""");
            case var p when p.EndsWith("/getFile", StringComparison.OrdinalIgnoreCase):
                return Text("""{"ok":true,"result":{"file_id":"p","file_unique_id":"p","file_path":"photos/p.jpg"}}""");
            case var p when p.EndsWith("/sendMessage", StringComparison.OrdinalIgnoreCase):
                _sent.Writer.TryWrite(JsonDocument.Parse(body).RootElement.GetProperty("text").GetString()!);
                return Text("""{"ok":true,"result":{"message_id":1,"date":0,"chat":{"id":1,"type":"private"}}}""");
            case var p when p.StartsWith("/bot", StringComparison.Ordinal):
                return Text("""{"ok":true,"result":true}""");
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static HttpResponseMessage Text(string text, string type = "application/json") => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, type) };
}
