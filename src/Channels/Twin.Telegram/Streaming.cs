using System.Runtime.CompilerServices;
using System.Text;

namespace Twin.Telegram;

/// <summary>Reads server-sent events (<c>event:</c> and <c>data:</c> lines, a blank line ends a frame). An unfinished last frame is dropped.</summary>
public static class SseReader
{
    public static async IAsyncEnumerable<(string Event, string Data)> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string name = "message";
        var data = new StringBuilder();
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    yield return (name, data.ToString());
                }

                (name, data) = ("message", new StringBuilder());
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                name = line[6..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                data.Append(line[5..].TrimStart());
            }
        }
    }
}

/// <summary>The reply as it is written, for a message that is edited while the model works: shown at once, then at most once per interval (Telegram limits edits).</summary>
public sealed class StreamDraft(TimeSpan interval)
{
    /// <summary>Telegram messages hold 4096 characters; the rest is left for the final message.</summary>
    public const int MaxChars = 4000;

    private readonly StringBuilder _text = new();
    private DateTimeOffset? _shownAt;
    private int _shownLength;

    public void Append(string piece) => _text.Append(piece);

    public bool IsDue(DateTimeOffset now) => _text.Length > _shownLength && (_shownAt is null || now - _shownAt >= interval);

    /// <summary>The text to put in the message now; marks it as shown.</summary>
    public string MarkShown(DateTimeOffset now)
    {
        _shownAt = now;
        _shownLength = _text.Length;
        var text = _text.ToString().Trim();
        return (text.Length <= MaxChars - 2 ? text : text[..(MaxChars - 2)]) + " …";
    }
}
