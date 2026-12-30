using System.Net;
using System.Text;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Calendar.v3;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Util.Store;

namespace Twin.Mcp.Productivity.Tests;

/// <summary>
/// What the Google library does when Google refuses to renew a sign-in. Twin relies on it: a linked account without a saved token is
/// one whose sign-in expired.
/// </summary>
public class ExpiredSignInTests
{
    private sealed class FakeServer(HttpStatusCode status, string answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json"), RequestMessage = request });
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private sealed class MemoryStore : IDataStore
    {
        public Dictionary<string, object?> Items { get; } = [];

        public Task StoreAsync<T>(string key, T value) { Items[key] = value; return Task.CompletedTask; }

        public Task DeleteAsync<T>(string key) { Items.Remove(key); return Task.CompletedTask; }

        public Task<T> GetAsync<T>(string key) => Task.FromResult(Items.TryGetValue(key, out var value) ? (T)value! : default!);

        public Task ClearAsync() { Items.Clear(); return Task.CompletedTask; }
    }

    private static async Task<(Exception? Error, MemoryStore Store)> CallWithOldTokenAsync(HttpStatusCode status, string answer)
    {
        var store = new MemoryStore();
        var token = new TokenResponse { AccessToken = "old", RefreshToken = "refresh", ExpiresInSeconds = 1, IssuedUtc = DateTime.UtcNow.AddDays(-8) };
        await store.StoreAsync("gmail", token);
        var factory = new FakeFactory(new FakeServer(status, answer));
        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = "id", ClientSecret = "secret" },
            DataStore = store,
            HttpClientFactory = factory,
        });
        var calendar = new CalendarService(new BaseClientService.Initializer
        {
            HttpClientInitializer = new UserCredential(flow, "gmail", token),
            HttpClientFactory = factory,
        });
        return (await Record.ExceptionAsync(() => calendar.Events.List("primary").ExecuteAsync()), store);
    }

    [Fact]
    public async Task A_refused_renewal_is_explained_and_removes_the_saved_token()
    {
        var (error, store) = await CallWithOldTokenAsync(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""");

        Assert.Contains("expired or was revoked", ProviderErrors.Explain("gmail", error!));
        Assert.Empty(store.Items);
    }

    [Fact]
    public async Task A_problem_on_googles_side_keeps_the_saved_token()
    {
        var (error, store) = await CallWithOldTokenAsync(HttpStatusCode.ServiceUnavailable, """{"error":"temporarily_unavailable"}""");

        Assert.NotNull(error);
        Assert.Single(store.Items);
    }
}
