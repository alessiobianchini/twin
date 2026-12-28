using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.LocalModel;
using Twin.Brain.Persona;

namespace Twin.Brain.Tests;

public class TwinTestTests
{
    // The persona draft is the only one whose system prompt mentions the alter ego.
    private sealed class DraftChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var system = messages.First().Text;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, system.Contains("alter ego") ? "  ok, ci sto  " : "Certainly, I would be delighted.")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(System.Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static TwinTestService Service(TwinDbContext db, bool personaIsA = true, bool withModel = true) =>
        new(db, new PersonaStore(db, TimeProvider.System), Options.Create(new TwinOptions()), TimeProvider.System,
            withModel ? new LocalChatFallback(new DraftChat(), Options.Create(new LocalModelOptions())) : null, () => personaIsA);

    private static async Task SavePersonaAsync(TwinDbContext db, string line = "Short and informal.")
    {
        var profile = new PersonaProfile { Voice = [new PersonaEntry(line, false)] };
        await new PersonaStore(db, TimeProvider.System).SaveAsync(profile, null, default);
    }

    [PostgresFact]
    public async Task A_round_offers_two_drafts_without_saying_which_has_the_persona()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        await SavePersonaAsync(db);

        var offer = await Service(db, personaIsA: false).NewRoundAsync("Reply to Anna: can we meet at 5?", default);

        Assert.Equal(("Certainly, I would be delighted.", "ok, ci sto"), (offer.DraftA, offer.DraftB));
        Assert.Equal(1, offer.PersonaVersion);
    }

    [PostgresFact]
    public async Task Answering_tells_whether_the_persona_draft_was_chosen_and_only_once()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        await SavePersonaAsync(db);
        var service = Service(db, personaIsA: false);
        var first = await service.NewRoundAsync("Reply to Anna", default);
        var second = await service.NewRoundAsync("Reply to Luca", default);

        Assert.True(await service.AnswerAsync(first.Id, "B", default));
        Assert.False(await service.AnswerAsync(second.Id, "A", default));
        Assert.Null(await service.AnswerAsync(first.Id, "A", default));
        Assert.Null(await service.AnswerAsync(Guid.NewGuid(), "A", default));
    }

    [PostgresFact]
    public async Task Scores_are_kept_per_persona_version()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var service = Service(db, personaIsA: true);
        await SavePersonaAsync(db, "Short and informal.");
        var a = await service.NewRoundAsync("one", default);
        var b = await service.NewRoundAsync("two", default);
        await service.AnswerAsync(a.Id, "A", default); // persona
        await service.AnswerAsync(b.Id, "B", default); // not persona
        await SavePersonaAsync(db, "Short, informal and warm.");
        var c = await service.NewRoundAsync("three", default);
        await service.AnswerAsync(c.Id, "A", default);

        var scores = await service.ScoresAsync(default);

        Assert.Equal([(2, 1, 1), (1, 2, 1)], scores.Select(s => (s.PersonaVersion, s.Answered, s.PersonaChosen)));
        Assert.Equal(0.5, scores[1].Rate);
    }

    [PostgresFact]
    public async Task A_round_needs_a_persona_a_local_model_and_a_sane_request()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        await Assert.ThrowsAsync<TwinTestException>(() => Service(db).NewRoundAsync("hello", default)); // no persona
        await SavePersonaAsync(db);
        await Assert.ThrowsAsync<TwinTestException>(() => Service(db, withModel: false).NewRoundAsync("hello", default));
        await Assert.ThrowsAsync<TwinTestException>(() => Service(db).NewRoundAsync("  ", default));
        await Assert.ThrowsAsync<TwinTestException>(() => Service(db).NewRoundAsync(new string('x', TwinTestService.MaxPromptChars + 1), default));
        await Assert.ThrowsAsync<TwinTestException>(() => Service(db).AnswerAsync(Guid.NewGuid(), "C", default));
        Assert.Equal(0, await db.TwinTestRounds.CountAsync());
    }
}
