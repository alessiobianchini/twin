using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class ProfileSourcesTests
{
    [Theory]
    [InlineData("https://gitlab.com/someone", "someone")]
    [InlineData("https://gitlab.com/some.one-x/project", "some.one-x")]
    public void A_gitlab_link_gives_the_user(string link, string user)
    {
        var c = ProfileLinks.Classify(link);
        Assert.Equal((ProfileKind.GitLab, user), (c.Kind, c.Account));
    }

    [Theory]
    [InlineData("https://gitlab.com/")]
    [InlineData("https://gitlab.com/explore")]
    [InlineData("https://gitlab.com/users/sign_in")]
    public void Gitlab_pages_that_are_not_a_profile_are_refused(string link) =>
        Assert.Equal(ProfileKind.Invalid, ProfileLinks.Classify(link).Kind);

    [Theory]
    [InlineData("https://mastodon.social/@someone", "someone")]
    [InlineData("https://fosstodon.org/@some_one/112233", "some_one")]
    public void A_fediverse_style_link_gives_the_account(string link, string account)
    {
        var c = ProfileLinks.Classify(link);
        Assert.Equal((ProfileKind.Mastodon, account), (c.Kind, c.Account));
    }

    [Theory]
    [InlineData("https://medium.com/@someone")]
    [InlineData("https://someone.medium.com/@x")]
    public void Medium_is_an_ordinary_page_even_with_an_at_sign(string link) =>
        Assert.Equal(ProfileKind.Web, ProfileLinks.Classify(link).Kind);

    [Fact]
    public void A_gitlab_profile_reads_as_text_with_its_own_projects()
    {
        var user = """[{"id":7,"username":"someone","name":"Some One","bio":"Builds things","location":"Turin","organization":"Doit","job_title":"Engineer","website_url":"https://example.org"}]""";
        var projects = """[{"name":"twin","description":"A personal assistant","forked_from_project":null},{"name":"fork","description":"x","forked_from_project":{"id":1}}]""";

        var text = ProfileLinks.GitLabToText(user, projects)!;

        Assert.Contains("GitLab profile: someone", text);
        Assert.Contains("Bio: Builds things", text);
        Assert.Contains("Location: Turin", text);
        Assert.Contains("- twin: A personal assistant", text);
        Assert.DoesNotContain("fork", text.Replace("forked", ""));
    }

    [Fact]
    public void An_unknown_gitlab_user_gives_nothing() => Assert.Null(ProfileLinks.GitLabToText("[]", null));

    [Theory]
    [InlineData("https://stackoverflow.com/users/22656/jon-skeet", "22656")]
    [InlineData("https://www.stackoverflow.com/users/12345", "12345")]
    public void A_stack_overflow_link_gives_the_user_id(string link, string id)
    {
        var c = ProfileLinks.Classify(link);
        Assert.Equal((ProfileKind.StackOverflow, id), (c.Kind, c.Account));
    }

    [Theory]
    [InlineData("https://stackoverflow.com/")]
    [InlineData("https://stackoverflow.com/users/abc")]
    [InlineData("https://stackoverflow.com/questions/1/x")]
    public void Stack_overflow_pages_that_are_not_a_profile_are_refused(string link) =>
        Assert.Equal(ProfileKind.Invalid, ProfileLinks.Classify(link).Kind);

    [Fact]
    public void A_stack_overflow_user_reads_as_text_without_html()
    {
        var json = """{"items":[{"user_id":7,"display_name":"Some One","location":"Turin, Italy","reputation":1234,"website_url":"https://example.org","about_me":"<p>I answer <b>C#</b> &amp; SQL questions.</p>"}]}""";

        var text = ProfileLinks.StackOverflowToText(json);

        Assert.Contains("Stack Overflow profile: Some One", text);
        Assert.Contains("Location: Turin, Italy", text);
        Assert.Contains("About: I answer C# & SQL questions.", text);
        Assert.Contains("Website: https://example.org", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void An_unknown_stack_overflow_user_gives_nothing() => Assert.Equal("", ProfileLinks.StackOverflowToText("""{"items":[]}"""));

    [Fact]
    public void A_mastodon_account_reads_as_text_without_html()
    {
        var json = """{"acct":"someone","display_name":"Some One","note":"<p>I write about <b>Rust</b> &amp; coffee.</p>","fields":[{"name":"Web","value":"<a href=\"https://example.org\">example.org</a>"}]}""";

        var text = ProfileLinks.MastodonToText(json);

        Assert.Contains("Mastodon profile: someone", text);
        Assert.Contains("Name: Some One", text);
        Assert.Contains("I write about Rust & coffee.", text);
        Assert.Contains("Web: example.org", text);
        Assert.DoesNotContain("<", text);
    }
}
