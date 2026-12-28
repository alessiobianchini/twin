namespace Twin.Brain.Tests;

public class StatusInfoTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] vars) => name => vars.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void An_api_key_in_the_environment_is_reported_without_its_value()
    {
        var text = StatusInfo.ClaudeCredentials(Env(("ANTHROPIC_API_KEY", "sk-ant-secret-value")));

        Assert.Contains("ANTHROPIC_API_KEY", text);
        Assert.DoesNotContain("secret", text);
    }

    [Fact]
    public void An_auth_token_in_the_environment_is_reported() =>
        Assert.Contains("ANTHROPIC_AUTH_TOKEN", StatusInfo.ClaudeCredentials(Env(("ANTHROPIC_AUTH_TOKEN", "t"))));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_variables_count_as_missing(string value) =>
        Assert.Contains("not found", StatusInfo.ClaudeCredentials(Env(("ANTHROPIC_API_KEY", value))));

    [Fact]
    public void With_nothing_set_it_says_a_saved_sign_in_may_still_work() =>
        Assert.Contains("sign-in", StatusInfo.ClaudeCredentials(Env()));
}
