using Twin.Brain;

namespace Twin.Brain.Tests;

public class CorrelationIdTests
{
    [Fact]
    public void A_short_safe_id_from_the_caller_is_kept() =>
        Assert.Equal("req-42_a.b", CorrelationId.Resolve("req-42_a.b"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("has space")]
    [InlineData("line\nbreak")]
    [InlineData("<script>")]
    public void An_unusable_id_is_replaced_by_a_new_one(string? incoming)
    {
        var id = CorrelationId.Resolve(incoming);

        Assert.Matches("^[0-9a-f]{12}$", id);
    }

    [Fact]
    public void An_id_that_is_too_long_is_replaced()
    {
        var id = CorrelationId.Resolve(new string('a', 65));

        Assert.Equal(12, id.Length);
    }

    [Fact]
    public void Two_new_ids_differ() =>
        Assert.NotEqual(CorrelationId.Resolve(null), CorrelationId.Resolve(null));
}
