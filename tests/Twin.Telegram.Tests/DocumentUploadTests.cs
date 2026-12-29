using System.Net;
using System.Text;
using Twin.Telegram;

namespace Twin.Telegram.Tests;

public class DocumentUploadTests
{
    private sealed class Answer(HttpStatusCode status, string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    private static BrainClient Client(HttpStatusCode status, string json) => new(new HttpClient(new Answer(status, json)) { BaseAddress = new Uri("http://brain") });

    [Fact]
    public async Task The_pages_the_brain_could_not_read_are_passed_on() =>
        Assert.Equal((null, 2), await Client(HttpStatusCode.OK, """{"name":"lease.pdf","unreadPages":2}""").AddDocumentFileAsync("lease.pdf", [1], default));

    [Fact]
    public async Task A_refused_file_gives_the_reason() =>
        Assert.Equal(("Too long.", 0), await Client(HttpStatusCode.BadRequest, """{"errors":{"document":["Too long."]}}""").AddDocumentFileAsync("lease.pdf", [1], default));
}
