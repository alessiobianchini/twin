using System.Text;
using Google.Apis.Gmail.v1.Data;
using Twin.Mcp.Productivity.Google;

namespace Twin.Mcp.Productivity.Tests;

public class GoogleMimeTests
{
    private static string DecodeBase64Url(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
    }

    private static string Base64Url(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public void Raw_message_has_headers_and_utf8_body()
    {
        var raw = GoogleMime.BuildRawMessage("marco@example.com", "Caffè?", "Ci vediamo alle 10 ☕");

        Assert.DoesNotContain('+', raw);
        Assert.DoesNotContain('/', raw);
        var mime = DecodeBase64Url(raw);
        Assert.Contains("To: marco@example.com\r\n", mime);
        Assert.Contains($"Subject: =?UTF-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes("Caffè?"))}?=\r\n", mime);
        Assert.Contains("Content-Type: text/plain; charset=utf-8\r\n", mime);
        var body = mime[(mime.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        Assert.Equal("Ci vediamo alle 10 ☕", Encoding.UTF8.GetString(Convert.FromBase64String(body.Replace("\r\n", ""))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void A_message_without_a_recipient_has_no_to_header(string? to) =>
        Assert.StartsWith("Subject: ", DecodeBase64Url(GoogleMime.BuildRawMessage(to, "s", "b")));

    [Theory]
    [InlineData("a@example.com\r\nBcc: spy@example.com")]
    [InlineData("a@example.com\nBcc: spy@example.com")]
    public void Recipient_with_line_breaks_is_rejected(string to) =>
        Assert.Throws<ArgumentException>(() => GoogleMime.BuildRawMessage(to, "s", "b"));

    [Fact]
    public void Plain_text_is_found_inside_nested_multipart()
    {
        var message = new MessagePart
        {
            MimeType = "multipart/mixed",
            Parts =
            [
                new MessagePart
                {
                    MimeType = "multipart/alternative",
                    Parts =
                    [
                        new MessagePart { MimeType = "text/html", Body = new MessagePartBody { Data = Base64Url("<p>ciao</p>") } },
                        new MessagePart { MimeType = "text/plain", Body = new MessagePartBody { Data = Base64Url("ciao àè") } },
                    ],
                },
            ],
        };

        Assert.Equal("ciao àè", GoogleMime.ExtractPlainText(message));
    }

    [Fact]
    public void Message_without_plain_text_returns_null() =>
        Assert.Null(GoogleMime.ExtractPlainText(new MessagePart { MimeType = "text/html", Body = new MessagePartBody { Data = Base64Url("<p/>") } }));
}

public class OAuthStateStoreTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void State_returns_its_account_once()
    {
        var store = new OAuthStateStore(new ManualTime());
        var state = store.Create("gmail");

        Assert.True(store.TryConsume(state, out var name));
        Assert.Equal("gmail", name);
        Assert.False(store.TryConsume(state, out _));
    }

    [Fact]
    public void States_are_unguessable_and_distinct()
    {
        var store = new OAuthStateStore(new ManualTime());

        var a = store.Create("x");
        var b = store.Create("x");

        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 32);
    }

    [Fact]
    public void Expired_state_is_rejected()
    {
        var time = new ManualTime();
        var store = new OAuthStateStore(time);
        var state = store.Create("gmail");

        time.Now += OAuthStateStore.Lifetime + TimeSpan.FromSeconds(1);

        Assert.False(store.TryConsume(state, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("forged")]
    public void Unknown_state_is_rejected(string? state) =>
        Assert.False(new OAuthStateStore(new ManualTime()).TryConsume(state, out _));
}
