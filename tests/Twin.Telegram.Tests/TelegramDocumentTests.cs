using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class TelegramDocumentTests
{
    [Theory]
    [InlineData("notes.md", 1000L, true)]
    [InlineData("NOTES.TXT", 1000L, true)]
    [InlineData("contract.pdf", 5_000_000L, true)]
    [InlineData("Lease.DOCX", 1000L, true)]
    [InlineData("huge.pdf", 10_000_001L, false)]
    [InlineData("sheet.xlsx", 1000L, false)]
    [InlineData("noextension", 10L, false)]
    [InlineData("big.txt", 1_000_001L, false)]
    [InlineData("empty.txt", 0L, false)]
    public void Only_text_Word_and_pdf_files_within_the_size_are_taken(string name, long size, bool accepted) =>
        Assert.Equal(accepted, TelegramDocument.IsAcceptable(name, size));

    [Fact]
    public void A_missing_name_or_size_is_not_taken()
    {
        Assert.False(TelegramDocument.IsAcceptable(null, 10));
        Assert.False(TelegramDocument.IsAcceptable("a.md", null));
    }

    [Fact]
    public void Both_languages_have_the_texts()
    {
        Assert.All(BotText.All, t =>
        {
            Assert.Contains("{0}", t.DocumentSaved);
            Assert.Contains("{0}", t.DocumentFailed);
            Assert.Contains("{0}", t.DocumentUnreadPages);
            Assert.False(string.IsNullOrWhiteSpace(t.DocumentRefused));
        });
    }
}
