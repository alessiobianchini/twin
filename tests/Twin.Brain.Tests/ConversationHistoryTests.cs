using Twin.Brain.Agent;

namespace Twin.Brain.Tests;

public class ConversationHistoryTests
{
    [Fact]
    public void A_user_message_shows_what_the_user_wrote_and_not_the_recalled_facts() =>
        Assert.Equal("Che ore sono?", ConversationHistory.Display("user",
            """[{"type":"text","text":"[Memoria di Twin] Fatti salvati: - abito a Torino"},{"type":"text","text":"Che ore sono?"}]"""));

    [Fact]
    public void An_assistant_message_joins_its_text_blocks_and_skips_thinking_and_tool_calls() =>
        Assert.Equal("Sono le nove.\n\nPosso aiutarti altro?", ConversationHistory.Display("assistant",
            """[{"type":"thinking","thinking":"x","signature":"s"},{"type":"text","text":"Sono le nove."},{"type":"tool_use","id":"1","name":"t","input":{}},{"type":"text","text":"Posso aiutarti altro?"}]"""));

    [Fact]
    public void A_tool_result_is_not_part_of_the_conversation() =>
        Assert.Null(ConversationHistory.Display("user", """[{"type":"tool_result","tool_use_id":"1","content":"ok"}]"""));

    [Fact]
    public void Twins_internal_notes_are_not_shown() =>
        Assert.Null(ConversationHistory.Display("user", """[{"type":"text","text":"[Twin] The user CONFIRMED the pending action."}]"""));

    [Fact]
    public void An_assistant_message_without_text_is_not_shown() =>
        Assert.Null(ConversationHistory.Display("assistant", """[{"type":"tool_use","id":"1","name":"t","input":{}}]"""));

    [Fact]
    public void Broken_json_is_not_shown_instead_of_failing() => Assert.Null(ConversationHistory.Display("user", "not json"));

    [Fact]
    public void The_title_is_one_short_line()
    {
        var title = ConversationHistory.Title("Prima riga\nseconda   riga " + new string('x', 200));

        Assert.DoesNotContain('\n', title);
        Assert.True(title.Length <= ConversationHistory.TitleLength);
        Assert.StartsWith("Prima riga seconda riga", title);
    }

    [Fact]
    public void A_short_title_is_kept() => Assert.Equal("Ciao", ConversationHistory.Title("Ciao"));
}
