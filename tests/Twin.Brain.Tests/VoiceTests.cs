using Microsoft.Extensions.Options;
using Twin.Brain.Voice;

namespace Twin.Brain.Tests;

public class VoiceTests
{
    private static WhisperSpeechToText Speech(VoiceOptions options) => new(Options.Create(options));

    [Fact]
    public void Notes_about_sounds_are_not_words()
    {
        Assert.Equal("Hello Twin. See you (maybe) tonight.", WhisperSpeechToText.Clean(" Hello Twin.\r\n See you (maybe) tonight.\n [Music]\n(applause)\n"));
        Assert.Equal("", WhisperSpeechToText.Clean("[BLANK_AUDIO]\n"));
        Assert.Equal("", WhisperSpeechToText.Clean(" e.\n"));
        Assert.Equal("Sì", WhisperSpeechToText.Clean(" Sì\n"));
    }

    [Theory]
    [InlineData("OggS....", "ogg")]
    [InlineData("\u001aE\u00df\u00a3....", "matroska")]
    [InlineData("\0\0\0 ftypiso5", "mov")]
    [InlineData("#EXTM3U\nfile:///etc/passwd", null)]
    [InlineData("ffconcat version 1.0", null)]
    [InlineData("", null)]
    public void Only_recordings_reach_ffmpeg(string start, string? format) =>
        Assert.Equal(format, WhisperSpeechToText.FormatOf(System.Text.Encoding.Latin1.GetBytes(start)));

    [Fact]
    public async Task What_is_not_a_recording_or_cannot_run_is_an_error()
    {
        var speech = Speech(new VoiceOptions { FfmpegPath = "no-such-ffmpeg", WhisperPath = "x", ModelPath = "x" });

        Assert.Contains("not a recording", (await Assert.ThrowsAsync<IOException>(() => speech.TranscribeAsync("text"u8.ToArray(), "en", default))).Message);
        Assert.Contains("Voice settings", (await Assert.ThrowsAsync<IOException>(() => speech.TranscribeAsync("OggS"u8.ToArray(), "en", default))).Message);
    }

    [Theory]
    [InlineData("", "it", "it")]
    [InlineData("", null, "auto")]
    [InlineData("", "--help", "auto")]
    [InlineData("", "zz", "auto")]
    [InlineData("de", "it", "de")]
    public void The_language_of_the_settings_wins(string setting, string? asked, string used) =>
        Assert.Equal(used, new VoiceOptions { Language = setting }.LanguageFor(asked));
}
