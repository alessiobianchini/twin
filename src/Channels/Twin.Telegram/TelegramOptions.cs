namespace Twin.Telegram;

public sealed class TelegramOptions
{
    public const string Section = "Telegram";

    /// <summary>Token from @BotFather. Secret.</summary>
    public string BotToken { get; set; } = "";

    /// <summary>Comma-separated chat ids allowed to talk to Twin. Empty: every message is ignored (and its chat id logged).</summary>
    public string AllowedChatIds { get; set; } = "";

    /// <summary>Same value as the Brain's Twin:ApiKey. Secret.</summary>
    public string BrainApiKey { get; set; } = "";

    /// <summary>Language of the bot's fixed messages and of the morning brief: "en" (default), "it", "es", "fr" or "de".</summary>
    public string Language { get; set; } = "en";

    public MorningBriefOptions MorningBrief { get; set; } = new();
}
