namespace Twin.Brain;

/// <summary>Which model runs the conversation.</summary>
public enum ChatProvider
{
    /// <summary>Claude (default). A local model, when configured, only answers without tools if Claude is unreachable.</summary>
    Claude,

    /// <summary>The local model of Twin:LocalModel runs every turn, tools included. Needs no Claude credentials.</summary>
    Local,
}

public sealed class TwinOptions
{
    public const string Section = "Twin";

    /// <summary>Shared key the channels send in the X-Twin-Key header. Set it as a secret, never in appsettings.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>
    /// The key being replaced, accepted next to <see cref="ApiKey"/> while every client is moved to the new one.
    /// Empty when no rotation is under way.
    /// </summary>
    public string PreviousApiKey { get; set; } = "";

    /// <summary>
    /// Optional key for Telegram, the CLI and scripts, so the key a person types is not the one stored in a service.
    /// It opens the API like a device token does (it cannot create sessions). Set it as a secret, never in appsettings.
    /// </summary>
    public string ServiceKey { get; set; } = "";

    public ChatProvider Provider { get; set; } = ChatProvider.Claude;

    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>low | medium | high | xhigh | max (ADR-0001: low for voice/chat, high for dev work).</summary>
    public string Effort { get; set; } = "low";

    public int MaxTokens { get; set; } = 16000;

    /// <summary>Upper bound of model calls in one turn, to stop runaway tool loops.</summary>
    public int MaxIterations { get; set; } = 10;

    /// <summary>Characters of the profile lines sent to Claude at most (ADR-0004, decision 21). Over it, examples and voice lines go first.</summary>
    public int PersonaMaxChars { get; set; } = 3000;

    public string TimeZone { get; set; } = "Europe/Rome";
}

public static class TwinOptionsRules
{
    /// <summary>Null when the service key is acceptable (it is optional), otherwise what is wrong.</summary>
    public static string? ServiceKeyProblem(TwinOptions options) =>
        string.IsNullOrEmpty(options.ServiceKey) ? null :
        !Twin.Contracts.ApiKeyRules.IsStrong(options.ServiceKey) ? "Twin:ServiceKey: " + Twin.Contracts.ApiKeyRules.Message :
        string.Equals(options.ServiceKey, options.ApiKey, StringComparison.Ordinal) ? "Twin:ServiceKey must differ from Twin:ApiKey." :
        null;
}
