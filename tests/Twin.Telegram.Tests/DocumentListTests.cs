using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class DocumentListTests
{
    [Fact]
    public void A_document_shows_its_name_and_size()
    {
        Assert.Equal("📄 lease.md · 3 pieces", DocumentMessage.Format(new DocumentDto(Guid.NewGuid(), "lease.md", 3)));
        Assert.Equal("📄 notes.txt · 1 piece", DocumentMessage.Format(new DocumentDto(Guid.NewGuid(), "notes.txt", 1)));
    }

    [Fact]
    public void A_delete_button_round_trips_and_is_not_confused_with_other_buttons()
    {
        var id = Guid.NewGuid();

        Assert.True(TelegramProtocol.TryParseDeleteDocumentCallback(TelegramProtocol.FormatDeleteDocumentCallback(id), out var parsed));
        Assert.Equal(id, parsed);
        Assert.False(TelegramProtocol.TryParseDeleteDocumentCallback(TelegramProtocol.FormatCancelReminderCallback(id), out _));
        Assert.False(TelegramProtocol.TryParseCancelReminderCallback(TelegramProtocol.FormatDeleteDocumentCallback(id), out _));
    }

    [Fact]
    public void The_command_works_in_both_languages_and_the_texts_exist()
    {
        Assert.True(BotText.IsDocuments("/documents"));
        Assert.True(BotText.IsDocuments("/documenti"));
        Assert.False(BotText.IsDocuments("/new"));
        Assert.All(BotText.All, t => Assert.False(string.IsNullOrWhiteSpace(t.DocumentsNone + t.DocumentDeleted)));
    }
}
