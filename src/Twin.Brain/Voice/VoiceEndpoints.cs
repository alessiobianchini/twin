using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Twin.Contracts;

namespace Twin.Brain.Voice;

public static class VoiceEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var voice = api.MapGroup("/voice");

        voice.MapGet("/", (IOptions<VoiceOptions> options) => Results.Ok(new VoiceStatus(options.Value.Enabled, VoiceLimits.MaxSeconds)));

        // The raw bytes of a recording; the language spoken comes in the query (?language=it).
        voice.MapPost("/", async (string? language, HttpRequest request, ISpeechToText speech, IOptions<VoiceOptions> options, CancellationToken ct) =>
        {
            if (!options.Value.Enabled)
            {
                return Results.Problem("Voice messages are not set up: set Voice:WhisperPath and Voice:ModelPath.", statusCode: StatusCodes.Status409Conflict);
            }

            using var audio = new MemoryStream();
            await request.Body.CopyToAsync(audio, ct);
            try
            {
                return Results.Ok(new VoiceText(await speech.TranscribeAsync(audio.ToArray(), options.Value.LanguageFor(language), ct)));
            }
            catch (IOException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["audio"] = [ex.Message] });
            }
        }).WithMetadata(new RequestSizeLimitAttribute(VoiceLimits.MaxBytes));
    }
}
