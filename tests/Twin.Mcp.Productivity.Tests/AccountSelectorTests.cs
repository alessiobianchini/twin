using ModelContextProtocol;

namespace Twin.Mcp.Productivity.Tests;

public class AccountSelectorTests
{
    private static readonly AccountInfo Personal = new("personale", "microsoft", "me@outlook.com");
    private static readonly AccountInfo Work = new("lavoro", "microsoft", "me@work.example");

    [Fact]
    public void Read_without_name_uses_every_account() =>
        Assert.Equal([Personal, Work], AccountSelector.ForRead([Personal, Work], null));

    [Fact]
    public void Read_with_name_uses_only_that_account_ignoring_case() =>
        Assert.Equal([Work], AccountSelector.ForRead([Personal, Work], "LAVORO"));

    [Fact]
    public void Unknown_account_lists_the_available_ones()
    {
        var error = Assert.Throws<McpException>(() => AccountSelector.ForRead([Personal, Work], "casa"));

        Assert.Contains("personale", error.Message);
        Assert.Contains("lavoro", error.Message);
    }

    [Fact]
    public void No_linked_account_explains_how_to_connect_one()
    {
        var error = Assert.Throws<McpException>(() => AccountSelector.ForRead([], null));

        Assert.Contains("connect_microsoft_account", error.Message);
    }

    [Fact]
    public void Write_with_a_single_account_needs_no_name() =>
        Assert.Equal(Personal, AccountSelector.ForWrite([Personal], null));

    [Fact]
    public void Write_with_several_accounts_requires_a_name() =>
        Assert.Throws<McpException>(() => AccountSelector.ForWrite([Personal, Work], null));

    [Fact]
    public void Write_with_a_name_picks_that_account() =>
        Assert.Equal(Work, AccountSelector.ForWrite([Personal, Work], "lavoro"));
}
