using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class ValidityDateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_date_means_through_the_end_of_that_day()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), ValidityDate.Parse("2026-12-30", Now).Value);
    }

    [Fact]
    public void Nothing_means_no_end()
    {
        Assert.Null(ValidityDate.Parse(null, Now).Value);
        Assert.Null(ValidityDate.Parse("  ", Now).Value);
    }

    [Theory]
    [InlineData("friday")]
    [InlineData("2026-13-40")]
    [InlineData("2026-12-25")]
    public void A_date_that_is_not_a_future_day_is_refused_with_a_reason(string text)
    {
        var result = ValidityDate.Parse(text, Now);

        Assert.Null(result.Value);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public void Today_is_still_valid()
    {
        Assert.NotNull(ValidityDate.Parse("2026-12-26", Now).Value);
    }
}
