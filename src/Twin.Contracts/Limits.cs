namespace Twin.Contracts;

/// <summary>What a shared key must look like. A short or guessable key is as good as none once the API is reachable.</summary>
public static class ApiKeyRules
{
    public const int MinLength = 24;

    public const string Message = "The API key must be at least 24 characters long: generate a random one (for example 32 random bytes in base64).";

    public static bool IsStrong(string? key) => key is not null && key.Trim().Length >= MinLength;
}

public static class ChatLimits
{
    /// <summary>Characters in one message: every one is sent to the model, so this is also a cost limit.</summary>
    public const int MaxMessageLength = 20_000;

    /// <summary>Null when the request is acceptable, otherwise what is wrong.</summary>
    public static string? Validate(ChatRequest request) =>
        string.IsNullOrWhiteSpace(request.Message) ? "Message is required." :
        request.Message.Length > MaxMessageLength ? $"Message is too long: at most {MaxMessageLength} characters." :
        null;
}
