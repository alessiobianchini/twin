using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Twin.Contracts;

namespace Twin.Brain.Voice;

public sealed class VoiceOptions
{
    public const string Section = "Voice";

    /// <summary>Path of whisper-cli (whisper.cpp). Empty: voice messages are refused (the default).</summary>
    public string WhisperPath { get; set; } = "";

    /// <summary>Path of a Whisper model in ggml format.</summary>
    public string ModelPath { get; set; } = "";

    /// <summary>FFmpeg, which turns a recording into the WAV that whisper.cpp reads.</summary>
    public string FfmpegPath { get; set; } = "ffmpeg";

    /// <summary>The language spoken, for example "it", or "auto" (slower). Empty: the language of the bot or of the desktop app.</summary>
    public string Language { get; set; } = "";

    public int TimeoutSeconds { get; set; } = 240;

    public bool Enabled => !string.IsNullOrWhiteSpace(WhisperPath) && !string.IsNullOrWhiteSpace(ModelPath);

    /// <summary>The language of the settings, else the one asked for if Twin speaks it, else "auto". What a request says never reaches the command line.</summary>
    public string LanguageFor(string? asked) => !string.IsNullOrWhiteSpace(Language) ? Language : asked switch
    {
        "en" => "en",
        "it" => "it",
        "es" => "es",
        "fr" => "fr",
        "de" => "de",
        _ => "auto",
    };
}

public interface ISpeechToText
{
    /// <param name="audio">A recording: Ogg (Telegram, Firefox), WebM (Chrome, Edge) or MP4 (Safari).</param>
    /// <param name="language">Two letters, or "auto".</param>
    /// <returns>What was said; empty when no words were heard.</returns>
    /// <exception cref="IOException">The audio could not be read.</exception>
    Task<string> TranscribeAsync(byte[] audio, string language, CancellationToken cancellationToken);
}

/// <summary>Runs FFmpeg and whisper.cpp on this machine. Audio and text go through pipes, so neither is written to disk.</summary>
public sealed partial class WhisperSpeechToText(IOptions<VoiceOptions> options) : ISpeechToText
{
    private readonly SemaphoreSlim _one = new(1); // it takes the whole processor: the next one waits

    public async Task<string> TranscribeAsync(byte[] audio, string language, CancellationToken cancellationToken)
    {
        var format = FormatOf(audio) ?? throw new IOException("This is not a recording Twin can read (Ogg, WebM or MP4).");
        await _one.WaitAsync(cancellationToken);
        try
        {
            return await TranscribeAsync(audio, format, language, cancellationToken);
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>FFmpeg's name of the format, by the first bytes. FFmpeg never guesses: some formats it knows are lists of other files to open.</summary>
    public static string? FormatOf(ReadOnlySpan<byte> audio) =>
        audio.StartsWith("OggS"u8) ? "ogg" :
        audio.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]) ? "matroska" :
        audio.Length > 8 && audio[4..].StartsWith("ftyp"u8) ? "mov" :
        null;

    private async Task<string> TranscribeAsync(byte[] audio, string format, string language, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));

        var wav = await RunAsync(settings.FfmpegPath,
            ["-hide_banner", "-loglevel", "error", "-f", format, "-i", "pipe:0", "-t", $"{VoiceLimits.MaxSeconds}", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", "-f", "wav", "pipe:1"], audio, limit.Token);
        // Not "-sns" (no sound notes): with it, silence comes out as an invented word instead of a note that Clean drops.
        var text = await RunAsync(settings.WhisperPath,
            ["-m", settings.ModelPath, "-l", language, "-f", "-", "-otxt", "-of", "-", "-nt", "-np"], wav, limit.Token);
        return Clean(Encoding.UTF8.GetString(text));
    }

    /// <summary>One paragraph, without the notes Whisper writes for sounds, such as "[Music]" on a line of its own. A single letter is what it makes of noise: no words.</summary>
    public static string Clean(string output)
    {
        var text = string.Join(' ', output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(line => !SoundNote().IsMatch(line)));
        return text.Count(char.IsLetterOrDigit) < 2 ? "" : text;
    }

    [GeneratedRegex(@"^(\[[^\]]*\]|\([^)]*\)|\*[^*]*\*)$")]
    private static partial Regex SoundNote();

    private static async Task<byte[]> RunAsync(string path, string[] arguments, byte[] input, CancellationToken cancellationToken)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var start = new ProcessStartInfo(path, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"{name} could not be started: check the Voice settings.", ex);
        }

        using (process)
        {
            try
            {
                using var result = new MemoryStream();
                var output = process.StandardOutput.BaseStream.CopyToAsync(result, cancellationToken);
                var errors = process.StandardError.ReadToEndAsync(cancellationToken); // read as well, so a full pipe never stalls it
                try
                {
                    await process.StandardInput.BaseStream.WriteAsync(input, cancellationToken);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // It stopped before reading everything: the exit code below tells.
                }

                await output;
                var reason = await errors;
                await process.WaitForExitAsync(cancellationToken);
                return process.ExitCode == 0 ? result.ToArray() : throw new IOException($"{name} could not read the voice message: {reason.Trim()}");
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
    }
}
