namespace Twin.Telegram.Tests;

public class TelegramProtocolTests
{
    [Fact]
    public void Allowed_chat_ids_are_parsed_from_a_comma_separated_list()
    {
        var ids = TelegramProtocol.ParseAllowedChatIds(" 123, -456 ,789");

        Assert.Equal([-456L, 123L, 789L], ids.Order());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Missing_allowlist_means_nobody_is_allowed(string? csv) =>
        Assert.Empty(TelegramProtocol.ParseAllowedChatIds(csv));

    [Fact]
    public void Invalid_chat_id_fails_fast() =>
        Assert.Throws<FormatException>(() => TelegramProtocol.ParseAllowedChatIds("123,abc"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Action_callback_round_trips(bool confirm)
    {
        var id = Guid.NewGuid();

        var data = TelegramProtocol.FormatActionCallback(id, confirm);

        Assert.True(TelegramProtocol.TryParseActionCallback(data, out var parsedId, out var parsedConfirm));
        Assert.Equal(id, parsedId);
        Assert.Equal(confirm, parsedConfirm);
        Assert.True(data.Length <= 64, "Telegram limits callback data to 64 bytes");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("x:123")]
    [InlineData("c:not-a-guid")]
    public void Unknown_callback_data_is_rejected(string? data) =>
        Assert.False(TelegramProtocol.TryParseActionCallback(data, out _, out _));

    [Fact]
    public void Short_text_is_sent_as_one_message() =>
        Assert.Equal(["ciao"], TelegramProtocol.SplitMessage("ciao"));

    [Fact]
    public void Long_text_is_split_at_line_breaks_within_the_limit()
    {
        var text = "aaaa\nbbbb\ncccc";

        var chunks = TelegramProtocol.SplitMessage(text, maxLength: 10);

        Assert.Equal(["aaaa\nbbbb", "cccc"], chunks);
    }

    [Fact]
    public void Line_longer_than_the_limit_is_cut_hard()
    {
        var chunks = TelegramProtocol.SplitMessage(new string('x', 25), maxLength: 10);

        Assert.Equal([10, 10, 5], chunks.Select(c => c.Length));
    }

    [Fact]
    public void A_surrogate_pair_is_never_split_between_messages()
    {
        var chunks = TelegramProtocol.SplitMessage("ab😀cd", maxLength: 3);

        Assert.All(chunks, c => Assert.False(char.IsHighSurrogate(c[^1]) || char.IsLowSurrogate(c[0])));
        Assert.Equal("ab😀cd", string.Concat(chunks));
    }

    [Fact]
    public void Blank_text_produces_no_messages() =>
        Assert.Empty(TelegramProtocol.SplitMessage("  \n "));
}

public class CandidateCallbackTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_candidate_callback_round_trips(bool accept)
    {
        var id = Guid.NewGuid();

        var data = TelegramProtocol.FormatCandidateCallback(id, accept);

        Assert.True(TelegramProtocol.TryParseCandidateCallback(data, out var parsed, out var parsedAccept));
        Assert.Equal((id, accept), (parsed, parsedAccept));
    }

    [Fact]
    public void The_callback_fits_in_the_64_bytes_telegram_allows() =>
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(TelegramProtocol.FormatCandidateCallback(Guid.NewGuid(), true)) <= 64);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("m:not-a-guid")]
    [InlineData("x:0123456789abcdef0123456789abcdef")]
    public void Garbage_is_not_a_candidate_callback(string? data) => Assert.False(TelegramProtocol.TryParseCandidateCallback(data, out _, out _));

    [Fact]
    public void An_action_callback_is_not_mistaken_for_a_candidate_callback()
    {
        var data = TelegramProtocol.FormatActionCallback(Guid.NewGuid(), confirm: true);

        Assert.False(TelegramProtocol.TryParseCandidateCallback(data, out _, out _));
    }

    [Fact]
    public void A_candidate_callback_is_not_mistaken_for_an_action_callback() =>
        Assert.False(TelegramProtocol.TryParseActionCallback(TelegramProtocol.FormatCandidateCallback(Guid.NewGuid(), true), out _, out _));

    [Fact]
    public void The_message_shows_the_fact_and_its_source()
    {
        var text = TelegramProtocol.FormatCandidate("Abito a Torino.", "…abito a Torino da dieci anni…", "bio.md", BotText.English);

        Assert.Contains("Abito a Torino.", text);
        Assert.Contains("abito a Torino da dieci anni", text);
        Assert.Contains("bio.md", text);
    }

    [Fact]
    public void The_message_without_excerpt_or_source_still_shows_the_fact() =>
        Assert.Contains("Abito a Torino.", TelegramProtocol.FormatCandidate("Abito a Torino.", null, null, BotText.English));

    [Fact]
    public void A_very_long_fact_still_fits_in_one_message() =>
        Assert.True(TelegramProtocol.FormatCandidate(new string('a', 500), new string('b', 200), new string('c', 500), BotText.English).Length <= TelegramProtocol.MaxMessageLength);
}
