using Telegram.Bot.Types;
using Twin.Contracts;

namespace Twin.Telegram;

/// <summary>Which picture of a message goes to Twin. Telegram makes several sizes of a photo; a picture sent as a file comes as it is.</summary>
public static class TelegramPicture
{
    public static bool IsPicture(Message message) => message.Photo is { Length: > 0 } || IsPicture(message.Document);

    /// <summary>The largest one Twin accepts; null when even the smallest is too large.</summary>
    public static string? FileId(Message message) =>
        message.Photo is { Length: > 0 } sizes
            ? sizes.Where(p => p.FileSize is null or <= ChatLimits.MaxImageBytes).MaxBy(p => p.Width * p.Height)?.FileId
            : message.Document is { FileSize: null or <= ChatLimits.MaxImageBytes } file && IsPicture(file) ? file.FileId : null;

    private static bool IsPicture(Document? file) => file?.MimeType is "image/jpeg" or "image/png" or "image/webp";
}
