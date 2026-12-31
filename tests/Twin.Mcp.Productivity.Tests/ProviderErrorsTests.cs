using System.Net;
using Google;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Requests;

namespace Twin.Mcp.Productivity.Tests;

public class ProviderErrorsTests
{
    internal static GoogleApiException Google(string service, HttpStatusCode status, string? reason = null) => new(service, "text from the provider")
    {
        HttpStatusCode = status,
        Error = new RequestError { Errors = reason is null ? null : [new SingleError { Reason = reason }] },
    };

    [Theory]
    [InlineData("calendar", "Google Calendar API", "calendar-json.googleapis.com")]
    [InlineData("gmail", "Gmail API", "gmail.googleapis.com")]
    [InlineData("tasks", "Google Tasks API", "tasks.googleapis.com")]
    public void A_disabled_api_is_named_with_the_page_that_enables_it(string service, string api, string id)
    {
        var text = ProviderErrors.Explain("gmail", Google(service, HttpStatusCode.Forbidden, "accessNotConfigured"));

        Assert.Contains($"The {api} is not enabled", text);
        Assert.Contains($"https://console.cloud.google.com/apis/library/{id} ", text);
    }

    [Fact]
    public void An_expired_sign_in_asks_to_link_the_same_name_again()
    {
        var text = ProviderErrors.Explain("casa", new TokenResponseException(new TokenErrorResponse { Error = "invalid_grant" }));

        Assert.Contains("expired or was revoked", text);
        Assert.Contains("'casa'", text);
    }

    [Fact]
    public void A_microsoft_sign_in_that_needs_the_user_again_is_not_called_a_fault_of_twin()
    {
        var text = ProviderErrors.Explain("work", new Azure.Identity.AuthenticationRequiredException("text from the provider", new Azure.Core.TokenRequestContext(["scope"])));

        Assert.Contains("link the Microsoft account again with the same name, 'work'", text);
        Assert.DoesNotContain("text from the provider", text);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "insufficientPermissions", "permission")]
    [InlineData(HttpStatusCode.Forbidden, "rateLimitExceeded", "limiting")]
    [InlineData(HttpStatusCode.TooManyRequests, null, "limiting")]
    [InlineData(HttpStatusCode.Unauthorized, null, "link the Google account again")]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, "on Google's side (503)")]
    public void Other_known_refusals_are_explained(HttpStatusCode status, string? reason, string expected)
    {
        var text = ProviderErrors.Explain("casa", Google("calendar", status, reason));

        Assert.Contains(expected, text);
        Assert.DoesNotContain("text from the provider", text);
    }

    [Fact]
    public void An_unexpected_failure_says_whose_fault_it_is()
    {
        var refused = ProviderErrors.Unexpected("casa", Google("calendar", HttpStatusCode.NotFound));
        var microsoft = ProviderErrors.Unexpected("casa", new global::Microsoft.Kiota.Abstractions.ApiException("text from the provider") { ResponseStatusCode = 403 });
        var network = ProviderErrors.Unexpected("casa", new HttpRequestException("No such host"));
        var ours = ProviderErrors.Unexpected("casa", new FormatException("Input string was not in a correct format."));

        Assert.Contains("refused the request (HTTP 404)", refused);
        Assert.Contains("refused the request (HTTP 403)", microsoft);
        Assert.Contains("could not reach", network);
        Assert.Contains("a fault in Twin", ours);
        Assert.All([refused, microsoft, network, ours], text => Assert.Contains("'casa'", text));
        Assert.DoesNotContain("text from the provider", refused + microsoft);
    }

    [Fact]
    public void An_unknown_failure_is_not_explained()
    {
        Assert.Null(ProviderErrors.Explain("casa", new InvalidOperationException("x")));
        Assert.Null(ProviderErrors.Explain("casa", Google("calendar", HttpStatusCode.NotFound)));
    }
}

public class AccountLinkRulesTests
{
    [Fact]
    public void A_free_name_can_be_linked() => Assert.Null(AccountNames.TakenProblem("casa", null, relink: "google"));

    [Fact]
    public void A_google_account_can_be_linked_again_with_its_name() => Assert.Null(AccountNames.TakenProblem("casa", "google", relink: "google"));

    [Theory]
    [InlineData("microsoft", "google")]
    [InlineData("google", null)]
    public void A_name_used_by_another_account_is_refused(string existing, string? relink) =>
        Assert.Contains("already linked", AccountNames.TakenProblem("casa", existing, relink));

    [Fact]
    public void Linking_again_needs_the_same_address()
    {
        Assert.Null(AccountNames.RelinkProblem("casa", "Me@example.com", "me@example.com"));
        Assert.Contains("me@example.com", AccountNames.RelinkProblem("casa", "me@example.com", "other@example.com"));
    }
}
