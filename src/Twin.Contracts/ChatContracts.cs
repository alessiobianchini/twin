namespace Twin.Contracts;

/// <param name="ConversationId">Null to start a new conversation.</param>
/// <param name="Channel">Channel name, e.g. "cli", "telegram".</param>
/// <param name="Image">A JPEG, PNG or WebP picture sent with the message (base64 in JSON). It is shown to the model and never stored.</param>
public sealed record ChatRequest(Guid? ConversationId, string Message, string Channel, byte[]? Image = null);

/// <param name="Summary">What the action will do in words (e.g. the memory it forgets), for the confirmation card.</param>
public sealed record PendingActionDto(Guid Id, string Tool, string InputJson, string? Summary = null);

public sealed record ChatResponse(Guid ConversationId, string Reply, IReadOnlyList<PendingActionDto> PendingActions);

public static class TwinHeaders
{
    public const string ApiKey = "X-Twin-Key";
}
