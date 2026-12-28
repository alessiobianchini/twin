using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.Episodes;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class EpisodeTests
{
    private static string Blocks(params string[] texts) => JsonSerializer.Serialize(texts.Select(t => new { type = "text", text = t }));

    [Fact]
    public void The_transcript_keeps_the_words_and_leaves_out_recalled_facts_and_tool_blocks()
    {
        var transcript = EpisodeSummary.Transcript(
        [
            ("user", Blocks("[Memoria di Twin] Fatti salvati...", "Let's plan the trip to Lisbon")),
            ("assistant", JsonSerializer.Serialize(new object[] { new { type = "tool_use", id = "x", name = "t", input = new { } }, new { type = "text", text = "Which dates?" } })),
            ("user", JsonSerializer.Serialize(new object[] { new { type = "tool_result", tool_use_id = "x", content = "secret email body" } })),
        ]);

        Assert.Equal("User: Let's plan the trip to Lisbon\nTwin: Which dates?", transcript);
    }

    [Fact]
    public void A_long_transcript_keeps_its_end()
    {
        var transcript = EpisodeSummary.Transcript([("user", Blocks(new string('a', 9000) + "THE END"))]);

        Assert.Equal(EpisodeSummary.MaxTranscriptChars, transcript.Length);
        Assert.EndsWith("THE END", transcript);
    }

    [Theory]
    [InlineData("")]
    [InlineData("too short")]
    [InlineData("They agreed on the wifi, password: hunter2hunter2, and the dates for the trip.")]
    public void Unusable_summaries_are_dropped(string output) => Assert.Null(EpisodeSummary.Clean(output));

    [Fact]
    public void A_summary_is_one_line_and_capped()
    {
        var clean = EpisodeSummary.Clean("Trip to Lisbon.\n\nDecided on May, flights still open. " + new string('x', 2000));

        Assert.NotNull(clean);
        Assert.DoesNotContain('\n', clean);
        Assert.True(clean!.Length <= EpisodeSummary.MaxChars);
    }

    private static async Task<Guid> ConversationAsync(TwinDbContext db, DateTimeOffset at, int messages)
    {
        var conversation = new Conversation { Id = Guid.CreateVersion7(), Channel = "desktop", CreatedAt = at };
        db.Conversations.Add(conversation);
        for (var i = 0; i < messages; i++)
        {
            db.Messages.Add(new ConversationMessage { ConversationId = conversation.Id, Sequence = i, Role = i % 2 == 0 ? "user" : "assistant", ContentJson = Blocks($"message {i}"), CreatedAt = at.AddMinutes(i) });
        }

        await db.SaveChangesAsync();
        return conversation.Id;
    }

    private static EpisodeStore Store(TwinDbContext db, DateTimeOffset now, ScriptedEmbeddings? embeddings) =>
        new(db, Options.Create(new MemoryOptions()), new FixedTime(now), NullLogger<EpisodeStore>.Instance, embeddings);

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Only_finished_conversations_long_enough_and_not_yet_summarised_are_due()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var old = await ConversationAsync(db, Now.AddDays(-2), 4);
        await ConversationAsync(db, Now.AddDays(-2), 2);        // too short
        await ConversationAsync(db, Now.AddHours(-1), 6);       // still going
        var done = await ConversationAsync(db, Now.AddDays(-3), 4);
        var store = Store(db, Now, new ScriptedEmbeddings(new() { ["Trip."] = [1f, 0f] }));
        await store.SaveAsync(done, "Trip.", default);

        var due = await store.DueConversationsAsync(TimeSpan.FromHours(6), 10, default);

        Assert.Equal([old], due);
    }

    [PostgresFact]
    public async Task A_later_conversation_finds_the_episode_by_meaning_with_its_date()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var trip = await ConversationAsync(db, Now.AddDays(-3), 4);
        var tax = await ConversationAsync(db, Now.AddDays(-5), 4);
        var store = Store(db, Now, new ScriptedEmbeddings(new()
        {
            ["Trip to Lisbon in May, flights still open."] = [1f, 0f, 0f],
            ["Tax return: send papers to the accountant."] = [0f, 1f, 0f],
            ["what did we decide about the trip?"] = [1f, 0.1f, 0f],
        }));
        await store.SaveAsync(trip, "Trip to Lisbon in May, flights still open.", default);
        await store.SaveAsync(tax, "Tax return: send papers to the accountant.", default);

        var found = await store.SearchAsync("what did we decide about the trip?", 3, 0.8, default);

        var episode = Assert.Single(found);
        Assert.Equal("Trip to Lisbon in May, flights still open.", episode.Summary);
        Assert.Equal(Now.AddDays(-3), episode.ConversationStartedAt);
        Assert.Contains("(2026-12-20)", EpisodeSummary.Format(found, TimeZoneInfo.Utc));
    }

    [PostgresFact]
    public async Task A_conversation_with_no_usable_summary_is_not_tried_again_and_is_never_recalled()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var id = await ConversationAsync(db, Now.AddDays(-2), 4);
        var store = Store(db, Now, new ScriptedEmbeddings([]));

        Assert.True(await store.SaveAsync(id, null, default));

        Assert.Empty(await store.DueConversationsAsync(TimeSpan.FromHours(6), 10, default));
        Assert.Empty(await store.ListAsync(10, default));
    }

    [PostgresFact]
    public async Task Without_embeddings_nothing_is_saved_so_it_is_tried_again()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var id = await ConversationAsync(db, Now.AddDays(-2), 4);
        var store = Store(db, Now, null);

        Assert.False(await store.SaveAsync(id, "Trip to Lisbon in May.", default));

        Assert.Equal([id], await store.DueConversationsAsync(TimeSpan.FromHours(6), 10, default));
    }

    [PostgresFact]
    public async Task Deleting_a_conversation_deletes_its_episode()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var id = await ConversationAsync(db, Now.AddDays(-2), 4);
        await Store(db, Now, new ScriptedEmbeddings(new() { ["Trip."] = [1f, 0f] })).SaveAsync(id, "Trip.", default);

        await db.Conversations.Where(c => c.Id == id).ExecuteDeleteAsync();

        Assert.Equal(0, await db.Episodes.CountAsync());
    }

    [PostgresFact]
    public async Task A_related_past_conversation_is_added_to_the_message_as_data_and_an_unrelated_one_is_not()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var id = await ConversationAsync(db, Now.AddDays(-2), 4);
        var store = Store(db, Now, new ScriptedEmbeddings(new()
        {
            ["Trip to Lisbon in May."] = [1f, 0f],
            ["when is the trip?"] = [1f, 0.05f],
            ["what is the weather?"] = [0f, 1f],
        }));
        await store.SaveAsync(id, "Trip to Lisbon in May.", default);

        async Task<string> UserMessageAsync(string text)
        {
            var response = await ConfirmedActionTests.NewAgent(db, new CountingSendTool(), new AskThenAnswerChat("send_note", "{}"), episodes: store)
                .ChatAsync(new Twin.Contracts.ChatRequest(null, text, "test"), default);
            return await db.Messages.Where(m => m.ConversationId == response.ConversationId && m.Role == "user").Select(m => m.ContentJson).FirstAsync();
        }

        var related = await UserMessageAsync("when is the trip?");
        Assert.Contains("Past conversations", related);
        Assert.Contains("Trip to Lisbon in May.", related);
        Assert.DoesNotContain("Past conversations", await UserMessageAsync("what is the weather?"));
    }
}
