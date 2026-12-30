using System.Text.Json;
using Twin.Brain.Agent;
using Twin.Brain.Data;

namespace Twin.Brain.Tests;

public class ConversationSearchTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static string Text(params string[] texts) => JsonSerializer.Serialize(texts.Select(text => new { type = "text", text }));

    private static async Task<Guid> AddAsync(TwinDbContext db, int day, params (string Role, string Json)[] messages)
    {
        var id = Guid.CreateVersion7();
        db.Conversations.Add(new Conversation { Id = id, Channel = "test", CreatedAt = Start.AddDays(day) });
        db.Messages.AddRange(messages.Select((m, i) => new ConversationMessage
        {
            ConversationId = id, Sequence = i, Role = m.Role, ContentJson = m.Json, CreatedAt = Start.AddDays(day).AddMinutes(i),
        }));
        await db.SaveChangesAsync();
        return id;
    }

    [PostgresFact]
    public async Task Words_in_any_order_and_case_find_the_conversation_newest_first()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var old = await AddAsync(db, 1, ("user", Text("Che CITTÀ mi consigli per marzo?")), ("assistant", Text("Lisbona: è una città piena di luce.")));
        var recent = await AddAsync(db, 5, ("user", Text("Parliamo d'altro")), ("assistant", Text("Va bene")), ("user", Text("Dormirò a Lisbona, in quella città")));
        await AddAsync(db, 6, ("user", Text("Lisbona")), ("assistant", Text("Una città?"))); // the words are not in one message

        var found = await ConversationSearch.FindAsync(db, "città  lisbona", default);

        Assert.Equal([recent, old], found.Select(f => f.Id));
        Assert.Equal("Parliamo d'altro", found[0].Title);
        Assert.Contains("Dormirò a Lisbona", found[0].Snippet);
        Assert.Equal(old, Assert.Single(await ConversationSearch.FindAsync(db, "CONSIGLI", default)).Id);
    }

    [PostgresFact]
    public async Task What_the_chat_does_not_show_is_not_found()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        await AddAsync(db, 1,
            ("user", Text("[Memoria di Twin] Fatti salvati: - abito a Torino", "Ciao")),
            ("assistant", """[{"type":"tool_use","id":"1","name":"list_emails","input":{"q":"zanzibar"}}]"""),
            ("user", """[{"type":"tool_result","tool_use_id":"1","content":"zanzibar"}]"""),
            ("user", Text("[Twin] The user CONFIRMED zanzibar")));

        foreach (var word in new[] { "torino", "zanzibar", "type", "text", "list_emails", "%", "u00" })
        {
            Assert.Empty(await ConversationSearch.FindAsync(db, word, default));
        }
    }

    [PostgresFact]
    public async Task A_long_message_is_cut_around_the_words_found()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        await AddAsync(db, 1, ("user", Text(string.Concat(Enumerable.Repeat("prima ", 200)) + "ago nel pagliaio" + string.Concat(Enumerable.Repeat(" dopo", 200)))));

        var snippet = Assert.Single(await ConversationSearch.FindAsync(db, "ago nel", default)).Snippet;

        Assert.Contains("ago nel pagliaio", snippet);
        Assert.InRange(snippet.Length, 20, 170);
        Assert.StartsWith("…", snippet);
        Assert.EndsWith("…", snippet);
    }
}
