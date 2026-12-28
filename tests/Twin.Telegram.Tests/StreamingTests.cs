using System.Text;
using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class StreamingTests
{
    private static async Task<List<(string Event, string Data)>> ReadAll(string text)
    {
        List<(string, string)> events = [];
        await foreach (var e in SseReader.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), default))
        {
            events.Add(e);
        }

        return events;
    }

    [Fact]
    public async Task Frames_are_read_in_order_with_their_event_names()
    {
        var events = await ReadAll("event: text\ndata: {\"text\":\"Ci\"}\n\nevent: tool_started\ndata: {\"tool\":\"x\"}\n\nevent: done\ndata: {}\n\n");

        Assert.Equal([("text", "{\"text\":\"Ci\"}"), ("tool_started", "{\"tool\":\"x\"}"), ("done", "{}")], events);
    }

    [Fact]
    public async Task A_frame_cut_off_by_the_end_of_the_stream_is_dropped_and_crlf_is_fine()
    {
        var events = await ReadAll("event: text\r\ndata: {\"text\":\"a\"}\r\n\r\nevent: text\r\ndata: {\"te");

        Assert.Equal([("text", "{\"text\":\"a\"}")], events);
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_draft_is_shown_at_once_then_at_most_once_per_interval()
    {
        var draft = new StreamDraft(TimeSpan.FromSeconds(1.5));

        draft.Append("Ciao");
        Assert.True(draft.IsDue(T0));
        Assert.Equal("Ciao …", draft.MarkShown(T0));

        draft.Append(" a tutti");
        Assert.False(draft.IsDue(T0.AddSeconds(1)));
        Assert.True(draft.IsDue(T0.AddSeconds(2)));
        Assert.Equal("Ciao a tutti …", draft.MarkShown(T0.AddSeconds(2)));
        Assert.False(draft.IsDue(T0.AddSeconds(5)));
    }

    [Fact]
    public void A_draft_never_exceeds_the_telegram_limit_and_keeps_the_start()
    {
        var draft = new StreamDraft(TimeSpan.Zero);
        draft.Append(new string('a', 5000));

        var shown = draft.MarkShown(T0);

        Assert.True(shown.Length <= StreamDraft.MaxChars);
        Assert.StartsWith("aaa", shown);
    }

    [Fact]
    public void Nothing_written_means_nothing_to_show()
    {
        Assert.False(new StreamDraft(TimeSpan.Zero).IsDue(T0));
    }
}

public class BrainClientStreamTests
{
    private sealed class Sse(string body, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") });
    }

    private static BrainClient Client(string body) => new(new HttpClient(new Sse(body)) { BaseAddress = new Uri("http://brain") });

    private static readonly Twin.Contracts.ChatRequest Request = new(null, "ciao", "telegram");

    [Fact]
    public async Task Pieces_are_handed_over_as_they_come_and_the_finished_answer_is_returned()
    {
        var id = Guid.NewGuid();
        var body = "event: text\ndata: {\"text\":\"Ci\"}\n\nevent: tool_started\ndata: {\"tool\":\"x\"}\n\nevent: text\ndata: {\"text\":\"ao\"}\n\n" +
                   $"event: done\ndata: {{\"conversationId\":\"{id}\",\"reply\":\"Ciao\",\"pendingActions\":[]}}\n\n";
        List<string> pieces = [];

        var response = await Client(body).ChatStreamAsync(Request, piece => { pieces.Add(piece); return Task.CompletedTask; }, default);

        Assert.Equal(["Ci", "ao"], pieces);
        Assert.Equal((id, "Ciao"), (response.ConversationId, response.Reply));
    }

    [Fact]
    public async Task An_error_event_becomes_an_exception_with_the_reason()
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Client("event: error\ndata: {\"message\":\"model offline\"}\n\n").ChatStreamAsync(Request, _ => Task.CompletedTask, default));

        Assert.Equal("model offline", ex.Message);
    }

    [Fact]
    public async Task A_stream_that_ends_without_an_answer_is_a_failure_not_an_empty_reply()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Client("event: text\ndata: {\"text\":\"Ci\"}\n\n").ChatStreamAsync(Request, _ => Task.CompletedTask, default));
    }
}
