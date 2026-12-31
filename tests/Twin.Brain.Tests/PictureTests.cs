using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Twin.Brain.Agent;
using Twin.Brain.Episodes;
using Twin.Contracts;

namespace Twin.Brain.Tests;

/// <summary>Pictures sent with a message: seen by the model, never stored.</summary>
public class PictureTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    /// <summary>Keeps what each call was given; can refuse pictures as a text-only model does.</summary>
    private sealed class SeeingChat(int refuseWith = 0) : IChatClient
    {
        public List<List<ChatMessage>> Calls { get; } = [];

        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls.Add([.. messages]);
            return refuseWith != 0 && Pictures(Calls.Count - 1).Count > 0
                ? throw new ClientResultException("refused", new Refusal(refuseWith))
                : Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(new ChatMessage(ChatRole.Assistant, "I see it.")));
        }

        public List<DataContent> Pictures(int call) => [.. Calls[call].SelectMany(m => m.Contents).OfType<DataContent>()];

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class Refusal(int status) : PipelineResponse
    {
        public override int Status => status;
        public override string ReasonPhrase => "";
        public override Stream? ContentStream { get; set; }
        public override BinaryData Content => BinaryData.FromString("{}");
        protected override PipelineResponseHeaders HeadersCore => throw new NotSupportedException();
        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Content;
        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => new(Content);
        public override void Dispose()
        {
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task<Twin.Contracts.ChatResponse> SayAsync(TestDatabase database, IChatClient chat, RecentPictures pictures, ChatRequest request)
    {
        await using var db = database.NewContext();
        return await ConfirmedActionTests.NewAgent(db, new CountingSendTool(), chat, pictures: pictures).ChatAsync(request, default);
    }

    [PostgresFact]
    public async Task The_model_sees_the_picture_now_and_in_the_next_question_and_it_is_never_stored()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (chat, pictures) = (new SeeingChat(), new RecentPictures(TimeProvider.System));

        var first = await SayAsync(database, chat, pictures, new ChatRequest(null, "What is this?", "test", Png));
        await SayAsync(database, chat, pictures, new ChatRequest(first.ConversationId, "And at the bottom?", "test"));

        Assert.Equal("image/png", Assert.Single(chat.Pictures(0)).MediaType);
        Assert.Equal(Png, Assert.Single(chat.Pictures(1)).Data.ToArray());
        await using var db = database.NewContext();
        Assert.DoesNotContain(await db.Messages.Select(m => m.ContentJson).ToListAsync(), json => json.Contains(Convert.ToBase64String(Png)) || json.Contains("\"image\""));
        var shown = await ConversationHistory.MessagesAsync(db, first.ConversationId, default);
        Assert.Equal(["🖼 What is this?", "I see it.", "And at the bottom?", "I see it."], shown!.Select(m => m.Text));
    }

    [PostgresFact]
    public async Task A_picture_can_come_without_words_and_counts_as_outside_content()
    {
        await using var database = await TestDatabase.CreateAsync();
        var chat = new SeeingChat();

        var response = await SayAsync(database, chat, new RecentPictures(TimeProvider.System), new ChatRequest(null, "", "test", Png));

        Assert.Equal("I see it.", response.Reply);
        await using var db = database.NewContext();
        Assert.True((await db.Conversations.SingleAsync()).HasUntrustedContent);
        Assert.Equal("🖼", (await ConversationHistory.MessagesAsync(db, response.ConversationId, default))![0].Text);
    }

    [PostgresTheory]
    [InlineData(400)] // vLLM
    [InlineData(500)] // llama.cpp
    public async Task A_model_that_cannot_see_says_so_and_the_conversation_goes_on(int status)
    {
        await using var database = await TestDatabase.CreateAsync();
        var (chat, pictures) = (new SeeingChat(status), new RecentPictures(TimeProvider.System));

        var first = await SayAsync(database, chat, pictures, new ChatRequest(null, "What is this?", "test", Png));
        var second = await SayAsync(database, chat, pictures, new ChatRequest(first.ConversationId, "Never mind. Hello!", "test"));

        Assert.Equal(TurnText.For(null).NoPictures, first.Reply);
        Assert.Equal("I see it.", second.Reply);
        Assert.Empty(chat.Pictures(1));
    }

    [Fact]
    public void A_picture_is_forgotten_after_an_hour_or_with_its_conversation()
    {
        var clock = new Clock();
        var pictures = new RecentPictures(clock);
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        pictures.Keep(one, 0, Png);
        pictures.Keep(two, 0, Png);

        pictures.Forget(one);
        Assert.Null(pictures.Find(one));
        Assert.NotNull(pictures.Find(two));
        clock.Now += TimeSpan.FromMinutes(61);
        Assert.Null(pictures.Find(two));
    }

    [Fact]
    public void Only_a_few_pictures_are_in_memory_at_once()
    {
        var clock = new Clock();
        var pictures = new RecentPictures(clock);
        var ids = Enumerable.Range(0, RecentPictures.MaxPictures + 1).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            pictures.Keep(id, 0, Png);
            clock.Now += TimeSpan.FromSeconds(1);
        }

        Assert.Null(pictures.Find(ids[0]));
        Assert.All(ids.Skip(1), id => Assert.NotNull(pictures.Find(id)));
    }

    /// <summary>Claude accepts stored thinking only after the same messages it was written after, and those had the picture.</summary>
    [Fact]
    public void Thinking_is_left_out_once_a_picture_is_gone()
    {
        StoredMessage[] stored =
        [
            new(0, "user", $$"""[{"type":"text","text":"{{Picture.Note}}"},{"type":"text","text":"What is this?"}]"""),
            new(1, "assistant", """[{"type":"thinking","thinking":"hm","signature":"s"},{"type":"text","text":"A cat."}]"""),
        ];
        var kept = new KeptPicture(0, Png);

        Assert.False(Picture.IsMissing(stored, kept));
        Assert.True(Picture.IsMissing(stored, null));
        Assert.True(Picture.IsMissing(stored, new KeptPicture(4, Png))); // a newer one took its place
        var seen = Picture.Attach(stored, kept);
        Assert.Contains("\"media_type\":\"image/png\"", seen[0].ContentJson);
        Assert.Contains("thinking", seen[1].ContentJson);
    }

    [Fact]
    public void The_note_about_a_picture_is_not_taken_for_the_words_of_the_user() =>
        Assert.Equal("What is this?", EpisodeSummary.TextOf($$"""[{"type":"text","text":"{{Picture.Note}}"},{"type":"text","text":"What is this?"}]"""));

    [Fact]
    public void Only_real_pictures_of_a_sane_size_are_accepted()
    {
        Assert.Null(ChatLimits.Validate(new ChatRequest(null, "", "test", Png)));
        Assert.Null(ChatLimits.Validate(new ChatRequest(null, "", "test", [0xFF, 0xD8, 0xFF, 0xE0])));
        Assert.Null(ChatLimits.Validate(new ChatRequest(null, "", "test", [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8])));
        Assert.NotNull(ChatLimits.Validate(new ChatRequest(null, "hi", "test", [.. "<svg>"u8])));
        Assert.NotNull(ChatLimits.Validate(new ChatRequest(null, "hi", "test", [])));
        Assert.NotNull(ChatLimits.Validate(new ChatRequest(null, "hi", "test", [.. Png, .. new byte[ChatLimits.MaxImageBytes]])));
        Assert.NotNull(ChatLimits.Validate(new ChatRequest(null, " ", "test")));
    }
}
