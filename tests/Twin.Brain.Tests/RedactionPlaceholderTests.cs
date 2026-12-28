using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class RedactionPlaceholderTests
{
    [Theory]
    [InlineData("[redacted]")]
    [InlineData("  [REDACTED]  ")]
    [InlineData("Il mio PIN è [redacted]")]
    public void The_audit_placeholder_is_never_saved_as_a_fact(string text)
    {
        var ex = Assert.Throws<ArgumentException>(() => MemoryText.Normalize(text));

        Assert.Contains("placeholder", ex.Message);
    }

    [Fact]
    public void A_normal_fact_is_unaffected() =>
        Assert.Equal("Il mio dentista è il dottor Rossi.", MemoryText.Normalize("Il mio dentista è il dottor Rossi."));
}
