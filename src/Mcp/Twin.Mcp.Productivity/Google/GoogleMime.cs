using System.Text;
using System.Text.RegularExpressions;
using Google.Apis.Gmail.v1.Data;

namespace Twin.Mcp.Productivity.Google;

/// <summary>Builds and reads the RFC 2822 messages that the Gmail API exchanges as base64url.</summary>
public static partial class GoogleMime
{
    /// <summary>Plain-text UTF-8 message, base64url-encoded for <c>Message.Raw</c>.</summary>
    /// <param name="inReplyTo">Ids of the email being answered, from <see cref="MessageIds"/>.</param>
    /// <param name="references">Ids of the emails before it.</param>
    /// <exception cref="ArgumentException">The recipient contains a line break (header injection).</exception>
    public static string BuildRawMessage(string? to, string subject, string body, IReadOnlyList<string>? inReplyTo = null, IReadOnlyList<string>? references = null)
    {
        if (to is not null && (to.Contains('\r') || to.Contains('\n')))
        {
            throw new ArgumentException("The recipient must not contain line breaks.", nameof(to));
        }

        // The subject is encoded as an RFC 2047 word, so line breaks in it cannot add headers.
        var mime = new StringBuilder()
            .Append(string.IsNullOrWhiteSpace(to) ? "" : $"To: {to}\r\n")
            .Append("Subject: =?UTF-8?B?").Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(subject))).Append("?=\r\n")
            .Append(inReplyTo is { Count: > 0 } ? $"In-Reply-To: {string.Join(' ', inReplyTo)}\r\nReferences: {string.Join(' ', [.. references ?? [], .. inReplyTo])}\r\n" : "")
            .Append("MIME-Version: 1.0\r\n")
            .Append("Content-Type: text/plain; charset=utf-8\r\n")
            .Append("Content-Transfer-Encoding: base64\r\n")
            .Append("\r\n")
            .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(body), Base64FormattingOptions.InsertLineBreaks))
            .ToString();

        return ToBase64Url(Encoding.UTF8.GetBytes(mime));
    }

    /// <summary>The well-formed message ids in a header of a received email. Anything else in it is dropped: it was written by a stranger.</summary>
    public static IReadOnlyList<string> MessageIds(string header) => [.. MessageId().Matches(header).Select(m => m.Value)];

    [GeneratedRegex(@"<[!-;=?-~]+>")]
    private static partial Regex MessageId();

    /// <summary>The first text/plain part of the message, searched depth-first; null when there is none.</summary>
    public static string? ExtractPlainText(MessagePart? part)
    {
        if (part is null)
        {
            return null;
        }

        if (string.Equals(part.MimeType, "text/plain", StringComparison.OrdinalIgnoreCase) && part.Body?.Data is { } data)
        {
            return Encoding.UTF8.GetString(FromBase64Url(data));
        }

        foreach (var child in part.Parts ?? [])
        {
            if (ExtractPlainText(child) is { } text)
            {
                return text;
            }
        }

        return null;
    }

    /// <summary>The files of the message, in order. Pictures shown inside the text (logos, signatures) are left out.</summary>
    public static IEnumerable<EmailAttachment> Attachments(MessagePart? part)
    {
        if (part is null)
        {
            yield break;
        }

        var inline = part.Headers?.Any(h => string.Equals(h.Name, "Content-Disposition", StringComparison.OrdinalIgnoreCase)
            && h.Value.TrimStart().StartsWith("inline", StringComparison.OrdinalIgnoreCase)) ?? false;
        var type = part.MimeType ?? "";
        if (!string.IsNullOrEmpty(part.Filename) && part.Body is { } body && !(inline && type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
        {
            yield return new(body.AttachmentId ?? "", part.Filename, type, body.Size ?? 0, body.Data is { } data ? FromBase64Url(data) : null);
        }

        foreach (var file in (part.Parts ?? []).SelectMany(Attachments))
        {
            yield return file;
        }
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '='));
    }
}
