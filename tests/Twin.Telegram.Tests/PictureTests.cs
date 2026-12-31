using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Twin.Telegram.Tests;

public class PictureTests
{
    private static PhotoSize Size(string id, int side, long bytes) => new() { FileId = id, FileUniqueId = id, Width = side, Height = side, FileSize = bytes };

    [Fact]
    public void The_largest_size_within_the_limit_is_used()
    {
        Assert.Equal("m", TelegramPicture.FileId(new Message { Photo = [Size("s", 90, 2_000), Size("m", 800, 90_000), Size("l", 5000, 9_000_000)] }));
        Assert.Null(TelegramPicture.FileId(new Message { Photo = [Size("l", 5000, 9_000_000)] }));
    }

    [Theory]
    [InlineData("image/png", 1000, true, "f")]
    [InlineData("image/png", 9_000_000, true, null)]
    [InlineData("application/pdf", 1000, false, null)]
    [InlineData("image/heic", 1000, false, null)]
    public void A_picture_sent_as_a_file_is_a_picture_too(string mime, long bytes, bool isPicture, string? fileId)
    {
        var message = new Message { Document = new Document { FileId = "f", FileUniqueId = "f", MimeType = mime, FileSize = bytes } };

        Assert.Equal(isPicture, TelegramPicture.IsPicture(message));
        Assert.Equal(fileId, TelegramPicture.FileId(message));
    }

    /// <summary>Stands for Telegram, with one photo waiting, and for the Brain.</summary>
    private sealed class FakeServers : HttpMessageHandler
    {
        private int _updates;

        public TaskCompletionSource<JsonElement> Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            switch (path)
            {
                case "/api/chat/stream":
                    Asked.TrySetResult(JsonDocument.Parse(body).RootElement.Clone());
                    return Text("event: done\ndata: {\"conversationId\":\"01a2c715-dfe7-77a9-935d-6225df08b00f\",\"reply\":\"An invoice\",\"pendingActions\":[]}\n\n", "text/event-stream");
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
                        return Text("""{"ok":true,"result":[{"update_id":5,"message":{"message_id":7,"date":0,"chat":{"id":1,"type":"private"},"caption":" What is it? ","photo":[{"file_id":"p","file_unique_id":"p","width":9,"height":9,"file_size":3}]}}]}""");
                    }

                    await Task.Delay(50, cancellationToken);
                    return Text("""{"ok":true,"result":[]}""");
                case var p when p.EndsWith("/getFile", StringComparison.OrdinalIgnoreCase):
                    return Text("""{"ok":true,"result":{"file_id":"p","file_unique_id":"p","file_path":"photos/p.jpg"}}""");
                case var p when p.EndsWith("/sendMessage", StringComparison.OrdinalIgnoreCase):
                    Sent.TrySetResult(body);
                    return Text("""{"ok":true,"result":{"message_id":1,"date":0,"chat":{"id":1,"type":"private"}}}""");
                case var p when p.StartsWith("/bot", StringComparison.Ordinal):
                    return Text("""{"ok":true,"result":true}""");
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        private static HttpResponseMessage Text(string text, string type = "application/json") => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, type) };
    }

    [Fact]
    public async Task A_photo_reaches_Twin_with_its_caption_and_the_answer_comes_back()
    {
        var servers = new FakeServers();
        var services = new ServiceCollection();
        services.AddScoped(_ => new BrainClient(new HttpClient(servers, disposeHandler: false) { BaseAddress = new Uri("http://brain") }));
        var bot = new TelegramBotService(new TelegramBotClient("1:invented", new HttpClient(servers, disposeHandler: false)),
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), Options.Create(new TelegramOptions { AllowedChatIds = "1" }),
            TimeProvider.System, NullLogger<TelegramBotService>.Instance);

        await bot.StartAsync(CancellationToken.None);
        try
        {
            var asked = await servers.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("What is it?", asked.GetProperty("message").GetString());
            Assert.Equal([1, 2, 3], asked.GetProperty("image").GetBytesFromBase64());
            Assert.Contains("An invoice", await servers.Sent.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        finally
        {
            await bot.StopAsync(CancellationToken.None);
        }
    }
}
