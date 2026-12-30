using Twin.Brain.Accounts;

namespace Twin.Brain.Tests;

public sealed class AccountLinksTests
{
    private const string Message =
        "To link 'gmail', open this link within 10 minutes and sign in with the Google account: " +
        "https://accounts.google.com/o/oauth2/v2/auth?client_id=abc&state=xyz&scope=a%20b " +
        "The link only works in a browser on the machine that runs Twin (it redirects to localhost). Then call list_accounts to check.";

    [Fact]
    public void The_google_sign_in_link_is_taken_out_of_the_tool_message()
    {
        var url = AccountLinks.ExtractGoogleSignIn(Message);

        Assert.NotNull(url);
        Assert.Equal("accounts.google.com", url.Host);
        Assert.Contains("state=xyz", url.Query);
    }

    [Theory]
    [InlineData("Google accounts are not configured: set the google-client-id and google-client-secret parameters.")]
    [InlineData("see https://evil.example/o/oauth2/v2/auth?x=1 now")]
    [InlineData("see http://accounts.google.com/o/oauth2/v2/auth?x=1 now")]
    [InlineData("see https://accounts.google.com.evil.example/auth now")]
    [InlineData("")]
    public void Anything_that_is_not_an_https_google_sign_in_link_is_refused(string text) =>
        Assert.Null(AccountLinks.ExtractGoogleSignIn(text));

    [Fact]
    public void An_expired_sign_in_is_a_problem_that_names_the_account_and_what_to_do()
    {
        var problem = AccountLinks.ExpiredProblem("""[{"name":"casa","provider":"google","signInExpired":true},{"name":"work","provider":"microsoft","signInExpired":false}]""");

        Assert.Contains("'casa'", problem);
        Assert.Contains("link it again", problem);
        Assert.DoesNotContain("work", problem);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"name":"casa","provider":"google","signInExpired":false}]""")]
    [InlineData("""[{"name":"casa","provider":"google"}]""")] // an accounts server of an earlier version
    public void Working_accounts_are_no_problem(string json) => Assert.Null(AccountLinks.ExpiredProblem(json));

    [Theory]
    [InlineData(null, "google")]
    [InlineData("  ", "google")]
    [InlineData("  famiglia ", "famiglia")]
    [InlineData("Work mail", "work-mail")]
    [InlineData("name.surname@example.com", "name-surname-example-com")]
    [InlineData("Papà & co.", "papa-co")]
    [InlineData("!!!", "google")]
    public void The_account_name_is_made_valid_and_defaults_to_google(string? name, string expected) =>
        Assert.Equal(expected, AccountLinks.CleanName(name));

    [Fact]
    public void A_very_long_account_name_is_cut()
    {
        var name = AccountLinks.CleanName(new string('a', 500));

        Assert.Equal(AccountLinks.MaxNameLength, name.Length);
    }
}
