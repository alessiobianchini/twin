namespace Twin.Contracts;

/// <summary>What a shared key must look like. A short or guessable key is as good as none once the API is reachable.</summary>
public static class ApiKeyRules
{
    public const int MinLength = 24;

    public const string Message = "The API key must be at least 24 characters long: generate a random one (for example 32 random bytes in base64).";

    public static bool IsStrong(string? key) => key is not null && key.Trim().Length >= MinLength;
}

public static class VoiceLimits
{
    public const int MaxSeconds = 300;

    /// <summary>Far more than five minutes of speech take.</summary>
    public const int MaxBytes = 10_000_000;
}

/// <param name="MaxSeconds">The longest recording that is written down.</param>
public sealed record VoiceStatus(bool Enabled, int MaxSeconds);

/// <param name="Text">Empty when no words were heard.</param>
public sealed record VoiceText(string Text);

public static class ChatLimits
{
    /// <summary>Characters in one message: every one is sent to the model, so this is also a cost limit.</summary>
    public const int MaxMessageLength = 20_000;

    /// <summary>Bytes in one picture: enough for a photo of a page, and within what Claude accepts.</summary>
    public const int MaxImageBytes = 3_000_000;

    /// <summary>Null when the request is acceptable, otherwise what is wrong.</summary>
    public static string? Validate(ChatRequest request) =>
        string.IsNullOrWhiteSpace(request.Message) && request.Image is null ? "Message is required." :
        request.Message.Length > MaxMessageLength ? $"Message is too long: at most {MaxMessageLength} characters." :
        request.Image is { Length: > MaxImageBytes } ? $"The picture is too large: at most {MaxImageBytes / 1_000_000} MB." :
        request.Image is { } image && ImageType(image) is null ? "The picture must be a JPEG, PNG or WebP file." :
        null;

    /// <summary>The media type by the first bytes, whatever the sender calls it; null when it is not a picture the models read.</summary>
    public static string? ImageType(ReadOnlySpan<byte> image) =>
        image.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg" :
        image.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png" :
        image.Length >= 12 && image.StartsWith("RIFF"u8) && image[8..].StartsWith("WEBP"u8) ? "image/webp" :
        null;
}
