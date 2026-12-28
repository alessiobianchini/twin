using System.Text.Json;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class MailImportTests
{
    private static string Json(params (string Subject, string Body)[] mails) =>
        JsonSerializer.Serialize(mails.Select((m, i) => new { account = "personale", id = $"m{i}", date = "2026-03-02T10:00:00+01:00", subject = m.Subject, body = m.Body }));

    [Fact]
    public void A_complete_request_is_accepted()
    {
        var request = MailImport.Validate(new("personale", "2026-01-01", "2026-03-31", 80), out var errors);

        Assert.Empty(errors);
        Assert.Equal(new MailRequest("personale", new(2026, 1, 1), new(2026, 3, 31), 80), request);
    }

    [Fact]
    public void The_maximum_defaults_to_fifty() =>
        Assert.Equal(MailImport.DefaultMax, MailImport.Validate(new("a", "2026-01-01", "2026-03-31", null), out _)!.Max);

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(201)]
    [InlineData(100000)]
    public void A_maximum_outside_the_cap_is_refused(int max)
    {
        Assert.Null(MailImport.Validate(new("a", "2026-01-01", "2026-03-31", max), out var errors));
        Assert.Contains("max", errors.Keys);
    }

    [Fact]
    public void The_cap_itself_is_allowed() =>
        Assert.Equal(200, MailImport.Validate(new("a", "2026-01-01", "2026-03-31", 200), out _)!.Max);

    [Theory]
    [InlineData(null, "2026-01-01", "2026-02-01", "account")]
    [InlineData("  ", "2026-01-01", "2026-02-01", "account")]
    [InlineData("a", null, "2026-02-01", "from")]
    [InlineData("a", "ieri", "2026-02-01", "from")]
    [InlineData("a", "2026-01-01", "01/02/2026", "to")]
    [InlineData("a", "2026-03-01", "2026-02-01", "to")]
    [InlineData("a", "2000-01-01", "2026-02-01", "to")]
    public void Wrong_fields_are_named(string? account, string? from, string? to, string field)
    {
        Assert.Null(MailImport.Validate(new(account, from, to, 10), out var errors));
        Assert.Contains(field, errors.Keys);
    }

    [Fact]
    public void An_overlong_account_name_is_refused()
    {
        Assert.Null(MailImport.Validate(new(new string('a', MailImport.MaxAccountChars + 1), "2026-01-01", "2026-02-01", 10), out var errors));
        Assert.Contains("account", errors.Keys);
    }

    [Fact]
    public void The_label_names_the_account_and_the_range() =>
        Assert.Equal("mail personale 2026-01-01..2026-03-31", MailImport.Label(new("personale", new(2026, 1, 1), new(2026, 3, 31), 10)));

    [Fact]
    public void Only_the_users_own_text_is_kept()
    {
        var json = Json(("Re: Cena", "Venerdì sera vado a cena con mia sorella Giulia.\n\nOn Mon, Mar 2, 2026 Jane <jane@example.com> wrote:\n> Che fai venerdì?"));

        var result = MailImport.Build(json, 10_000);

        Assert.Equal((1, 1, 0), (result.Found, result.Used, result.Skipped));
        Assert.Contains("Venerdì sera vado a cena con mia sorella Giulia.", result.Text);
        Assert.DoesNotContain("Che fai venerdì", result.Text);
        Assert.DoesNotContain("jane@example.com", result.Text);
    }

    [Fact]
    public void Messages_with_nothing_left_or_too_short_are_skipped()
    {
        var json = Json(
            ("Re: a", "> solo una citazione che non ho scritto io, abbastanza lunga da sembrare testo"),
            ("Re: b", "Ok\n\n-----Original Message-----\nFrom: Jane\nSent: Monday\n\nUn testo lungo di un altro mittente."),
            ("c", "Lavoro come ingegnere del software a Torino da cinque anni."));

        var result = MailImport.Build(json, 10_000);

        Assert.Equal((3, 1, 2), (result.Found, result.Used, result.Skipped));
        Assert.Contains("ingegnere del software", result.Text);
        Assert.DoesNotContain("citazione", result.Text);
        Assert.DoesNotContain("altro mittente", result.Text);
    }

    [Fact]
    public void Nothing_usable_gives_an_empty_text()
    {
        var result = MailImport.Build(Json(("a", "> citazione")), 10_000);

        Assert.Equal("", result.Text);
        Assert.Equal((1, 0, 1), (result.Found, result.Used, result.Skipped));
    }

    [Fact]
    public void The_text_stops_at_the_character_cap_and_counts_the_rest_as_skipped()
    {
        var body = new string('a', 400) + " fine.";
        var json = Json(("1", body), ("2", body), ("3", body));

        var result = MailImport.Build(json, 900);

        Assert.Equal(2, result.Used);
        Assert.Equal(1, result.Skipped);
        Assert.True(result.Text.Length <= 900);
    }

    [Fact]
    public void An_answer_that_is_not_a_list_of_mails_is_an_error() =>
        Assert.Throws<InvalidOperationException>(() => MailImport.Build("""{"error":"x"}""", 1000));

    [Fact]
    public void The_subject_of_each_message_is_given_to_the_extractor_as_context()
    {
        var result = MailImport.Build(Json(("Trasloco a Bologna", "Mi trasferisco a Bologna il primo aprile, ho già firmato il contratto.")), 10_000);

        Assert.StartsWith("Subject: Trasloco a Bologna\n", result.Text);
    }
}
