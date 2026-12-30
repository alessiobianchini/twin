using System.Text.Json;
using Twin.Brain.Agent;
using Twin.Contracts;

namespace Twin.Brain.Tests;

public class ActionSummaryTests
{
    private static IReadOnlyDictionary<string, JsonElement> Input(object o) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(o))!;

    [Fact]
    public async Task Forgetting_a_fact_shows_the_fact_not_its_id()
    {
        var id = Guid.NewGuid();

        var text = await ActionSummary.DescribeAsync("forget", Input(new { id }), g => Task.FromResult<string?>(g == id ? "L'utente ha un amico di nome Dado." : null));

        Assert.Equal("L'utente ha un amico di nome Dado.", text);
    }

    [Fact]
    public async Task A_fact_that_cannot_be_found_falls_back_to_the_inputs()
    {
        var text = await ActionSummary.DescribeAsync("forget", Input(new { id = Guid.NewGuid() }), _ => Task.FromResult<string?>(null));

        Assert.StartsWith("id: ", text);
    }

    [Fact]
    public async Task Other_tools_list_their_inputs_one_per_line()
    {
        var text = await ActionSummary.DescribeAsync("send_email", Input(new { to = "marco@example.com", subject = "Ciao", count = 2 }), _ => Task.FromResult<string?>(null));

        Assert.Equal("to: marco@example.com\nsubject: Ciao\ncount: 2", text);
    }

    // The accounts server moves an event only when the title belongs to the id, so the id adds nothing the user can check.
    [Fact]
    public async Task Moving_an_event_shows_its_title_and_not_its_id()
    {
        var text = await ActionSummary.DescribeAsync("move_event", Input(new { id = "njig24", subject = "Dentist", start = "2026-12-31T16:00" }), _ => Task.FromResult<string?>(null));

        Assert.Equal("subject: Dentist\nstart: 2026-12-31T16:00", text);
    }

    [Fact]
    public async Task Moving_an_event_without_a_title_keeps_the_id()
    {
        var text = await ActionSummary.DescribeAsync("move_event", Input(new { id = "njig24", subject = " " }), _ => Task.FromResult<string?>(null));

        Assert.StartsWith("id: njig24", text);
    }

    [Fact]
    public async Task Remembering_shows_the_fact_in_full_even_though_the_audit_log_hides_it()
    {
        var text = await ActionSummary.DescribeAsync("remember", Input(new { fact = "L'utente ha un partner di nome Letizia." }), _ => Task.FromResult<string?>(null));

        Assert.Equal("L'utente ha un partner di nome Letizia.", text);
    }

    [Fact]
    public async Task Long_values_are_shown_in_full_so_the_user_approves_what_is_sent()
    {
        var body = new string('x', 5000) + "END";

        var text = await ActionSummary.DescribeAsync("send_email", Input(new { to = "marco@example.com", subject = "Ciao", body }), _ => Task.FromResult<string?>(null));

        Assert.Equal($"to: marco@example.com\nsubject: Ciao\nbody: {body}", text);
    }

    [Fact]
    public void Terminal_text_drops_control_characters_but_keeps_newlines_and_tabs()
    {
        var text = TerminalText.Sanitize("a\u001b[2Jb\r\nc\td\u0007\u009be\u007f");

        Assert.Equal("a[2Jb\nc\tde", text);
    }

    [Fact]
    public async Task A_reply_shows_who_gets_it_and_all_its_text()
    {
        var text = await ActionSummary.DescribeAsync("reply_email", Input(new { id = "m2", to = "jane@example.com", subject = "Lunch", body = "Yes" }), _ => Task.FromResult<string?>(null));

        Assert.Equal("to: jane@example.com\nsubject: Lunch\nbody: Yes", text);
    }

    [Theory]
    [InlineData("complete_task")]
    [InlineData("update_task")]
    public async Task A_task_is_shown_by_its_title_not_its_id(string tool)
    {
        var text = await ActionSummary.DescribeAsync(tool, Input(new { id = "L1/T1", title = "Pay the bill" }), _ => Task.FromResult<string?>(null));

        Assert.Equal("title: Pay the bill", text);
    }
}
