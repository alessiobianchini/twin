using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class MemoryExportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Facts_come_out_as_a_markdown_list_with_date_source_and_expiry()
    {
        var markdown = MemoryExport.ToMarkdown(
        [
            new FactListItem(Guid.NewGuid(), "Luca abita a Siena.", FactSource.Confirmed, new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero), true, false),
            new FactListItem(Guid.NewGuid(), "Sono a Roma fino a venerdì.", FactSource.Unverified, new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero), true, false, new DateTimeOffset(2026, 12, 25, 22, 59, 59, TimeSpan.Zero)),
        ], Now);

        Assert.StartsWith("# Twin memory\n\nExported 2026-12-27 · 2 facts\n", markdown);
        Assert.Contains("- Luca abita a Siena. _(2026-12-22, Confirmed)_\n", markdown);
        Assert.Contains("- Sono a Roma fino a venerdì. _(2026-12-23, Unverified, valid until 2026-12-25)_\n", markdown);
    }

    [Fact]
    public void A_line_break_inside_a_fact_does_not_break_the_list()
    {
        var markdown = MemoryExport.ToMarkdown([new FactListItem(Guid.NewGuid(), "uno\n- due", FactSource.Confirmed, Now, true, false)], Now);

        Assert.Contains("- uno - due _(", markdown);
    }

    [Fact]
    public void No_facts_say_so() => Assert.Contains("0 facts", MemoryExport.ToMarkdown([], Now));
}
