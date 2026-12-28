using System.Net;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class ProfileLinksTests
{
    [Theory]
    [InlineData("https://github.com/octocat", "octocat")]
    [InlineData("https://github.com/octocat/", "octocat")]
    [InlineData("https://www.github.com/octocat?tab=repositories", "octocat")]
    [InlineData("https://github.com/octocat/Hello-World", "octocat")]
    public void A_github_link_gives_the_user(string link, string user)
    {
        var c = ProfileLinks.Classify(link);
        Assert.Equal(ProfileKind.GitHub, c.Kind);
        Assert.Equal(user, c.GitHubUser);
    }

    [Theory]
    [InlineData("https://github.com/")]
    [InlineData("https://github.com/-bad")]
    [InlineData("https://github.com/a_b")]
    public void A_github_link_without_a_valid_user_is_refused(string link) =>
        Assert.Equal(ProfileKind.Invalid, ProfileLinks.Classify(link).Kind);

    [Theory]
    [InlineData("https://www.facebook.com/someone")]
    [InlineData("https://instagram.com/someone")]
    [InlineData("https://it.linkedin.com/in/someone")]
    [InlineData("https://x.com/someone")]
    [InlineData("https://myaccount.google.com/")]
    public void Login_walled_sites_are_not_fetched_and_point_to_the_export(string link)
    {
        var c = ProfileLinks.Classify(link);
        Assert.Equal(ProfileKind.NeedsLogin, c.Kind);
        Assert.Contains("Import", c.Message);
    }

    [Theory]
    [InlineData("http://example.com/me")]
    [InlineData("ftp://example.com/me")]
    [InlineData("https://localhost/me")]
    [InlineData("https://intranet/me")]
    [InlineData("https://127.0.0.1/me")]
    [InlineData("https://192.168.1.10/me")]
    [InlineData("https://user:pw@example.com/me")]
    [InlineData("https://example.com:8443/me")]
    [InlineData("not a link")]
    [InlineData("")]
    public void Unsafe_or_malformed_links_are_refused(string link) =>
        Assert.Equal(ProfileKind.Invalid, ProfileLinks.Classify(link).Kind);

    [Fact]
    public void A_personal_site_is_read_as_a_web_page() =>
        Assert.Equal(ProfileKind.Web, ProfileLinks.Classify("https://luca.example.org/about").Kind);

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    public void Only_public_addresses_are_reachable(string address, bool expected) =>
        Assert.Equal(expected, ProfileLinks.IsPublicAddress(IPAddress.Parse(address)));

    [Fact]
    public void A_page_becomes_its_title_description_and_visible_text()
    {
        var text = ProfileLinks.HtmlToText("<html><head><title>Luca &amp; Co</title><meta name=\"description\" content=\"Developer in Turin\"><style>p{}</style></head><body><script>var x=1;</script><h1>About</h1><p>I build  things.</p><!-- hidden --></body></html>");

        Assert.Contains("Luca & Co", text);
        Assert.Contains("Developer in Turin", text);
        Assert.Contains("About I build things.", text);
        Assert.DoesNotContain("var x", text);
        Assert.DoesNotContain("hidden", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void A_huge_page_is_cut() =>
        Assert.Equal(100, ProfileLinks.HtmlToText("<p>" + new string('a', 5000) + "</p>", 100).Length);

    [Fact]
    public void A_github_profile_lists_the_bio_and_only_own_repositories()
    {
        var text = ProfileLinks.GitHubToText(
            """{"login":"octocat","name":"The Octocat","bio":"Loves tests","location":"Turin","company":null,"blog":"https://octo.example","public_repos":3}""",
            """[{"name":"mine","language":"C#","description":"My thing","fork":false},{"name":"forked","language":"Go","description":"Not mine","fork":true}]""",
            "# Hello\nI am a developer.");

        Assert.Contains("Name: The Octocat", text);
        Assert.Contains("Bio: Loves tests", text);
        Assert.Contains("Location: Turin", text);
        Assert.DoesNotContain("Company", text);
        Assert.Contains("- mine (C#): My thing", text);
        Assert.DoesNotContain("forked", text);
        Assert.Contains("I am a developer.", text);
    }
}
