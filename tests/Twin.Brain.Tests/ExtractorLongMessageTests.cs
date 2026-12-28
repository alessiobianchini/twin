using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Twin.Brain.LocalModel;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class ExtractorLongMessageTests
{
    /// <summary>Answers with one fact naming the first word of the message it was given.</summary>
    private sealed class EchoChat : IChatClient
    {
        public int Calls { get; private set; }
        public int LongestInput { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            var user = messages.Last().Text;
            LongestInput = Math.Max(LongestInput, user.Length);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"[\"The user wrote about {user.Split(' ')[0]}.\"]")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static string Paragraph(string word) => word + " " + new string('x', 1000);

    private static FactExtractor Extractor(EchoChat chat) => new(new LocalChatFallback(chat, Options.Create(new LocalModelOptions())));

    [Fact]
    public async Task A_short_message_is_one_call()
    {
        var chat = new EchoChat();

        var facts = await Extractor(chat).ExtractAsync("I live in Turin and work from home.", default);

        Assert.Equal(1, chat.Calls);
        Assert.Single(facts);
    }

    [Fact]
    public async Task A_long_message_is_read_piece_by_piece_and_the_facts_are_merged()
    {
        var chat = new EchoChat();

        var facts = await Extractor(chat).ExtractAsync(string.Join("\n\n", Paragraph("alpha"), Paragraph("beta"), Paragraph("gamma")), default);

        Assert.Equal(3, chat.Calls);
        Assert.Equal(3, facts.Count);
        Assert.True(chat.LongestInput <= TextChunker.MaxChunkChars);
    }

    [Fact]
    public async Task An_enormous_message_costs_a_bounded_number_of_calls()
    {
        var chat = new EchoChat();

        await Extractor(chat).ExtractAsync(string.Join("\n\n", Enumerable.Range(0, 30).Select(i => Paragraph("w" + i))), default);

        Assert.Equal(FactExtractor.MaxPieces, chat.Calls);
    }
}
