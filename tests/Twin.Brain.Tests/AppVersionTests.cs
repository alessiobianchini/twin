using Twin.Brain;

namespace Twin.Brain.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("0.2.0+3f9c1ab", "0.2.0")]
    [InlineData("0.1.0-rc.1+abcdef", "0.1.0-rc.1")]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData(" 2.1.0 ", "2.1.0")]
    [InlineData("", "unknown")]
    [InlineData(null, "unknown")]
    public void The_build_hash_after_the_plus_is_left_out(string? raw, string expected) => Assert.Equal(expected, AppVersion.Clean(raw));
}
