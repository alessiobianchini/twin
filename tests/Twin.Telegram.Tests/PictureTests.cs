using Telegram.Bot.Types;

namespace Twin.Telegram.Tests;

public class PictureTests
{
    private static PhotoSize Size(string id, int side, long bytes) => new() { FileId = id, FileUniqueId = id, Width = side, Height = side, FileSize = bytes };

    [Fact]
    public void The_largest_size_within_the_limit_is_used()
    {
        Assert.Equal("m", TelegramPicture.FileId(new Message { Photo = [Size("s", 90, 2_000), Size("m", 800, 90_000), Size("l", 5000, 9_000_000)] }));
        Assert.Null(TelegramPicture.FileId(new Message { Photo = [Size("l", 5000, 9_000_000)] }));
    }

    [Theory]
    [InlineData("image/png", 1000, true, "f")]
    [InlineData("image/png", 9_000_000, true, null)]
    [InlineData("application/pdf", 1000, false, null)]
    [InlineData("image/heic", 1000, false, null)]
    public void A_picture_sent_as_a_file_is_a_picture_too(string mime, long bytes, bool isPicture, string? fileId)
    {
        var message = new Message { Document = new Document { FileId = "f", FileUniqueId = "f", MimeType = mime, FileSize = bytes } };

        Assert.Equal(isPicture, TelegramPicture.IsPicture(message));
        Assert.Equal(fileId, TelegramPicture.FileId(message));
    }

    [Fact]
    public async Task A_photo_reaches_Twin_with_its_caption_and_the_answer_comes_back()
    {
        var servers = new FakeServers("""{"message_id":7,"date":0,"chat":{"id":1,"type":"private"},"caption":" What is it? ","photo":[{"file_id":"p","file_unique_id":"p","width":9,"height":9,"file_size":3}]}""");
        var bot = servers.NewBot();

        await bot.StartAsync(CancellationToken.None);
        try
        {
            var asked = await servers.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("What is it?", asked.GetProperty("message").GetString());
            Assert.Equal([1, 2, 3], asked.GetProperty("image").GetBytesFromBase64());
            Assert.Contains("An invoice", await servers.NextSentAsync());
        }
        finally
        {
            await bot.StopAsync(CancellationToken.None);
        }
    }
}
