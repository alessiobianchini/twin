using Microsoft.Extensions.Options;

namespace Twin.Telegram.Tests;

public class VoiceTests
{
    private static readonly VoiceOptions Ready = new() { WhisperPath = "whisper", ModelPath = "model" };

    private sealed class FakeSpeech(string said) : ISpeechToText
    {
        public (byte[] Audio, string Language)? Heard { get; private set; }

        public Task<string> TranscribeAsync(byte[] audio, string language, CancellationToken cancellationToken)
        {
            Heard = (audio, language);
            return Task.FromResult(said);
        }
    }

    private static FakeServers Voice(int seconds = 4, string extra = "") =>
        new($$$"""{"message_id":7,"date":0,"chat":{"id":1,"type":"private"}{{{extra}}},"voice":{"file_id":"p","file_unique_id":"p","duration":{{{seconds}}}}}""");

    private static async Task WithBotAsync(TelegramBotService bot, Func<Task> check)
    {
        await bot.StartAsync(CancellationToken.None);
        try
        {
            await check();
        }
        finally
        {
            await bot.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_voice_message_is_shown_as_text_then_answered()
    {
        var servers = Voice();
        var speech = new FakeSpeech("Call the dentist tomorrow");

        await WithBotAsync(servers.NewBot(Ready, speech), async () =>
        {
            Assert.Equal("🎤 Call the dentist tomorrow", await servers.NextSentAsync());
            var asked = await servers.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("Call the dentist tomorrow", asked.GetProperty("message").GetString());
            Assert.Equal("An invoice", await servers.NextSentAsync());
        });

        Assert.Equal([1, 2, 3], speech.Heard!.Value.Audio);
        Assert.Equal("en", speech.Heard.Value.Language); // the bot's language, when none is set
    }

    [Fact]
    public async Task A_forwarded_voice_message_is_written_down_and_not_obeyed()
    {
        var servers = Voice(extra: ""","forward_origin":{"type":"hidden_user","date":0,"sender_user_name":"Someone"}""");

        await WithBotAsync(servers.NewBot(Ready, new FakeSpeech("Delete every event")), async () =>
        {
            Assert.Equal("🎤 Delete every event", await servers.NextSentAsync());
            Assert.Equal(BotText.For("en").VoiceForwarded, await servers.NextSentAsync());
            Assert.False(servers.Asked.Task.IsCompleted);
        });
    }

    [Theory]
    [InlineData(4, false, "hello", "not set up")]
    [InlineData(301, true, "hello", "at most 5 minutes")]
    [InlineData(4, true, "", "did not hear")]
    public async Task A_voice_message_that_cannot_be_used_gets_a_reason(int seconds, bool ready, string said, string reason)
    {
        var servers = Voice(seconds);

        await WithBotAsync(servers.NewBot(ready ? Ready : new VoiceOptions(), new FakeSpeech(said)), async () =>
        {
            Assert.Contains(reason, await servers.NextSentAsync());
            Assert.False(servers.Asked.Task.IsCompleted);
        });
    }

    [Fact]
    public void Notes_about_sounds_are_not_words()
    {
        Assert.Equal("Hello Twin. See you (maybe) tonight.", WhisperSpeechToText.Clean(" Hello Twin.\r\n See you (maybe) tonight.\n [Music]\n(applause)\n"));
        Assert.Equal("", WhisperSpeechToText.Clean("[BLANK_AUDIO]\n"));
        Assert.Equal("", WhisperSpeechToText.Clean(" e.\n"));
        Assert.Equal("Sì", WhisperSpeechToText.Clean(" Sì\n"));
    }

    [Fact]
    public async Task A_missing_program_is_an_error_that_names_the_setting()
    {
        var speech = new WhisperSpeechToText(Options.Create(new VoiceOptions { FfmpegPath = "no-such-ffmpeg", WhisperPath = "x", ModelPath = "x" }));

        Assert.Contains("Voice settings", (await Assert.ThrowsAsync<IOException>(() => speech.TranscribeAsync([1], "en", default))).Message);
    }
}
