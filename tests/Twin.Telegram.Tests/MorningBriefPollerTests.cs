using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot;

namespace Twin.Telegram.Tests;

public class MorningBriefPollerTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 30, 8, 0, 0, TimeSpan.FromHours(1));

        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    /// <summary>Stands for the Brain and for Telegram.</summary>
    private sealed class FakeServers : HttpMessageHandler
    {
        public bool ModelDown { get; set; }
        public int Asked { get; private set; }
        public List<string> Sent { get; } = [];
        public string? SentAt { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            switch (path)
            {
                case "/api/settings/morning-brief" when request.Method == HttpMethod.Put:
                    SentAt = JsonDocument.Parse(body).RootElement.GetProperty("sentAt").GetString();
                    return Json("{}");
                case "/api/settings/morning-brief":
                    return Json(JsonSerializer.Serialize(new { sentAt = SentAt }));
                case "/api/settings/language":
                    return Json("""{"language":"en"}""");
                case "/api/chat":
                    Asked++;
                    return ModelDown
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        : Json("""{"conversationId":"01a2c715-dfe7-77a9-935d-6225df08b00f","reply":"Your day","pendingActions":[]}""");
                case var p when p.EndsWith("/sendMessage", StringComparison.OrdinalIgnoreCase):
                    Sent.Add(body);
                    return Json("""{"ok":true,"result":{"message_id":1,"date":0,"chat":{"id":1,"type":"private"}}}""");
                case var p when p.EndsWith("/sendChatAction", StringComparison.OrdinalIgnoreCase):
                    return Json("""{"ok":true,"result":true}""");
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private readonly Clock _clock = new();
    private readonly FakeServers _servers = new();

    private MorningBriefPoller Poller()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new BrainClient(new HttpClient(_servers, disposeHandler: false) { BaseAddress = new Uri("http://brain") }));
        var scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var options = Options.Create(new TelegramOptions { AllowedChatIds = "1" });
        var client = new TelegramBotClient("1:invented", new HttpClient(_servers, disposeHandler: false));
        var bot = new TelegramBotService(client, scopes, options, Options.Create(new VoiceOptions()), new WhisperSpeechToText(Options.Create(new VoiceOptions())), _clock, NullLogger<TelegramBotService>.Instance);
        return new MorningBriefPoller(scopes, bot, options, _clock, NullLogger<MorningBriefPoller>.Instance);
    }

    [Fact]
    public async Task A_missed_brief_is_sent_once_even_after_a_restart()
    {
        var poller = Poller();
        await poller.RunOnceAsync(CancellationToken.None);
        await poller.RunOnceAsync(CancellationToken.None);
        await Poller().RunOnceAsync(CancellationToken.None);

        Assert.Contains("Your day", Assert.Single(_servers.Sent));
        Assert.Equal(1, _servers.Asked);
    }

    [Fact]
    public async Task A_model_that_does_not_answer_is_asked_again_ten_minutes_later()
    {
        _servers.ModelDown = true;
        var poller = Poller();
        await poller.RunOnceAsync(CancellationToken.None);
        _clock.Now += TimeSpan.FromMinutes(1);
        await poller.RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, _servers.Asked);
        Assert.Null(_servers.SentAt);

        _servers.ModelDown = false;
        _clock.Now += TimeSpan.FromMinutes(9);
        await poller.RunOnceAsync(CancellationToken.None);

        Assert.Single(_servers.Sent);
    }

    [Fact]
    public async Task A_brief_given_up_for_the_day_is_told_once()
    {
        _servers.ModelDown = true;
        var poller = Poller();
        await poller.RunOnceAsync(CancellationToken.None);
        Assert.Empty(_servers.Sent);

        _clock.Now = new(2026, 12, 30, 11, 31, 0, TimeSpan.FromHours(1));
        await poller.RunOnceAsync(CancellationToken.None);
        _clock.Now += TimeSpan.FromMinutes(20);
        await poller.RunOnceAsync(CancellationToken.None);

        Assert.Contains("/brief", Assert.Single(_servers.Sent));
    }

    [Fact]
    public async Task Nothing_is_told_when_the_user_got_the_brief_in_the_meantime_or_Twin_was_off()
    {
        _servers.ModelDown = true;
        var poller = Poller();
        await poller.RunOnceAsync(CancellationToken.None);
        _servers.SentAt = "2026-12-30T10:00:00+00:00"; // asked for with /brief

        _clock.Now = new(2026, 12, 30, 11, 31, 0, TimeSpan.FromHours(1));
        await poller.RunOnceAsync(CancellationToken.None);
        await Poller().RunOnceAsync(CancellationToken.None); // started after the window

        Assert.Empty(_servers.Sent);
    }
}
